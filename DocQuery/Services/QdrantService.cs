using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using DocQuery.Models;

namespace DocQuery.Services;

public class QdrantService
{
    private readonly HttpClient _http;
    private const string CollectionName = "docquery_documents";

    private static readonly JsonSerializerOptions _json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public QdrantService(IConfiguration config)
    {
        var host = config["Qdrant:Host"] ?? "localhost";
        var port = config.GetValue<int>("Qdrant:Port", 6333);
        var useHttps = config.GetValue<bool>("Qdrant:UseHttps");
        var scheme = useHttps ? "https" : "http";
        var apiKey = config["Qdrant:ApiKey"];

        _http = new HttpClient
        {
            BaseAddress = new Uri($"{scheme}://{host}:{port}")
        };

        if (!string.IsNullOrEmpty(apiKey))
            _http.DefaultRequestHeaders.Add("api-key", apiKey);
    }

    public async Task CreateCollectionAsync()
    {
        var collectionsResp = await _http.GetFromJsonAsync<QdrantCollectionsResult>(
            "/collections", _json);

        bool exists = collectionsResp?.Result?.Collections
            .Any(c => c.Name == CollectionName) ?? false;

        if (!exists)
        {
            var body = new { vectors = new { size = 768, distance = "Cosine" } };
            var r = await _http.PutAsJsonAsync($"/collections/{CollectionName}", body, _json);
            r.EnsureSuccessStatusCode();
        }

        var infoResp = await _http.GetFromJsonAsync<QdrantCollectionInfoResult>(
            $"/collections/{CollectionName}", _json);

        var schema = infoResp?.Result?.PayloadSchema ?? [];

        if (!schema.ContainsKey("documentId"))
        {
            var body = new { field_name = "documentId", field_schema = "keyword" };
            var r = await _http.PutAsJsonAsync(
                $"/collections/{CollectionName}/field-index", body, _json);
            r.EnsureSuccessStatusCode();
        }

        if (!schema.ContainsKey("userId"))
        {
            var body = new { field_name = "userId", field_schema = "keyword" };
            var r = await _http.PutAsJsonAsync(
                $"/collections/{CollectionName}/field-index", body, _json);
            r.EnsureSuccessStatusCode();
        }
    }

    public async Task ResetCollectionAsync()
    {
        await _http.DeleteAsync($"/collections/{CollectionName}");

        var body = new { vectors = new { size = 768, distance = "Cosine" } };
        var r = await _http.PutAsJsonAsync($"/collections/{CollectionName}", body, _json);
        r.EnsureSuccessStatusCode();
    }

    public async Task InsertDocumentAsync(
        ulong id,
        float[] embedding,
        string text,
        string documentName,
        int pageNumber,
        Guid documentId,
        string userId)
    {
        var body = new
        {
            points = new[]
            {
                new
                {
                    id = id,
                    vector = embedding,
                    payload = new Dictionary<string, object>
                    {
                        ["text"] = text,
                        ["document"] = documentName,
                        ["pageNumber"] = pageNumber,
                        ["documentId"] = documentId.ToString(),
                        ["userId"] = userId
                    }
                }
            }
        };
        var r = await _http.PutAsJsonAsync($"/collections/{CollectionName}/points", body, _json);
        r.EnsureSuccessStatusCode();
    }

    public async Task<List<DocumentList>> GetAllDocumentsAsync(string userId)
    {
        var uniqueDocuments = new Dictionary<string, string>();
        ulong? offset = null;

        while (true)
        {
            var body = new
            {
                filter = BuildFilter(userId),
                limit = 100,
                with_payload = true,
                with_vector = false,
                offset
            };

            var resp = await _http.PostAsJsonAsync(
                $"/collections/{CollectionName}/points/scroll", body, _json);
            resp.EnsureSuccessStatusCode();

            var scrollResult = await resp.Content.ReadFromJsonAsync<QdrantScrollResult>(_json);
            if (scrollResult?.Result == null) break;

            foreach (var point in scrollResult.Result.Points)
            {
                if (point.Payload.TryGetValue("document", out var docEl) &&
                    point.Payload.TryGetValue("documentId", out var docIdEl))
                {
                    var docName = docEl.GetString() ?? "";
                    var docId = docIdEl.GetString() ?? "";
                    if (!uniqueDocuments.ContainsKey(docId))
                        uniqueDocuments[docId] = docName;
                }
            }

            if (scrollResult.Result.NextPageOffset == null) break;
            offset = scrollResult.Result.NextPageOffset;
        }

        return uniqueDocuments
            .Select(kvp => new DocumentList
            {
                DocumentId = kvp.Key,
                DocumentName = kvp.Value
            })
            .ToList();
    }

