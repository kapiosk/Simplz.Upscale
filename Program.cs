using System.Diagnostics;
using System.Text.Json;
using Simplz.Upscale;

Console.OutputEncoding = System.Text.Encoding.UTF8;

try
{
    if (args is ["--worker", ..] && Array.IndexOf(args, "--log") is > 0 and var log && log + 1 < args.Length)
        Console.SetOut(new StreamWriter(args[log + 1], append: true) { AutoFlush = true });
    if (args is ["--worker", var address, ..])
        return await new Worker(address, Options.FindRoot(), args.Contains("--alongside")).RunAsync();

    var options = Options.Parse(args);
    if (options is null)
    {
        Console.WriteLine(Options.Usage);
        return 1;
    }

    var upscaler = new Upscaler(options);
    var failures = 0;

    foreach (var job in options.LoadJobs())
    {
        try
        {
            upscaler.Run(job);
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException)
        {
            // One bad video must not stop an overnight batch.
            failures++;
            Log.Write($"FAILED {job.File}: {ex.Message}");
        }
    }

    Log.Write(failures == 0 ? "All done." : $"Finished with {failures} failure(s).");
    return failures == 0 ? 0 : 2;
}
catch (Exception ex) when (ex is ArgumentException or FormatException or JsonException or IOException)
{
    Console.Error.WriteLine(ex.Message);
    return 1;
}

namespace Simplz.Upscale
{
    /// <param name="File">Video file name, relative to the video folder.</param>
    /// <param name="Strength">How much of the AI picture to mix in: 0 = none, 1 = all.</param>
    /// <param name="AiInputHeight">Shrink to this height before the AI pass, for soft sources stored larger than their real detail.</param>
    /// <param name="Restore">Colour, picture and sound repair for old tapes and film.</param>
    /// <param name="Redraw">Let the sharpener redraw fine detail instead of the quick AI pass.</param>
    public sealed record Job(string File, double Strength = 0.5, int? AiInputHeight = null, Restoration? Restore = null, bool Redraw = false);

    public sealed record Options(string Folder, string? Single, double Strength, double? Start, double? Duration, int SegmentSeconds, string Root)
    {
        public const string Usage = """
            Simplz.Upscale <video folder> [options]

              --file <name>        Process one video instead of the list in jobs.json
              --strength <0..1>    AI mix for --file (default 0.5)
              --start <seconds>    Preview: start here
              --duration <seconds> Preview: process only this much
              --segment <seconds>  Length of each resumable segment (default 60)

            Simplz.Upscale --worker <web app address> [--alongside] [--log <file>]

              Processes the restorations requested in the web app until stopped.
              Whole videos wait while a batch runs on this computer, unless --alongside is given.
              The token is read from WORKER_TOKEN, or from .env in the project folder.
            """;

        public static Options? Parse(string[] args)
        {
            if (args.Length == 0 || args[0].StartsWith('-')) return null;

            string? file = null;
            double strength = 0.5;
            double? start = null, duration = null;
            var segment = 60;

            for (var i = 1; i < args.Length; i += 2)
            {
                if (i + 1 >= args.Length) throw new ArgumentException($"Missing value for {args[i]}");
                var value = args[i + 1];
                switch (args[i])
                {
                    case "--file": file = value; break;
                    case "--strength": strength = double.Parse(value); break;
                    case "--start": start = double.Parse(value); break;
                    case "--duration": duration = double.Parse(value); break;
                    case "--segment": segment = int.Parse(value); break;
                    default: throw new ArgumentException($"Unknown option {args[i]}\n{Usage}");
                }
            }

            var folder = Path.GetFullPath(args[0]);
            if (!Directory.Exists(folder)) throw new ArgumentException($"Folder not found: {folder}");
            return new Options(folder, file, strength, start, duration, segment, FindRoot());
        }

        public IEnumerable<Job> LoadJobs()
        {
            var json = System.IO.File.ReadAllText(Path.Combine(Root, "jobs.json"));
            var jobs = JsonSerializer.Deserialize<List<Job>>(json, JsonSerializerOptions.Web) ?? [];
            if (Single is not null)
                jobs = [jobs.Find(j => j.File == Single) ?? new Job(Single, Strength)];
            foreach (var job in jobs)
                if (job.Strength is < 0 or > 1) throw new ArgumentException($"{job.File}: strength must be between 0 and 1");
            return jobs;
        }

        // Walk up from bin/ to the project folder, where tools/ and work/ live.
        public static string FindRoot()
        {
            for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
                if (System.IO.File.Exists(Path.Combine(dir.FullName, "Simplz.Upscale.csproj"))) return dir.FullName;
            return AppContext.BaseDirectory; // a downloaded build: tools, .env and work are next to the program
        }
    }

    public static class Log
    {
        public static void Write(string message) => Console.WriteLine($"{DateTime.Now:HH:mm:ss} {message}");
    }

    public static class Tool
    {
        /// <summary>Stops the running program, and any later one, when cancelled.</summary>
        public static CancellationToken Stop { get; set; }

        /// <summary>Runs a program that writes a picture to its standard output. Empty when it fails.</summary>
        public static byte[] RunBytes(string exe, params string[] arguments)
        {
            var info = new ProcessStartInfo(exe) { RedirectStandardOutput = true };
            foreach (var argument in arguments) info.ArgumentList.Add(argument);
            using var process = Process.Start(info) ?? throw new InvalidOperationException($"Could not start {exe}");
            using var data = new MemoryStream();
            process.StandardOutput.BaseStream.CopyTo(data);
            process.WaitForExit();
            Stop.ThrowIfCancellationRequested();
            return process.ExitCode == 0 ? data.ToArray() : [];
        }

        /// <summary>Runs a program, returns its standard output, and throws with its error text if it fails.</summary>
        public static string Run(string exe, string workingDirectory, params string[] arguments)
        {
            var info = new ProcessStartInfo(exe)
            {
                WorkingDirectory = workingDirectory,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = System.Text.Encoding.UTF8,
                StandardErrorEncoding = System.Text.Encoding.UTF8,
            };
            foreach (var argument in arguments) info.ArgumentList.Add(argument);

            using var process = Process.Start(info) ?? throw new InvalidOperationException($"Could not start {exe}");
            using var stopping = Stop.Register(() => { try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { } });
            var error = process.StandardError.ReadToEndAsync();
            var output = process.StandardOutput.ReadToEnd();
            process.WaitForExit();
            Stop.ThrowIfCancellationRequested();

            if (process.ExitCode != 0)
            {
                var text = error.Result.Trim();
                throw new InvalidOperationException(
                    $"{Path.GetFileName(exe)} exited with {process.ExitCode}: {text[Math.Max(0, text.Length - 800)..]}");
            }
            return output;
        }
    }
}
