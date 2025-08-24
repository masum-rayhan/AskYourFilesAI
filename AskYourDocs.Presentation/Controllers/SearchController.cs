using AskYourDocs.Presentation.Dtos;
using AskYourDocs.Presentation.Interfaces;
using Microsoft.AspNetCore.Mvc;

namespace AskYourDocs.Presentation.Controllers;

[Route("api/[controller]")]
[ApiController]
public class SearchController(ISearchService svc) : ControllerBase
{
    private readonly ISearchService _svc = svc;

    [HttpGet("baseline")]
    public async Task<IActionResult> Baseline([FromQuery] string query, int from = 0, int size = 10)
    {
        if (string.IsNullOrWhiteSpace(query))
            return BadRequest(GeneralResponse<object>.Fail("Query is required"));

        var json = await _svc.SearchBaselineAsync(query, from, size);
        return Content(json, "application/json");
    }

    [HttpGet("hybrid")]
    public async Task<IActionResult> Hybrid([FromQuery] string query, int from = 0, int size = 10)
    {
        if (string.IsNullOrWhiteSpace(query))
            return BadRequest(GeneralResponse<object>.Fail("Query is required"));

        var json = await _svc.SearchHybridAsync(query, from, size);
        return Content(json, "application/json");
    }
}
