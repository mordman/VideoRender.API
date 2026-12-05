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

    /// <summary>JSON-данные, которые будут переданы в window.initTemplate(data) шаблона.</summary>
    [JsonPropertyName("data")]
    public JsonElement? Data { get; set; }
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
