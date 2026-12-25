using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using DocQuery.Models;

namespace DocQuery.Services;

// Vector storage on Supabase Postgres (pgvector), accessed through the Supabase REST API.
// The table and functions are defined in supabase/schema.sql.
public class SupabaseVectorService
{
    private const string Table = "rest/v1/document_chunks";

    private readonly HttpClient _http;

    private static readonly JsonSerializerOptions _json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public SupabaseVectorService(IConfiguration config)
    {
        var url = config["Supabase:Url"]
            ?? throw new InvalidOperationException("Supabase:Url is not configured.");
        var secretKey = config["Supabase:SecretKey"];

        _http = new HttpClient { BaseAddress = new Uri($"{url.TrimEnd('/')}/") };

        if (!string.IsNullOrEmpty(secretKey))
        {
            _http.DefaultRequestHeaders.Add("apikey", secretKey);

            // Legacy service_role keys are JWTs and are also sent as a bearer token.
            if (secretKey.StartsWith("eyJ"))
                _http.DefaultRequestHeaders.Add("Authorization", $"Bearer {secretKey}");
        }
    }

    // A real table query, so health checks count as database activity.
    public async Task PingAsync(CancellationToken cancellationToken)
    {
        using var response = await _http.GetAsync($"{Table}?select=id&limit=1", cancellationToken);
        await EnsureOk(response);
    }

    public async Task InsertDocumentAsync(
        float[] embedding,
        string text,
        string documentName,
        int pageNumber,
        Guid documentId,
        string userId)
    {
        var row = new
        {
            UserId = userId,
            DocumentId = documentId,
            DocumentName = documentName,
            PageNumber = pageNumber,
            Content = text,
            Embedding = embedding
        };
        using var response = await _http.PostAsJsonAsync(Table, row, _json);
        await EnsureOk(response);
    }

    public async Task<List<DocumentList>> GetAllDocumentsAsync(string userId)
    {
        var rows = await CallAsync<DocumentRow>(
            "list_user_documents", new { MatchUserId = userId });

        return rows
            .Select(row => new DocumentList
            {
                DocumentId = row.DocumentId.ToString(),
                DocumentName = row.DocumentName
            })
            .ToList();
    }

    public async Task<List<SearchResult>> SearchAsync(
        float[] queryEmbedding,
        int limit = 3,
        string documentId = "",
        string userId = "")
    {
        var rows = await CallAsync<MatchRow>("match_document_chunks", new
        {
            QueryEmbedding = queryEmbedding,
            MatchUserId = userId,
            MatchDocumentId = string.IsNullOrWhiteSpace(documentId) ? (Guid?)null : Guid.Parse(documentId),
            MatchCount = limit
        });

        return rows
            .Select(row => new SearchResult
            {
                Text = row.Content,
                Document = row.DocumentName,
                PageNumber = row.PageNumber,
                Score = row.Score
            })
            .ToList();
    }

    public async Task<bool> DocumentBelongsToUserAsync(Guid documentId, string userId)
    {
        using var response = await _http.GetAsync(
            $"{Table}?select=id&limit=1&{OwnedDocument(documentId, userId)}");
        await EnsureOk(response);

        var rows = await response.Content.ReadFromJsonAsync<List<JsonElement>>();
        return rows?.Count > 0;
    }

    public async Task DeleteDocumentAsync(Guid documentId, string userId)
    {
        using var response = await _http.DeleteAsync($"{Table}?{OwnedDocument(documentId, userId)}");
        await EnsureOk(response);
    }

    private static string OwnedDocument(Guid documentId, string userId) =>
        $"user_id=eq.{Uri.EscapeDataString(userId)}&document_id=eq.{documentId}";

    private async Task<List<T>> CallAsync<T>(string function, object arguments)
    {
        using var response = await _http.PostAsJsonAsync($"rest/v1/rpc/{function}", arguments, _json);
        await EnsureOk(response);
        return await response.Content.ReadFromJsonAsync<List<T>>(_json) ?? [];
    }

    private static async Task EnsureOk(HttpResponseMessage response)
    {
        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException(
                $"Supabase {(int)response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
    }

    private record DocumentRow(Guid DocumentId, string DocumentName);
    private record MatchRow(string Content, string DocumentName, int PageNumber, float Score);
}
