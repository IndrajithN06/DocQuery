using DocQuery.Services;
using Microsoft.AspNetCore.Mvc;

namespace DocQuery.Controllers;

[ApiController]
[Microsoft.AspNetCore.Authorization.Authorize]
[Route("api/[controller]")]
public class SupabaseController : ControllerBase
{
    private readonly SupabaseVectorService _vectorStore;
    private readonly ILlmService _llmService;
    private readonly ICurrentUserService _currentUser;

    public SupabaseController(
        SupabaseVectorService vectorStore,
        ILlmService llmService,
        ICurrentUserService currentUser)
    {
        _vectorStore = vectorStore;
        _llmService = llmService;
        _currentUser = currentUser;
    }

    [HttpPost("search")]
    public async Task<IActionResult> Search(
    [FromBody] SearchRequest request)
    {
        var queryEmbedding =
            await _llmService.GenerateEmbeddingAsync(request.Query);

        var results =
            await _vectorStore.SearchAsync(
                queryEmbedding,
                request.Limit,
                userId: _currentUser.UserId);

        return Ok(results);
    }

    public class SearchRequest
    {
        public string Query { get; set; } = string.Empty;

        public int Limit { get; set; } = 3;
    }
}
