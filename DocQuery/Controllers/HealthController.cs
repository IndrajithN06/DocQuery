using DocQuery.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace DocQuery.Controllers;

[ApiController]
[AllowAnonymous]
[Route("api/health")]
public class HealthController : ControllerBase
{
    private readonly SupabaseVectorService _vectorStore;
    private readonly ILogger<HealthController> _logger;

    public HealthController(SupabaseVectorService vectorStore, ILogger<HealthController> logger)
    {
        _vectorStore = vectorStore;
        _logger = logger;
    }

    // Always 200 while the API is up, so Render does not restart it over a Supabase outage.
    // The "supabase" field reports the database and the query keeps the free project active.
    [HttpGet]
    public async Task<IActionResult> Get()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        try
        {
            await _vectorStore.PingAsync(timeout.Token);
            return Ok(new { status = "ok", supabase = "ok" });
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Supabase health check failed.");
            return Ok(new { status = "degraded", supabase = "unreachable" });
        }
    }
}
