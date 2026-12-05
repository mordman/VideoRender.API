using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;
using VideoRender.Api.Contracts;
using VideoRender.Api.Hubs;
using VideoRender.Api.Services;

namespace VideoRender.Api.Controllers;

[ApiController]
[Route("api/templates")]
[Produces("application/json")]
public class TemplatesController : ControllerBase
{
    private readonly TemplatesProvider _templates;
    private readonly ILogger<TemplatesController> _logger;

    public TemplatesController(TemplatesProvider templates, ILogger<TemplatesController> logger)
    {
        _templates = templates;
        _logger = logger;
    }

    /// <summary>
    /// Список доступных шаблонов с описанием, длительностью, аудиодорожками и примером JSON.
    /// </summary>
    [HttpGet]
    [ProducesResponseType(typeof(TemplatesListResponse), StatusCodes.Status200OK)]
    public ActionResult<TemplatesListResponse> GetTemplates()
    {
        TemplatesListResponse response = _templates.GetTemplatesList();
        _logger.LogInformation("GET /api/templates: возвращено {Count} шаблонов", response.Count);
        return Ok(response);
    }
}
