using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;
using VideoRender.Api.Contracts;
using VideoRender.Api.Hubs;
using VideoRender.Api.Services;

namespace VideoRender.Api.Controllers;

[ApiController]
[Route("api/render")]
[Produces("application/json")]
public class RenderController : ControllerBase
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly TemplatesProvider _templates;
    private readonly RenderJobQueue _queue;
    private readonly HtmlVideoRenderer _renderer;
    private readonly FfmpegEncoder _encoder;
    private readonly VideoStorage _storage;
    private readonly RenderPipeline _pipeline;
    private readonly IHubContext<RenderHub> _hubContext;
    private readonly ILogger<RenderController> _logger;

    public RenderController(
        TemplatesProvider templates,
        RenderJobQueue queue,
        HtmlVideoRenderer renderer,
        FfmpegEncoder encoder,
        VideoStorage storage,
        RenderPipeline pipeline,
        IHubContext<RenderHub> hubContext,
        ILogger<RenderController> logger)
    {
        _templates = templates;
        _queue = queue;
        _renderer = renderer;
        _encoder = encoder;
        _storage = storage;
        _pipeline = pipeline;
        _hubContext = hubContext;
        _logger = logger;
    }

    /// <summary>
    /// Синхронный рендер: задача выполняется в рамках HTTP-запроса.
    /// При ?asFile=true возвращает поток файла вместо JSON.
    /// </summary>
    [HttpPost("sync")]
    [ProducesResponseType(typeof(RenderResultResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status500InternalServerError)]
    public async Task<IActionResult> RenderSync([FromBody] RenderSyncRequest request, [FromQuery] bool asFile = false, CancellationToken cancellationToken = default)
    {
        string? validationError = _templates.ValidateRequest(request.TemplateName, request.DurationSeconds, out _);
        if (validationError is not null)
        {
            return BadRequest(new ProblemDetails
            {
                Title = "Некорректный запрос рендеринга",
                Detail = validationError,
                Status = StatusCodes.Status400BadRequest
            });
        }

        int duration = request.DurationSeconds ?? _templates.GetDefaultDuration(request.TemplateName);
        var job = new RenderJob
        {
            TemplateName = request.TemplateName,
            DurationSeconds = duration,
            AudioFileName = string.IsNullOrWhiteSpace(request.AudioFileName) ? null : request.AudioFileName,
            DataJson = request.Data.HasValue
                ? request.Data.Value.GetRawText()
                : "{}",
            IsSynchronous = true
        };

        _logger.LogInformation("POST /api/render/sync: шаблон {Template}, длительность {Duration}s, аудио {Audio}",
            job.TemplateName, job.DurationSeconds, job.AudioFileName ?? "нет");

        RenderJobState state = await _queue.EnqueueAsync(job);

        // Синхронный путь: ждём завершения прямо в запросе.
        RenderJobResult result = await _queue.WaitForCompletionAsync(job.JobId);

        if (!result.Succeeded)
        {
            return StatusCode(StatusCodes.Status500InternalServerError, new ProblemDetails
            {
                Title = "Рендер не удался",
                Detail = result.ErrorMessage,
                Status = StatusCodes.Status500InternalServerError
            });
        }

        if (asFile)
        {
            // Файл уже загружен в MinIO — отдаём его через redirect на presigned URL.
            string presigned = await _storage.GetPresignedUrlAsync(result.ObjectKey!, cancellationToken);
            return Redirect(presigned);
        }

        Response.Headers.Location = $"/api/render/status/{job.JobId}";
        return Ok(new RenderResultResponse
        {
            JobId = job.JobId,
            Status = RenderStage.Completed.ToStageString(),
            Stage = RenderStage.Completed.ToStageString(),
            ProgressPercent = 100,
            VideoUrl = result.VideoUrl,
            FileSizeBytes = result.FileSizeBytes,
            RenderTimeMs = result.RenderTimeMs,
            ObjectKey = result.ObjectKey
        });
    }

    /// <summary>
    /// Асинхронный рендер: задача ставится в очередь, сразу возвращается 202 + jobId.
    /// </summary>
    [HttpPost("async")]
    [ProducesResponseType(typeof(RenderAsyncAcceptedResponse), StatusCodes.Status202Accepted)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> RenderAsync([FromBody] RenderAsyncRequest request, CancellationToken cancellationToken = default)
    {
        string? validationError = _templates.ValidateRequest(request.TemplateName, request.DurationSeconds, out _);
        if (validationError is not null)
        {
            return BadRequest(new ProblemDetails
            {
                Title = "Некорректный запрос рендеринга",
                Detail = validationError,
                Status = StatusCodes.Status400BadRequest
            });
        }

        if (!string.IsNullOrWhiteSpace(request.WebhookUrl) &&
            !Uri.TryCreate(request.WebhookUrl, UriKind.Absolute, out _))
        {
            return BadRequest(new ProblemDetails
            {
                Title = "Некорректный webhookUrl",
                Detail = "webhookUrl должен быть абсолютным HTTP(S) URL.",
                Status = StatusCodes.Status400BadRequest
            });
        }

        int duration = request.DurationSeconds ?? _templates.GetDefaultDuration(request.TemplateName);
        var job = new RenderJob
        {
            TemplateName = request.TemplateName,
            DurationSeconds = duration,
            AudioFileName = string.IsNullOrWhiteSpace(request.AudioFileName) ? null : request.AudioFileName,
            DataJson = request.Data.HasValue
                ? request.Data.Value.GetRawText()
                : "{}",
            WebhookUrl = string.IsNullOrWhiteSpace(request.WebhookUrl) ? null : request.WebhookUrl,
            WebhookSecret = string.IsNullOrWhiteSpace(request.WebhookSecret) ? null : request.WebhookSecret,
            IsSynchronous = false
        };

        RenderJobState state = await _queue.EnqueueAsync(job);

        string baseUrl = $"{Request.Scheme}://{Request.Host}";
        _logger.LogInformation(
            "POST /api/render/async: задача {JobId} поставлена в очередь (шаблон {Template}, {Duration}s)",
            job.JobId, job.TemplateName, job.DurationSeconds);

        return Accepted(new RenderAsyncAcceptedResponse
        {
            JobId = job.JobId,
            Status = state.StageName,
            SignalRHubUrl = $"{baseUrl}/hubs/render",
            StatusUrl = $"/api/render/status/{job.JobId}"
        });
    }

    /// <summary>
    /// Статус задачи: stage, прогресс, videoUrl и ошибка (fallback для поллинга).
    /// </summary>
    [HttpGet("status/{jobId}")]
    [ProducesResponseType(typeof(RenderResultResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public IActionResult GetStatus(string jobId)
    {
        RenderJobState? state = _queue.GetState(jobId);
        if (state is null)
        {
            return NotFound(new ProblemDetails
            {
                Title = "Задача не найдена",
                Detail = $"Задача с jobId '{jobId}' не существует.",
                Status = StatusCodes.Status404NotFound
            });
        }

        return Ok(new RenderResultResponse
        {
            JobId = state.JobId,
            Status = state.StageName,
            Stage = state.StageName,
            ProgressPercent = state.ProgressPercent,
            VideoUrl = state.VideoUrl,
            FileSizeBytes = state.FileSizeBytes,
            RenderTimeMs = state.RenderTimeMs,
            Error = state.Error,
            ObjectKey = state.ObjectKey
        });
    }
}
