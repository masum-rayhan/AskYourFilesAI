using AskYourDocs.Presentation.Dtos;
using AskYourDocs.Presentation.Settings;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace AskYourDocs.Presentation.Controllers
{
    [Route("api/[controller]")]
    [ApiController]
    public class HealthController : ControllerBase
    {
        private readonly ElasticsearchSettings _es;
        private readonly OllamaSettings _ol;

        public HealthController(IOptions<ElasticsearchSettings> es, IOptions<OllamaSettings> ol)
        {
            _es = es.Value; _ol = ol.Value;
        }

        [HttpGet]
        public ActionResult<GeneralResponse<object>> Get()
            => GeneralResponse<object>.Ok(new
            {
                ok = true,
                esBase = _es.BaseUrl,
                esIndex = _es.Index,
                ollama = _ol.BaseUrl,
                embedModel = _ol.EmbedModel,
                chatModel = _ol.ChatModel
            });
    }
}
