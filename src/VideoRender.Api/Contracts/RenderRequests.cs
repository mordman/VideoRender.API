using System.Text.Json;
using System.Text.Json.Serialization;

namespace VideoRender.Api.Contracts;

/// <summary>
/// Тело запроса POST /api/render/sync.
/// </summary>
public class RenderSyncRequest
{
    /// <summary>Имя шаблона из GET /api/templates (например, "new_year").</summary>
    [JsonPropertyName("templateName")]
    public string TemplateName { get; set; } = string.Empty;

    /// <summary>Длительность итогового видео в секундах (по умолчанию — длительность шаблона).</summary>
    [JsonPropertyName("durationSeconds")]
    public int? DurationSeconds { get; set; }

    /// <summary>Имя аудиофайла из wwwroot/audio (null — видео без звука).</summary>
    [JsonPropertyName("audioFileName")]
    public string? AudioFileName { get; set; }

    /// <summary>Ширина видео в пикселях (опционально; по умолчанию Render:Width = 1280). Чётное, 16–4096.</summary>
    [JsonPropertyName("width")]
    public int? Width { get; set; }

    /// <summary>Высота видео в пикселях (опционально; по умолчанию Render:Height = 720). Чётное, 16–4096.</summary>
    [JsonPropertyName("height")]
    public int? Height { get; set; }

    /// <summary>Качество видео (опционально): low / medium / high. По умолчанию — Ffmpeg:Crf из конфигурации.</summary>
    [JsonPropertyName("quality")]
    public string? Quality { get; set; }

    /// <summary>JSON-данные, которые будут переданы в window.initTemplate(data) шаблона.</summary>
    [JsonPropertyName("data")]
    public JsonElement? Data { get; set; }
}

/// <summary>
/// Тело запроса POST /api/render/page: возвращает HTML-страницу, на которой
/// основан рендер (шаблон + внедрённые данные), без генерации видео.
/// Совпадает с телом POST /api/render/sync; durationSeconds и audioFileName
/// принимаются для совместимости, но на страницу не влияют.
/// </summary>
public class RenderPageRequest
{
    /// <summary>Имя шаблона из GET /api/templates.</summary>
    [JsonPropertyName("templateName")]
    public string TemplateName { get; set; } = string.Empty;

    /// <summary>Не используется при генерации страницы (принимается для совместимости с sync).</summary>
    [JsonPropertyName("durationSeconds")]
    public int? DurationSeconds { get; set; }

    /// <summary>Аудиодорожка из wwwroot/audio: встраивается в страницу как base64 data URI (autoplay, loop).</summary>
    [JsonPropertyName("audioFileName")]
    public string? AudioFileName { get; set; }

    /// <summary>Ширина видео (опционально): внедряется в данные шаблона как __width. Чётное, 16–4096.</summary>
    [JsonPropertyName("width")]
    public int? Width { get; set; }

    /// <summary>Высота видео (опционально): внедряется в данные шаблона как __height. Чётное, 16–4096.</summary>
    [JsonPropertyName("height")]
    public int? Height { get; set; }

    /// <summary>Не используется при генерации страницы (принимается для совместимости с sync).</summary>
    [JsonPropertyName("quality")]
    public string? Quality { get; set; }

    /// <summary>JSON-данные, которые будут внедрены в страницу как window.__renderData.</summary>
    [JsonPropertyName("data")]
    public JsonElement? Data { get; set; }

    /// <summary>URL вебхука (опционально, только для page/async).</summary>
    [JsonPropertyName("webhookUrl")]
    public string? WebhookUrl { get; set; }

    /// <summary>Секрет HMAC-SHA256 подписи вебхука (опционально, только для page/async).</summary>
    [JsonPropertyName("webhookSecret")]
    public string? WebhookSecret { get; set; }
}

/// <summary>
/// Тело ответа POST /api/render/page (JSON-режим, по умолчанию).
/// При ?asFile=true вместо JSON возвращается сам HTML (text/html).
/// </summary>
public class RenderPageResponse
{
    [JsonPropertyName("templateName")]
    public string TemplateName { get; set; } = string.Empty;

    [JsonPropertyName("status")]
    public string Status { get; set; } = string.Empty;

    [JsonPropertyName("stage")]
    public string? Stage { get; set; }

    [JsonPropertyName("progressPercent")]
    public int ProgressPercent { get; set; }

