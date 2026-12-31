using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace Simplz.Upscale;

/// <summary>
/// Does the restorations requested in the web app. It only makes outgoing calls, so this computer needs no open
/// ports. A job interrupted by a restart continues from its last finished segment.
/// </summary>
public sealed class Worker
{
    private sealed record Settings(int Colour, int Brighten, int Saturation, int Noise, int Detail, int Sound, int Left, int Top, int Right, int Bottom, int Clarity = 0, bool Stripes = false, bool Steady = false, bool Redraw = false);
    private sealed record Work(Guid Id, long Size, int Width, int Height, Settings Settings, double? Start, double? Duration);
    private sealed record Upload(int PartSize, int Parts, int[] Have);

    /// <summary>Tells the web app which settings this program knows. 2: clearer picture and stripes. 3: steady brightness. 4: redrawn detail.</summary>
    private const int Version = 4;

    private static readonly string[] Denoise = ["1.5:1.5:4:4", "1.5:5:4:8", "2.5:6:5:10", "3:8:6:12"];
    private static readonly int[] SoundReduction = [0, 6, 10];

    private readonly HttpClient _web;
    private readonly string _root;
    private readonly string _folder;
    private readonly bool _alongside;

    public Worker(string address, string root, bool alongside)
    {
        _alongside = alongside;
        _root = root;
        _folder = Path.Combine(root, "work", "web");
        var url = new Uri(address.TrimEnd('/') + "/");
        if (url.Scheme != "https" && !url.IsLoopback) throw new ArgumentException("Use an https address: the worker's token would travel unprotected.");

        var token = Environment.GetEnvironmentVariable("WORKER_TOKEN");
        var env = Path.Combine(root, ".env");
        if (string.IsNullOrEmpty(token) && File.Exists(env))
            token = File.ReadLines(env).FirstOrDefault(l => l.StartsWith("WORKER_TOKEN="))?["WORKER_TOKEN=".Length..].Trim();
        if (string.IsNullOrEmpty(token)) throw new ArgumentException("Set WORKER_TOKEN, in the environment or in .env.");

        _web = new HttpClient { BaseAddress = url, Timeout = TimeSpan.FromMinutes(10) };
        _web.DefaultRequestHeaders.Authorization = new("Bearer", token);
    }

    public async Task<int> RunAsync()
    {
        using var single = new Mutex(true, "Simplz.Upscale.Worker", out var first);
        if (!first) throw new ArgumentException("A worker is already running on this computer.");

        // Pieces of jobs that never came back, for example cancelled while this computer was off.
        if (Directory.Exists(_folder))
            foreach (var old in new DirectoryInfo(_folder).GetDirectories().Where(d => d.LastWriteTime < DateTime.Now.AddDays(-14))) old.Delete(true);

        Log.Write($"Worker ready for {_web.BaseAddress}");
        var problem = "";
        while (true)
        {
            try
            {
                // A batch started from the command line keeps the graphics card; only short previews run beside it.
                var busy = !_alongside && Process.GetProcessesByName("Simplz.Upscale").Any(p => p.Id != Environment.ProcessId);
                using var response = await _web.PostAsJsonAsync("api/worker/next", new { PreviewsOnly = busy, Unfinished = Unfinished(), Version, Sharpener = await Sharpener.IsReadyAsync() });
                response.EnsureSuccessStatusCode();
                if (problem != "") Log.Write("Connected again");
                problem = "";
                if (response.StatusCode == HttpStatusCode.OK)
                {
                    await ProcessAsync((await response.Content.ReadFromJsonAsync<Work>())!);
                    continue;
                }
            }
            catch (Exception e) when (e is HttpRequestException or TaskCanceledException or JsonException)
            {
                if (problem != e.Message) Log.Write($"Web app not reachable: {e.Message}");
                problem = e.Message;
            }
            await Task.Delay(TimeSpan.FromSeconds(5));
        }
    }

    /// <summary>Jobs that were interrupted here, so that the web app hands them out again at once.</summary>
    private Guid[] Unfinished() => !Directory.Exists(_folder) ? [] :
        [.. new DirectoryInfo(_folder).GetDirectories().Select(d => Guid.TryParseExact(d.Name, "N", out var id) ? id : Guid.Empty).Where(id => id != Guid.Empty).Take(100)];

