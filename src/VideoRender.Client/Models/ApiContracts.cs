namespace VideoRender.Client.Models;

/// <summary>Этапы рендеринга (зеркалирует бэкенд-контракт).</summary>
public static class RenderStages
{
    public const string Queued = "Queued";
    public const string RenderingHtml = "RenderingHtml";
    public const string EncodingAudio = "EncodingAudio";
    public const string UploadingS3 = "UploadingS3";
    public const string Completed = "Completed";
    public const string Failed = "Failed";

    public static string ToRussian(string? stage) => stage switch
    {
        Queued => "В очереди",
        RenderingHtml => "Рендеринг HTML",
        EncodingAudio => "Кодирование аудио/видео",
        UploadingS3 => "Загрузка в S3",
        Completed => "Завершено",
        Failed => "Ошибка",
        _ => stage ?? "—"
    };
}

/// <summary>Шаблон из GET /api/templates.</summary>
public class TemplateInfo
{
    public string Name { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string Complexity { get; set; } = string.Empty;
    public int DefaultDurationSeconds { get; set; }
    public int MinDurationSeconds { get; set; }
    public int MaxDurationSeconds { get; set; }
    public List<string> AudioTracks { get; set; } = [];
    public object? SampleData { get; set; }
}

public class TemplatesListResponse
{
    public int Count { get; set; }
    public List<TemplateInfo> Templates { get; set; } = [];
}

/// <summary>Ответ POST /api/render/sync.</summary>
public class RenderResultResponse
{
    public string JobId { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public string? Stage { get; set; }
    public int ProgressPercent { get; set; }
    public string? VideoUrl { get; set; }
    /// <summary>HTML страницы для page-задач (POST /api/render/page/async); null для видео.</summary>
    public string? PageHtml { get; set; }
    public long? FileSizeBytes { get; set; }
    public long? RenderTimeMs { get; set; }
    public string? Error { get; set; }
    public string? ObjectKey { get; set; }
}

/// <summary>Ответ POST /api/render/page (JSON-конверт с HTML-страницей вместо видео).</summary>
public class RenderPageResponse
{
    public string TemplateName { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public string? Stage { get; set; }
    public int ProgressPercent { get; set; }
    public string Html { get; set; } = string.Empty;
    public long PageSizeBytes { get; set; }
    public long? RenderTimeMs { get; set; }
}

/// <summary>Ответ 202 от POST /api/render/async.</summary>
public class RenderAsyncAcceptedResponse
{
    public string JobId { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public string SignalRHubUrl { get; set; } = string.Empty;
    public string StatusUrl { get; set; } = string.Empty;
}

/// <summary>Запрос на рендер (тело POST /api/render/sync, /api/render/async и /api/render/page).</summary>
public class RenderRequest
{
    public string TemplateName { get; set; } = string.Empty;
    public int DurationSeconds { get; set; }
    public string? AudioFileName { get; set; }
    /// <summary>Ширина видео (чётное, 16–4096); передаётся шаблону как __width.</summary>
    public int? Width { get; set; }
    /// <summary>Высота видео (чётное, 16–4096); передаётся шаблону как __height.</summary>
    public int? Height { get; set; }
    /// <summary>Качество видео: low / medium / high; null — настройка сервера.</summary>
    public string? Quality { get; set; }
    public string DataJson { get; set; } = "{}";
    public string? WebhookUrl { get; set; }
    public string? WebhookSecret { get; set; }
}

/// <summary>Запись в журнале сгенерированных видео.</summary>
public class VideoLogEntry
{
    public string JobId { get; set; } = string.Empty;
    public string TemplateTitle { get; set; } = string.Empty;
    public string VideoUrl { get; set; } = string.Empty;
    public long? FileSizeBytes { get; set; }
    public long? RenderTimeMs { get; set; }
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;

    public string Display => $"[{CreatedAtUtc:HH:mm:ss}] {TemplateTitle} — " +
                            (FileSizeBytes is > 0 ? $"{FileSizeBytes / 1024.0 / 1024.0:F1} МБ, " : "") +
                            (RenderTimeMs is > 0 ? $"{RenderTimeMs / 1000.0:F1} с" : "");
}
