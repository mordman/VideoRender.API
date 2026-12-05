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

        string? videoParamsError = ValidateVideoParams(request.Width, request.Height, request.Quality);
        if (videoParamsError is not null)
        {
            return BadRequest(new ProblemDetails
            {
                Title = "Некорректные параметры видео",
                Detail = videoParamsError,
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
            Width = request.Width,
            Height = request.Height,
            Quality = request.Quality,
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
    /// Возвращает HTML-страницу, на которой основан рендер: шаблон + внедрённые
    /// данные (window.__renderData), без генерации видео. Тело запроса совпадает
    /// с POST /api/render/sync. Если задан audioFileName — звук встраивается в страницу
    /// (base64 data URI, autoplay/loop/controls). По умолчанию — JSON-конверт с полем html;
    /// при ?asFile=true — сам HTML (text/html).
    /// </summary>
    [HttpPost("page")]
    [ProducesResponseType(typeof(RenderPageResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    public IActionResult RenderPage([FromBody] RenderPageRequest request, [FromQuery] bool asFile = false)
    {
        string? validationError = _templates.ValidateRequest(request.TemplateName, request.DurationSeconds, out _);
        if (validationError is not null)
        {
            return BadRequest(new ProblemDetails
            {
                Title = "Некорректный запрос страницы",
                Detail = validationError,
                Status = StatusCodes.Status400BadRequest
            });
        }

        string? videoParamsError = ValidateVideoParams(request.Width, request.Height, request.Quality);
        if (videoParamsError is not null)
        {
            return BadRequest(new ProblemDetails
            {
                Title = "Некорректные параметры видео",
                Detail = videoParamsError,
                Status = StatusCodes.Status400BadRequest
            });
        }

        string? templateHtml = _templates.GetTemplateHtml(request.TemplateName);
        if (templateHtml is null)
        {
            return BadRequest(new ProblemDetails
            {
                Title = "Шаблон недоступен",
                Detail = $"Не удалось прочитать HTML шаблона '{request.TemplateName}'.",
                Status = StatusCodes.Status400BadRequest
            });
        }

        string? audioDataUri = null;
        if (!string.IsNullOrWhiteSpace(request.AudioFileName))
        {
            string? audioPath = _templates.GetAudioPath(request.AudioFileName);
            if (audioPath is null)
            {
                return BadRequest(new ProblemDetails
                {
                    Title = "Аудиофайл не найден",
                    Detail = $"Аудиофайл '{request.AudioFileName}' не найден в wwwroot/audio.",
                    Status = StatusCodes.Status400BadRequest
                });
            }
            audioDataUri = HtmlVideoRenderer.BuildAudioDataUri(audioPath);
        }

        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        string dataJson = request.Data.HasValue ? request.Data.Value.GetRawText() : "{}";
        string page = HtmlVideoRenderer.BuildDataPage(templateHtml, dataJson, request.Width, request.Height, audioDataUri);
        stopwatch.Stop();

        _logger.LogInformation("POST /api/render/page: шаблон {Template}, страница {Bytes} байт, asFile={AsFile}",
            request.TemplateName, page.Length, asFile);

        if (asFile)
        {
            return Content(page, "text/html; charset=utf-8");
        }

        return Ok(new RenderPageResponse
        {
            TemplateName = request.TemplateName,
            Status = RenderStage.Completed.ToStageString(),
            Stage = RenderStage.Completed.ToStageString(),
            ProgressPercent = 100,
            Html = page,
            PageSizeBytes = System.Text.Encoding.UTF8.GetByteCount(page),
            RenderTimeMs = stopwatch.ElapsedMilliseconds
        });
    }

    /// <summary>
    /// Асинхронная генерация страницы: задача ставится в очередь, сразу возвращается
    /// 202 + jobId (как POST /api/render/async). Готовый HTML — в поле pageHtml ответа
    /// GET /api/render/status/{jobId}; финальное событие RenderCompleted рассылается
    /// в SignalR-группу job-{jobId} (videoUrl = null). Поддержан webhookUrl/webhookSecret.
    /// </summary>
    [HttpPost("page/async")]
    [ProducesResponseType(typeof(RenderAsyncAcceptedResponse), StatusCodes.Status202Accepted)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> RenderPageAsync([FromBody] RenderPageRequest request, CancellationToken cancellationToken = default)
    {
        string? validationError = _templates.ValidateRequest(request.TemplateName, request.DurationSeconds, out _);
        if (validationError is not null)
        {
            return BadRequest(new ProblemDetails
            {
                Title = "Некорректный запрос страницы",
                Detail = validationError,
                Status = StatusCodes.Status400BadRequest
            });
        }

        string? videoParamsError = ValidateVideoParams(request.Width, request.Height, request.Quality);
        if (videoParamsError is not null)
        {
            return BadRequest(new ProblemDetails
            {
                Title = "Некорректные параметры видео",
                Detail = videoParamsError,
                Status = StatusCodes.Status400BadRequest
            });
        }

        if (!string.IsNullOrWhiteSpace(request.AudioFileName) && _templates.GetAudioPath(request.AudioFileName) is null)
        {
            return BadRequest(new ProblemDetails
            {
                Title = "Аудиофайл не найден",
                Detail = $"Аудиофайл '{request.AudioFileName}' не найден в wwwroot/audio.",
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

        var job = new RenderJob
        {
            TemplateName = request.TemplateName,
            DurationSeconds = request.DurationSeconds ?? _templates.GetDefaultDuration(request.TemplateName),
            AudioFileName = string.IsNullOrWhiteSpace(request.AudioFileName) ? null : request.AudioFileName,
            DataJson = request.Data.HasValue ? request.Data.Value.GetRawText() : "{}",
            Width = request.Width,
            Height = request.Height,
            Quality = request.Quality,
            WebhookUrl = string.IsNullOrWhiteSpace(request.WebhookUrl) ? null : request.WebhookUrl,
            WebhookSecret = string.IsNullOrWhiteSpace(request.WebhookSecret) ? null : request.WebhookSecret,
            IsSynchronous = false,
            IsPageJob = true
        };

        RenderJobState state = await _queue.EnqueueAsync(job);

        string baseUrl = $"{Request.Scheme}://{Request.Host}";
        _logger.LogInformation("POST /api/render/page/async: задача {JobId} поставлена в очередь (шаблон {Template})",
            job.JobId, job.TemplateName);

        return Accepted(new RenderAsyncAcceptedResponse
        {
            JobId = job.JobId,
            Status = state.StageName,
            SignalRHubUrl = $"{baseUrl}/hubs/render",
            StatusUrl = $"/api/render/status/{job.JobId}"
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

        string? videoParamsError = ValidateVideoParams(request.Width, request.Height, request.Quality);
        if (videoParamsError is not null)
        {
            return BadRequest(new ProblemDetails
            {
                Title = "Некорректные параметры видео",
                Detail = videoParamsError,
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
            Width = request.Width,
            Height = request.Height,
            Quality = request.Quality,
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
            PageHtml = state.PageHtml,
            FileSizeBytes = state.FileSizeBytes,
            RenderTimeMs = state.RenderTimeMs,
            Error = state.Error,
            ObjectKey = state.ObjectKey
        });
    }

    /// <summary>
    /// Валидация опциональных параметров видео: размеры (чётные, 16–4096 —
    /// требование yuv420p) и качество (low/medium/high).
    /// </summary>
    private static string? ValidateVideoParams(int? width, int? height, string? quality)
    {
        if (width.HasValue && (width.Value < 16 || width.Value > 4096 || width.Value % 2 != 0))
            return "width: чётное число от 16 до 4096 (требование формата yuv420p).";
        if (height.HasValue && (height.Value < 16 || height.Value > 4096 || height.Value % 2 != 0))
            return "height: чётное число от 16 до 4096 (требование формата yuv420p).";
        if (quality is not null && quality.ToLowerInvariant() is not ("low" or "medium" or "high"))
            return "quality: допустимы low, medium, high.";
        return null;
    }
}
