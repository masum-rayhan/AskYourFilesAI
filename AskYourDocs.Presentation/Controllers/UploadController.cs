using AskYourDocs.Presentation.Dtos;
using AskYourDocs.Presentation.Interfaces;
using Microsoft.AspNetCore.Mvc;

namespace AskYourDocs.Presentation.Controllers;

[Route("api/[controller]")]
[ApiController]
public class UploadController : ControllerBase
{
    private readonly IIngestService _ingest;

    public UploadController(IIngestService ingest) { _ingest = ingest; }

    [HttpPost]
    [RequestSizeLimit(100_000_000)]
    public async Task<ActionResult<GeneralResponse<object>>> Upload([FromForm] List<IFormFile> files)
    {
        if (files is null || files.Count == 0)
            return BadRequest(GeneralResponse<object>.Fail("no files supplied"));

        var temp = Path.Combine(Path.GetTempPath(), "searchboost_uploads", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);

        foreach (var f in files)
        {
            var ext = Path.GetExtension(f.FileName).ToLowerInvariant();
            if (ext is not (".txt" or ".md"))
                return BadRequest(GeneralResponse<object>.Fail($"only .txt/.md supported now: {f.FileName}"));

            var dest = Path.Combine(temp, Path.GetFileName(f.FileName));
            using var fs = new FileStream(dest, FileMode.CreateNew);
            await f.CopyToAsync(fs);
        }

        var (indexed, fileNames, folder) = await _ingest.IngestAsync(temp);
        return GeneralResponse<object>.Ok(new { indexed, files = fileNames, folder }, "uploaded & ingested");
    }
}
