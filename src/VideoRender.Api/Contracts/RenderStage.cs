namespace VideoRender.Api.Contracts;

/// <summary>
/// Этапы жизненного цикла задачи рендеринга.
/// Значения сериализуются как есть и используются в SignalR-событиях,
/// в ответе GET /api/render/status/{jobId} и в Webhook-пейлоаде.
/// </summary>
public enum RenderStage
{
    /// <summary>Задача принята и находится в очереди.</summary>
    Queued = 0,

    /// <summary>Playwright рендерит HTML-шаблон (запись .webm).</summary>
    RenderingHtml = 1,

    /// <summary>FFmpeg кодирует видео в H.264 и накладывает аудиодорожку (AAC).</summary>
    EncodingAudio = 2,

    /// <summary>Готовый .mp4 загружается в MinIO (S3).</summary>
    UploadingS3 = 3,

    /// <summary>Рендер успешно завершён.</summary>
    Completed = 4,

    /// <summary>Рендер завершился с ошибкой.</summary>
    Failed = 5
}

public static class RenderStageExtensions
{
    /// <summary>Строковое представление этапа, попадающее в API-контракты.</summary>
    public static string ToStageString(this RenderStage stage) => stage switch
    {
        RenderStage.Queued => "Queued",
        RenderStage.RenderingHtml => "RenderingHtml",
        RenderStage.EncodingAudio => "EncodingAudio",
        RenderStage.UploadingS3 => "UploadingS3",
        RenderStage.Completed => "Completed",
        RenderStage.Failed => "Failed",
        _ => stage.ToString()
    };
}
