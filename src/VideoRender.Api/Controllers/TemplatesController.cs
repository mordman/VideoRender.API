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

    /// <summary>
    /// Детали шаблона: метаданные, пример данных и полный HTML-код.
    /// </summary>
    [HttpGet("{name}")]
    [ProducesResponseType(typeof(TemplateDetailsResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public ActionResult<TemplateDetailsResponse> GetTemplate(string name)
    {
        TemplateDetailsResponse? details = _templates.GetTemplateDetails(name);
        if (details is null) return NotFoundProblem(name);
        return Ok(details);
    }

    /// <summary>
    /// Создаёт шаблон. HTML должен быть самодостаточным (1280×720) и реализовывать
    /// контракт window.initTemplate(data); строка template-meta генерируется из метаданных.
    /// </summary>
    [HttpPost]
    [ProducesResponseType(typeof(TemplateDetailsResponse), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> CreateTemplate([FromBody] TemplateUpsertRequest request, CancellationToken cancellationToken)
    {
        TemplateCrudResult result = await _templates.CreateTemplateAsync(request, cancellationToken);
        if (result.Status != TemplateCrudStatus.Ok) return CrudProblem(result);

        _logger.LogInformation("POST /api/templates: создан шаблон {Template}", request.Name);
        return Created($"/api/templates/{request.Name}", _templates.GetTemplateDetails(request.Name!));
    }

    /// <summary>
    /// Обновляет шаблон (метаданные, HTML и пример данных). Имя берётся из маршрута.
    /// </summary>
    [HttpPut("{name}")]
    [ProducesResponseType(typeof(TemplateDetailsResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> UpdateTemplate(string name, [FromBody] TemplateUpsertRequest request, CancellationToken cancellationToken)
    {
        TemplateCrudResult result = await _templates.UpdateTemplateAsync(name, request, cancellationToken);
        if (result.Status != TemplateCrudStatus.Ok) return CrudProblem(result);

        _logger.LogInformation("PUT /api/templates/{Template}: шаблон обновлён", name);
        return Ok(_templates.GetTemplateDetails(name));
    }

    /// <summary>
    /// Удаляет шаблон и его sample-файл.
    /// </summary>
    [HttpDelete("{name}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> DeleteTemplate(string name, CancellationToken cancellationToken)
    {
        TemplateCrudResult result = await _templates.DeleteTemplateAsync(name, cancellationToken);
        if (result.Status != TemplateCrudStatus.Ok) return CrudProblem(result);

        _logger.LogInformation("DELETE /api/templates/{Template}: шаблон удалён", name);
        return NoContent();
    }

    private ObjectResult CrudProblem(TemplateCrudResult result)
    {
        int status = result.Status switch
        {
            TemplateCrudStatus.ValidationError => StatusCodes.Status400BadRequest,
            TemplateCrudStatus.NotFound => StatusCodes.Status404NotFound,
            TemplateCrudStatus.Conflict => StatusCodes.Status409Conflict,
            _ => StatusCodes.Status500InternalServerError
        };
        return StatusCode(status, new ProblemDetails
        {
            Title = "Операция с шаблоном не выполнена",
            Detail = result.Error,
            Status = status
        });
    }

    private ObjectResult NotFoundProblem(string name) => StatusCode(StatusCodes.Status404NotFound, new ProblemDetails
    {
        Title = "Шаблон не найден",
        Detail = $"Шаблон '{name}' не существует.",
        Status = StatusCodes.Status404NotFound
    });
}