    /// <summary>Полный HTML страницы с внедрёнными данными.</summary>
    [JsonPropertyName("html")]
    public string Html { get; set; } = string.Empty;

    [JsonPropertyName("pageSizeBytes")]
    public long PageSizeBytes { get; set; }

    [JsonPropertyName("renderTimeMs")]
    public long? RenderTimeMs { get; set; }
}

/// <summary>
/// Тело запроса POST /api/render/async.
/// </summary>
public class RenderAsyncRequest
{
    /// <summary>Имя шаблона из GET /api/templates.</summary>
    [JsonPropertyName("templateName")]
    public string TemplateName { get; set; } = string.Empty;

    /// <summary>Длительность итогового видео в секундах.</summary>
    [JsonPropertyName("durationSeconds")]
    public int? DurationSeconds { get; set; }

    /// <summary>Имя аудиофайла из wwwroot/audio (null — видео без звука).</summary>
    [JsonPropertyName("audioFileName")]
    public string? AudioFileName { get; set; }

    /// <summary>Ширина видео в пикселях (опционально; по умолчанию Render:Width = 1280). Чётное, 16–4096.</summary>
    [JsonPropertyName("width")]
    public int? Width { get; set; }

    /// <summary>Высота видео в пикселях (опционально; по умолчанию Render:Height = 720). Чётное, 16–4096.</summary>
    [JsonPropertyName("height")]
    public int? Height { get; set; }

    /// <summary>Качество видео (опционально): low / medium / high. По умолчанию — Ffmpeg:Crf из конфигурации.</summary>
    [JsonPropertyName("quality")]
    public string? Quality { get; set; }

    /// <summary>JSON-данные для window.initTemplate(data).</summary>
    [JsonPropertyName("data")]
    public JsonElement? Data { get; set; }

    /// <summary>URL, на который будет отправлен вебхук после завершения задачи.</summary>
    [JsonPropertyName("webhookUrl")]
    public string? WebhookUrl { get; set; }

    /// <summary>Секрет для HMAC-SHA256 подписи вебхука (заголовок X-Webhook-Signature).</summary>
    [JsonPropertyName("webhookSecret")]
    public string? WebhookSecret { get; set; }
}

/// <summary>
/// Тело ответа POST /api/render/async (202 Accepted).
/// </summary>
public class RenderAsyncAcceptedResponse
{
    [JsonPropertyName("jobId")]
    public string JobId { get; set; } = string.Empty;

    [JsonPropertyName("status")]
    public string Status { get; set; } = string.Empty;

    /// <summary>Канал SignalR, на который клиент может подписаться (хаб /hubs/render, метод SubscribeToJob).</summary>
    [JsonPropertyName("signalRHubUrl")]
    public string SignalRHubUrl { get; set; } = string.Empty;

    /// <summary>Fallback-эндпоинт для поллинга статуса.</summary>
    [JsonPropertyName("statusUrl")]
    public string StatusUrl { get; set; } = string.Empty;
}

/// <summary>
/// Тело ответа успешного синхронного рендеринга и ответа GET /api/render/status/{jobId}.
/// </summary>
public class RenderResultResponse
{
    [JsonPropertyName("jobId")]
    public string JobId { get; set; } = string.Empty;

    [JsonPropertyName("status")]
    public string Status { get; set; } = string.Empty;

    [JsonPropertyName("stage")]
    public string? Stage { get; set; }

    /// <summary>Прогресс 0–100 (заполняется для статусного эндпоинта).</summary>
    [JsonPropertyName("progressPercent")]
    public int ProgressPercent { get; set; }

    [JsonPropertyName("videoUrl")]
    public string? VideoUrl { get; set; }

    /// <summary>HTML страницы для page-задач (POST /api/render/page/async); null для видео-задач.</summary>
    [JsonPropertyName("pageHtml")]
    public string? PageHtml { get; set; }

    [JsonPropertyName("fileSizeBytes")]
    public long? FileSizeBytes { get; set; }

    [JsonPropertyName("renderTimeMs")]
    public long? RenderTimeMs { get; set; }

    [JsonPropertyName("error")]
    public string? Error { get; set; }

    /// <summary>Только для статуса: есть ли живое подключение к MinIO-файлу.</summary>
    [JsonPropertyName("objectKey")]
    public string? ObjectKey { get; set; }
}