    private async Task ProcessAsync(Work work)
    {
        var name = $"web-{work.Id:N}";
        var folder = Path.Combine(_folder, work.Id.ToString("N"));
        Directory.CreateDirectory(folder);
        Log.Write($"JOB {work.Id}: {(work.Start is null ? "whole video" : $"preview from {work.Start}s")}");

        using var stop = new CancellationTokenSource();
        var progress = (Percent: 0, Stage: "Fetching the video");
        var heartbeat = Task.Run(async () =>
        {
            while (!stop.IsCancellationRequested)
            {
                try
                {
                    var (percent, stage) = progress;
                    using var answer = await _web.PostAsJsonAsync($"api/worker/{work.Id}/progress", new { percent, stage }, stop.Token);
                    if (answer.StatusCode == HttpStatusCode.NotFound) await stop.CancelAsync();
                    await Task.Delay(TimeSpan.FromSeconds(5), stop.Token);
                }
                catch (HttpRequestException) { await Task.Delay(TimeSpan.FromSeconds(5)); } // keep working while the web app restarts
                catch (OperationCanceledException) { }
            }
        });

        var keep = false;
        Tool.Stop = stop.Token;
        try
        {
            var source = Path.Combine(folder, name);
            if (!File.Exists(source) || new FileInfo(source).Length != work.Size) await DownloadAsync(work, source, stop.Token);

            progress = (2, "Finding scenes and cleaning");
            var timer = Stopwatch.StartNew();
            var times = new List<double>();
            string TimeLeft(int done, int total)
            {
                // Pieces finished before an interruption are skipped within a second and say nothing about the speed.
                if (done > 0 && timer.Elapsed.TotalSeconds > 5) times.Add(timer.Elapsed.TotalMinutes);
                timer.Restart();
                if (times.Count == 0 || total - done < 2) return "";
                var left = times.TakeLast(5).Average() * (total - done);
                return left < 90 ? $" · about {Math.Max(1, Math.Round(left))} min left" : string.Create(System.Globalization.CultureInfo.InvariantCulture, $" · about {left / 60:0.#} hours left");
            }
            var result = await Task.Run(() => Restore(work, folder, source, name,
                (done, total) => progress = (3 + 90 * done / total, done == total ? "Putting it together" : $"Improving part {done + 1} of {total}{TimeLeft(done, total)}")));

            progress = (95, "Sending the result");
            await SendAsync(work.Id, result, stop.Token);
            Log.Write($"JOB {work.Id}: done");
        }
        catch (Exception e) when (e is JobGoneException || stop.IsCancellationRequested)
        {
            Log.Write($"JOB {work.Id}: cancelled");
        }
        catch (Exception e) when (e is not (HttpRequestException or OperationCanceledException))
        {
            Log.Write($"JOB {work.Id}: failed: {e.Message}");
            var message = e is UnsupportedException ? e.Message : "This video could not be processed. The details are in the worker's log.";
            try { await RetryAsync(() => _web.PostAsJsonAsync($"api/worker/{work.Id}/fail", new { message }), stop.Token); }
            catch (Exception gone) when (gone is JobGoneException or OperationCanceledException) { }
        }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException)
        {
            // Finished pieces stay here; the web app hands the job out again.
            Log.Write($"JOB {work.Id}: connection lost: {e.Message}");
            keep = true;
        }
        finally
        {
            await stop.CancelAsync();
            await heartbeat;
            Tool.Stop = default;
        }

