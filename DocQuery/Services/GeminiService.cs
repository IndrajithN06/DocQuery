using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace DocQuery.Services;

public class GeminiService : ILlmService
{
    private const int MaxAttempts = 5;

    private readonly HttpClient _http;
    private readonly string _chatModel;
    private readonly string _embeddingModel;

    public GeminiService(HttpClient http, IConfiguration config)
    {
        var apiKey = config["Gemini:ApiKey"]
            ?? throw new InvalidOperationException("Gemini:ApiKey missing");
        _http = http;
        _http.DefaultRequestHeaders.TryAddWithoutValidation("x-goog-api-key", apiKey);
        _chatModel = config["Gemini:ChatModel"] ?? "gemini-3.5-flash-lite";
        _embeddingModel = config["Gemini:EmbeddingModel"] ?? "gemini-embedding-2";
    }

    public async Task<string> GenerateAsync(string prompt)
    {
        var body = new { contents = new[] { new { parts = new[] { new { text = prompt } } } } };
        var response = await PostAsync($"v1beta/models/{_chatModel}:generateContent", body);

        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return doc.RootElement.GetProperty("candidates")[0]
            .GetProperty("content").GetProperty("parts")[0]
            .GetProperty("text").GetString() ?? string.Empty;
    }

    public async Task<float[]> GenerateEmbeddingAsync(string text)
    {
        var body = new
        {
            model = $"models/{_embeddingModel}",
            content = new { parts = new[] { new { text } } },
            outputDimensionality = 768
        };
        var response = await PostAsync($"v1beta/models/{_embeddingModel}:embedContent", body);

        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var root = doc.RootElement;
        var values = root.TryGetProperty("embedding", out var single)
            ? single.GetProperty("values")
            : root.GetProperty("embeddings")[0].GetProperty("values");

        return values.EnumerateArray().Select(v => v.GetSingle()).ToArray();
    }

    // The free tier limits requests per minute, so on a 429 wait as long as Gemini asks and try again.
    private async Task<HttpResponseMessage> PostAsync(string url, object body)
    {
        for (var attempt = 1; ; attempt++)
        {
            var response = await _http.PostAsJsonAsync(url, body);
            if (response.IsSuccessStatusCode)
                return response;

            var status = response.StatusCode;
            var error = await response.Content.ReadAsStringAsync();
            response.Dispose();

            if (status != HttpStatusCode.TooManyRequests || attempt == MaxAttempts)
                throw new HttpRequestException($"Gemini {(int)status}: {error}", null, status);

            await Task.Delay(RetryDelay(error));
        }
    }

    private static TimeSpan RetryDelay(string error)
    {
        var match = Regex.Match(error, @"retry in ([0-9]+(?:\.[0-9]+)?)s", RegexOptions.IgnoreCase);
        var seconds = match.Success
            ? double.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture)
            : 30;

        return TimeSpan.FromSeconds(Math.Min(seconds, 60) + 1);
    }
}
