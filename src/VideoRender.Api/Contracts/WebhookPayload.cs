namespace VideoRender.Api.Contracts;

/// <summary>
/// Пейлоад исходящего вебхука (POST на webhookUrl из запроса /api/render/async).
/// </summary>
public class WebhookPayload
{
    /// <summary>"render.completed" или "render.failed".</summary>
    public string Event { get; set; } = string.Empty;

    public string JobId { get; set; } = string.Empty;

    /// <summary>Финальный статус: Completed / Failed.</summary>
    public string Status { get; set; } = string.Empty;

    /// <summary>Публичная ссылка на .mp4 в MinIO (null при ошибке).</summary>
    public string? VideoUrl { get; set; }

    /// <summary>Текст ошибки (null при успехе).</summary>
    public string? Error { get; set; }

    /// <summary>Момент отправки вебхука (UTC, ISO 8601).</summary>
    public DateTime TimestampUtc { get; set; } = DateTime.UtcNow;

    public static WebhookPayload Completed(RenderJobResult result) => new()
    {
        Event = "render.completed",
        JobId = result.JobId,
        Status = RenderStage.Completed.ToStageString(),
        VideoUrl = result.VideoUrl,
        Error = null,
        TimestampUtc = DateTime.UtcNow
    };

    public static WebhookPayload Failed(string jobId, string errorMessage) => new()
    {
        Event = "render.failed",
        JobId = jobId,
        Status = RenderStage.Failed.ToStageString(),
        VideoUrl = null,
        Error = errorMessage,
        TimestampUtc = DateTime.UtcNow
    };
}

/// <summary>
/// Событие, логируемое тестовым эндпоинтом POST /api/webhook-receiver.
/// </summary>
public class WebhookReceivedEvent
{
    public DateTime ReceivedAtUtc { get; set; } = DateTime.UtcNow;
    public string Signature { get; set; } = string.Empty;
    public bool SignatureValid { get; set; }
    public WebhookPayload? Payload { get; set; }
}
