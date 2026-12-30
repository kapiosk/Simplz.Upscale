using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using Simplz.Upscale.Web.Data;
using Simplz.Upscale.Web.Storage;

namespace Simplz.Upscale.Web.Media;

/// <summary>Makes one picture with still images from all over a video. It reads only small pieces of the streaming copy.</summary>
public sealed class Pictures(Stores stores, IConfiguration config)
{
    public const int Count = 16;
    private const int MostBytes = 64 << 20;
    private readonly SemaphoreSlim _turns = new(2);
    private readonly string _work = config["WorkFolder"] ?? Path.Combine(Path.GetTempPath(), "simplz-upscale");

    private sealed record Piece(int Number, double Start, double Length);

    /// <summary>Returns the picture (JPEG, four rows of four) and the second each image comes from.</summary>
    public async Task<(byte[] Jpeg, List<double> Times)> TakeAsync(Video video, double from, double to, CancellationToken ct)
    {
        await _turns.WaitAsync(ct);
        var folder = Path.Combine(_work, "pictures-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(folder);
            var store = await stores.OfAsync(video, ct);
            var pieces = await ReadPlaylistAsync(store, video, ct);
            var wanted = Enumerable.Range(0, Count).Select(i => from + (to - from) * (i + 0.5) / Count).ToList();

            var shots = new string?[Count];
            await Parallel.ForEachAsync(Enumerable.Range(0, Count), new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = ct }, async (i, token) =>
            {
                var piece = pieces.LastOrDefault(p => p.Start <= wanted[i]) ?? pieces[0];
                shots[i] = await ShootAsync(store, video, piece, Math.Clamp(wanted[i] - piece.Start, 0, Math.Max(0, piece.Length - 0.5)), Path.Combine(folder, $"shot{i}"), token);
            });

            var times = new List<double>();
            for (var i = 0; i < Count; i++)
            {
                if (shots[i] is not { } shot) continue;
                File.Move(shot, Path.Combine(folder, $"tile{times.Count:00}.jpg"));
                times.Add(wanted[i]);
            }
            if (times.Count == 0) throw new InvalidOperationException("No picture could be read from this video.");

            var sheet = Path.Combine(folder, "sheet.jpg");
            await Processor.RunAsync("ffmpeg", ["-v", "error", "-nostdin", "-y", "-f", "image2", "-i", Path.Combine(folder, "tile%02d.jpg"),
                "-vf", "tile=4x4", "-frames:v", "1", "-q:v", "4", sheet], ct);
            return (await File.ReadAllBytesAsync(sheet, ct), times);
        }
        finally
        {
            if (Directory.Exists(folder)) Directory.Delete(folder, true);
            _turns.Release();
        }
    }

    private static async Task<List<Piece>> ReadPlaylistAsync(IObjectStore store, Video video, CancellationToken ct)
    {
        await using var data = await store.OpenAsync(video.StreamPath + "index.m3u8", 0, null, ct) ?? throw new FileNotFoundException("Streaming copy missing", video.StreamPath);
        using var reader = new StreamReader(data);
        var pieces = new List<Piece>();
        double start = 0;
        while (await reader.ReadLineAsync(ct) is { } line)
        {
            if (!line.StartsWith("#EXTINF:", StringComparison.Ordinal)) continue;
            var length = double.Parse(line["#EXTINF:".Length..].Split(',')[0], CultureInfo.InvariantCulture);
            pieces.Add(new Piece(pieces.Count, start, length));
            start += length;
        }
        return pieces.Count > 0 ? pieces : throw new InvalidOperationException("The streaming copy is empty.");
    }

    private static async Task<string?> ShootAsync(IObjectStore store, Video video, Piece piece, double at, string name, CancellationToken ct)
    {
        await using var data = await store.OpenAsync($"{video.StreamPath}seg_{piece.Number:00000}.ts", 0, MostBytes, ct);
        if (data is null) return null;
        using var memory = new MemoryStream();
        await data.CopyToAsync(memory, ct);
        if (memory.Length is 0 or >= MostBytes) return null;

        // Without an IV of its own, a piece uses its number in the playlist (RFC 8216, 5.2).
        var iv = new byte[16];
        BinaryPrimitives.WriteInt32BigEndian(iv.AsSpan(12), piece.Number);
        using var aes = Aes.Create();
        aes.Key = video.StreamKey;
        await File.WriteAllBytesAsync(name + ".ts", aes.DecryptCbc(memory.GetBuffer().AsSpan(0, (int)memory.Length), iv), ct);

        try
        {
            await Processor.RunAsync("ffmpeg", ["-v", "error", "-nostdin", "-y", "-protocol_whitelist", "file", "-f", "mpegts", "-i", name + ".ts",
                "-ss", at.ToString("F2", CultureInfo.InvariantCulture), "-map", "0:V:0", "-frames:v", "1",
                "-vf", "scale=400:300:force_original_aspect_ratio=decrease,pad=400:300:(ow-iw)/2:(oh-ih)/2,setsar=1", "-q:v", "3", name + ".jpg"], ct);
        }
        catch (InvalidOperationException) { return null; } // one bad place should not spoil the others
        return File.Exists(name + ".jpg") ? name + ".jpg" : null;
    }
}
