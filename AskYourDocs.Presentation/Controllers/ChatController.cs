using AskYourDocs.Presentation.Dtos;
using AskYourDocs.Presentation.Interfaces;
using Microsoft.AspNetCore.Mvc;
using static AskYourDocs.Presentation.Dtos.ChatRequestDto;

namespace AskYourDocs.Presentation.Controllers;

[Route("api/[controller]")]
[ApiController]
public class ChatController(IChatService svc) : ControllerBase
{
    private readonly IChatService _svc = svc;

    [HttpPost]
    public async Task<ActionResult<GeneralResponse<ChatResponseDto>>> Ask([FromBody] ChatRequest req)
    {
        if (string.IsNullOrWhiteSpace(req.Question))
            return BadRequest(GeneralResponse<ChatResponseDto>.Fail("question is required"));
        try
        {
            var result = await _svc.AskAsync(req.Question, 5);
            return GeneralResponse<ChatResponseDto>.Ok(result);
        }
        catch (Exception ex)
        {
            return BadRequest(GeneralResponse<ChatResponseDto>.Fail("chat failed", new { ex.Message }));
        }
    }
}
