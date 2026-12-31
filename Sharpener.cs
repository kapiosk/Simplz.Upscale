namespace Simplz.Upscale;

/// <summary>
/// The optional container that redraws fine detail with a much heavier AI model (see docs/worker.md). It normally runs
/// on this computer; SHARPENER_URL says where when it does not.
/// </summary>
public static class Sharpener
{
    private static readonly HttpClient Client = new()
    {
        BaseAddress = new Uri((Environment.GetEnvironmentVariable("SHARPENER_URL") is { Length: > 0 } url ? url : "http://127.0.0.1:8491").TrimEnd('/') + "/"),
        Timeout = Timeout.InfiniteTimeSpan // one piece takes many minutes; the container itself notices when the graphics card hangs
    };

    public static async Task<bool> IsReadyAsync()
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        try
        {
            using var response = await Client.GetAsync("", limit.Token);
            return response.IsSuccessStatusCode;
        }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException) { return false; }
    }

    public static void Redraw(string input, string output, int skip)
    {
        for (var attempt = 1; ; attempt++)
        {
            using var file = File.OpenRead(input);
            using var request = new HttpRequestMessage(HttpMethod.Post, $"redraw?skip={skip}") { Content = new StreamContent(file) };
            request.Headers.Add("X-Worker", "1");
            using var response = Client.Send(request, HttpCompletionOption.ResponseHeadersRead, Tool.Stop);
            if (response.IsSuccessStatusCode)
            {
                using var result = File.Create(output);
                response.Content.ReadAsStream(Tool.Stop).CopyTo(result);
                return;
            }
            using var reader = new StreamReader(response.Content.ReadAsStream(Tool.Stop));
            var problem = $"the sharpener answered {(int)response.StatusCode}: {reader.ReadToEnd()}";
            if (response.StatusCode == System.Net.HttpStatusCode.ServiceUnavailable) throw new HttpRequestException(problem); // it is starting; the job continues later
            if (attempt == 3) throw new InvalidOperationException(problem);
            Log.Write($"  {problem}. Trying again.");
        }
    }
}