    public async Task<List<SearchResult>> SearchAsync(
        float[] queryEmbedding,
        ulong limit = 3,
        string documentId = "",
        string userId = "")
    {
        var body = new
        {
            vector = queryEmbedding,
            filter = BuildFilter(userId, documentId),
            limit,
            with_payload = true
        };

        var resp = await _http.PostAsJsonAsync(
            $"/collections/{CollectionName}/points/search", body, _json);
        resp.EnsureSuccessStatusCode();

        var searchResult = await resp.Content.ReadFromJsonAsync<QdrantSearchResult>(_json);

        return (searchResult?.Result ?? [])
            .Select(r =>
            {
                r.Payload.TryGetValue("text", out var textEl);
                r.Payload.TryGetValue("document", out var docEl);
                r.Payload.TryGetValue("pageNumber", out var pageEl);

                return new SearchResult
                {
                    Text = textEl.GetString() ?? "",
                    Document = docEl.GetString() ?? "",
                    Score = r.Score,
                    PageNumber = pageEl.ValueKind == JsonValueKind.Number
                        ? pageEl.GetInt32()
                        : 0
                };
            })
            .ToList();
    }

    public async Task<bool> DocumentBelongsToUserAsync(Guid documentId, string userId)
    {
        var body = new
        {
            filter = BuildFilter(userId, documentId.ToString()),
            limit = 1,
            with_payload = false,
            with_vector = false
        };
        var resp = await _http.PostAsJsonAsync(
            $"/collections/{CollectionName}/points/scroll", body, _json);
        resp.EnsureSuccessStatusCode();

        var result = await resp.Content.ReadFromJsonAsync<QdrantScrollResult>(_json);
        return result?.Result?.Points.Count > 0;
    }

    public async Task DeleteDocumentAsync(Guid documentId, string userId)
    {
        var body = new { filter = BuildFilter(userId, documentId.ToString()) };
        var r = await _http.PostAsJsonAsync(
            $"/collections/{CollectionName}/points/delete", body, _json);
        r.EnsureSuccessStatusCode();
    }

    private static object BuildFilter(string userId, string? documentId = null)
    {
        var must = new List<object>
        {
            new { key = "userId", match = new { value = userId } }
        };

        if (!string.IsNullOrWhiteSpace(documentId))
            must.Add(new { key = "documentId", match = new { value = documentId } });

        return new { must };
    }

    // ── Response shapes ──────────────────────────────────────────────────────

    private record QdrantCollectionsResult(QdrantCollectionsList? Result);
    private record QdrantCollectionsList(List<QdrantCollectionItem> Collections);
    private record QdrantCollectionItem(string Name);

    private record QdrantCollectionInfoResult(QdrantCollectionInfo? Result);
    private record QdrantCollectionInfo(
        [property: JsonPropertyName("payload_schema")]
        Dictionary<string, JsonElement> PayloadSchema);

    private record QdrantScrollResult(QdrantScrollData? Result);
    private record QdrantScrollData(
        List<QdrantPoint> Points,
        [property: JsonPropertyName("next_page_offset")]
        ulong? NextPageOffset);
    private record QdrantPoint(
        ulong Id,
        Dictionary<string, JsonElement> Payload);

    private record QdrantSearchResult(List<QdrantScoredPoint>? Result);
    private record QdrantScoredPoint(
        ulong Id,
        float Score,
        Dictionary<string, JsonElement> Payload);
}
