using DocQuery.Services;
using Microsoft.AspNetCore.Mvc;


namespace DocQuery.Controllers;

[ApiController]
[Microsoft.AspNetCore.Authorization.Authorize]
[Route("api/[controller]")]
public class DocumentController : ControllerBase
{
    private readonly PdfService _pdfService;
    private readonly TextChunker _textChunker;
    private readonly ILlmService _llmService;
    private readonly SupabaseVectorService _vectorStore;
    private readonly ICurrentUserService _currentUser;

    public DocumentController(
        PdfService pdfService,
        TextChunker textChunker,
        SupabaseVectorService vectorStore,
        ILlmService llmService,
        ICurrentUserService currentUser)
    {
        _pdfService = pdfService;
        _textChunker=textChunker;
        _vectorStore = vectorStore;
        _llmService = llmService;
        _currentUser = currentUser;

    }

    [HttpPost("upload")]
    public async Task<IActionResult> Upload(IFormFile file)
    {
        if (file == null || file.Length == 0)
        {
            return BadRequest("Please upload a PDF file.");
        }

        if (!Path.GetExtension(file.FileName)
            .Equals(".pdf", StringComparison.OrdinalIgnoreCase))
        {
            return BadRequest("Only PDF files are supported.");
        }

        using var stream = file.OpenReadStream();

        // 1. Extract pages
        var pages = _pdfService.ExtractPages(stream);

        // 2. Split pages into chunks
        var chunks = _textChunker.ChunkPages(pages);

        Guid documentId = Guid.NewGuid();
        var userId = _currentUser.UserId;

        // 3. Generate embeddings and store each chunk
        for (var i = 0; i < chunks.Count; i++)
        {
            var chunk = chunks[i];

            var embedding =
                await _llmService.GenerateEmbeddingAsync(chunk.Text);

            await _vectorStore.InsertDocumentAsync(
                embedding: embedding,
                text: chunk.Text,
                documentName: file.FileName,
                pageNumber: chunk.PageNumber,
                documentId: documentId,
                userId: userId
                );
        }

        return Ok(new
        {
            fileName = file.FileName,
            chunkCount = chunks.Count,
            message = "Document uploaded and indexed successfully.",
            documentId= documentId.ToString()
        });
    }

    [HttpGet("list-documents")]
    public async Task<IActionResult> List()
    {
        var documents = await _vectorStore.GetAllDocumentsAsync(_currentUser.UserId);
        return Ok(documents);
    }

    [HttpDelete("{documentId:guid}")]
    public async Task<IActionResult> Delete(Guid documentId)
    {
        var userId = _currentUser.UserId;

        if (!await _vectorStore.DocumentBelongsToUserAsync(documentId, userId))
        {
            return NotFound();
        }

        await _vectorStore.DeleteDocumentAsync(documentId, userId);
        return NoContent();
    }
}