        if (keep) return;
        Directory.Delete(folder, recursive: true);
        foreach (var leftover in (string[])[name, name + ".preview"])
            if (Path.Combine(_root, "work", leftover) is var path && Directory.Exists(path)) Directory.Delete(path, recursive: true);
    }

    private string Restore(Work work, string folder, string source, string name, Action<int, int> segmentDone)
    {
        if (Tool.Run("ffprobe", ".", "-v", "error", "-select_streams", "v:0", "-show_entries", "stream_side_data=rotation", "-of", "csv=p=0", source).Trim(' ', ',', '\r', '\n') is not ("" or "0"))
            throw new UnsupportedException("Videos filmed with the phone turned cannot be restored yet.");

        var s = work.Settings;
        var trimmed = s.Left + s.Top + s.Right + s.Bottom > 0;
        var restore = s is { Colour: 0, Brighten: 0, Saturation: 100, Noise: 0, Sound: 0, Clarity: 0, Stripes: false, Steady: false } && !trimmed ? null : new Restoration(
            Denoise[s.Noise], s.Colour / 100.0, s.Brighten / 100.0, s.Saturation / 100.0,
            // Even sizes, as video needs.
            trimmed ? $"{(work.Width - s.Left - s.Right) / 2 * 2}:{(work.Height - s.Top - s.Bottom) / 2 * 2}:{s.Left}:{s.Top}" : null,
            SoundNoiseReduction: s.Sound == 0 ? null : SoundReduction[s.Sound], Clarity: s.Clarity / 100.0, FindStripes: s.Stripes, Steady: s.Steady);

        // Redrawing is slow, so shorter pieces lose less when something interrupts it.
        var options = new Options(folder, null, 0, work.Start, work.Duration, s.Redraw ? 20 : 60, _root);
        // Large pictures are rarely sharper than half their size, and the AI pass is far quicker there.
        new Upscaler(options, segmentDone).Run(new Job(name, s.Detail / 100.0, work.Height > 720 ? work.Height / 4 * 2 : null, restore, s.Redraw));

        var output = Path.Combine(folder, $"{name}.{(work.Start is not null ? "preview" : restore is null ? "upscaled" : "restored")}.mkv");
        return work.Start is null ? output : Compare(work, source, output, Path.Combine(folder, "compare.mkv"));
    }

    /// <summary>Puts the original and the restored picture next to each other, with the restored sound.</summary>
    private static string Compare(Work work, string source, string restored, string output)
    {
        string Text(double? value) => value!.Value.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var size = Tool.Run("ffprobe", ".", "-v", "error", "-select_streams", "v:0", "-show_entries", "stream=width,height", "-of", "csv=p=0", restored).Trim().Split(',');
        var width = (int)Math.Round(720.0 * int.Parse(size[0]) / int.Parse(size[1]) / 2) * 2;
        var fit = $"setpts=PTS-STARTPTS,scale={width}:720,setsar=1,format=yuv420p";
        Tool.Run("ffmpeg", ".", "-v", "error", "-y", "-ss", Text(work.Start), "-t", Text(work.Duration), "-i", source, "-i", restored,
            "-filter_complex", $"[0:v]{fit},pad=iw+8:ih:0:0:white[o];[1:v]{fit}[r];[o][r]hstack=shortest=1[v]",
            "-map", "[v]", "-map", "1:a?", "-c:v", "libx264", "-preset", "medium", "-crf", "17", "-c:a", "copy", output);
        return output;
    }

    private async Task DownloadAsync(Work work, string file, CancellationToken stop)
    {
        using var response = await _web.GetAsync($"api/worker/{work.Id}/source", HttpCompletionOption.ResponseHeadersRead, stop);
        if (response.StatusCode == HttpStatusCode.NotFound) throw new JobGoneException();
        response.EnsureSuccessStatusCode();
        await using (var output = File.Create(file))
        await using (var input = await response.Content.ReadAsStreamAsync(stop))
            await input.CopyToAsync(output, stop);
        if (new FileInfo(file).Length != work.Size) throw new HttpRequestException("the video arrived incomplete");
    }

    private async Task SendAsync(Guid id, string file, CancellationToken stop)
    {
        var upload = (await (await RetryAsync(() => _web.PostAsJsonAsync($"api/worker/{id}/result", new { Size = new FileInfo(file).Length }), stop))
            .Content.ReadFromJsonAsync<Upload>(stop))!;
        await using var input = File.OpenRead(file);
        var buffer = new byte[upload.PartSize];
        for (var number = 1; number <= upload.Parts; number++)
        {
            var length = await input.ReadAtLeastAsync(buffer, buffer.Length, throwOnEndOfStream: false, stop);
            if (!upload.Have.Contains(number))
                await RetryAsync(() => _web.PutAsync($"api/worker/{id}/result/{number}", new ByteArrayContent(buffer, 0, length)), stop);
        }
        await RetryAsync(() => _web.PostAsync($"api/worker/{id}/done", null), stop);
    }

    /// <summary>Repeats a call while the web app is unreachable or restarting, for about ten minutes.</summary>
    private static async Task<HttpResponseMessage> RetryAsync(Func<Task<HttpResponseMessage>> call, CancellationToken stop)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                var response = await call();
                if (response.IsSuccessStatusCode) return response;
                if (response.StatusCode == HttpStatusCode.NotFound) throw new JobGoneException();
                if ((int)response.StatusCode < 500 || attempt == 25) throw new InvalidOperationException($"the web app answered {(int)response.StatusCode}");
            }
            catch (HttpRequestException) when (attempt < 25) { }
            await Task.Delay(TimeSpan.FromSeconds(Math.Min(30, attempt * 3)), stop);
        }
    }

    /// <summary>The job was cancelled, or its video deleted.</summary>
    private sealed class JobGoneException : Exception;

    private sealed class UnsupportedException(string message) : InvalidOperationException(message);
}
