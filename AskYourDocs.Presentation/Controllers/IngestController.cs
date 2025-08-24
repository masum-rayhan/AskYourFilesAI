using AskYourDocs.Presentation.Dtos;
using AskYourDocs.Presentation.Interfaces;
using Microsoft.AspNetCore.Mvc;

namespace AskYourDocs.Presentation.Controllers;

[Route("api/[controller]")]
[ApiController]
public class IngestController : ControllerBase
{
    private readonly IIngestService _svc;
    private readonly IConfiguration _cfg;

    public IngestController(IIngestService svc, IConfiguration cfg)
    {
        _svc = svc; _cfg = cfg;
    }

    [HttpPost]
    public async Task<ActionResult<GeneralResponse<object>>> Ingest([FromBody] IngestRequestDto req)
    {
        try
        {
            var chunkSize = int.TryParse(_cfg["Ingest:ChunkSize"], out var cs) ? cs : 800;
            var chunkOverlap = int.TryParse(_cfg["Ingest:ChunkOverlap"], out var co) ? co : 100;

            var (indexed, files, folder) = await _svc.IngestAsync(req.Folder, chunkSize, chunkOverlap);
            return GeneralResponse<object>.Ok(new { indexed, files, folder }, "Ingestion completed");
        }
        catch (Exception ex)
        {
            return BadRequest(GeneralResponse<object>.Fail("Ingestion failed", new { ex.Message }));
        }
    }
}
