namespace VideoRender.Api.Contracts;

/// <summary>
/// Внутренняя модель задачи рендеринга (ставится в Channel&lt;RenderJob&gt;).
/// </summary>
public class RenderJob
{
    /// <summary>Уникальный идентификатор задачи (GUID).</summary>
    public string JobId { get; init; } = Guid.NewGuid().ToString("N");

    /// <summary>Имя шаблона (файл wwwroot/templates/{name}.html).</summary>
    public string TemplateName { get; init; } = string.Empty;

    /// <summary>Длительность видео в секундах.</summary>
    public int DurationSeconds { get; init; }

    /// <summary>Имя аудиофайла (wwwroot/audio/{name}) или null.</summary>
    public string? AudioFileName { get; init; }

    /// <summary>JSON-данные шаблона (передаются в window.initTemplate(data)).</summary>
    public string DataJson { get; init; } = "{}";

    /// <summary>URL вебхука (опционально).</summary>
    public string? WebhookUrl { get; init; }

    /// <summary>Секрет вебхука для HMAC-SHA256 (опционально).</summary>
    public string? WebhookSecret { get; init; }

    /// <summary>true — задачу выполняет синхронный эндпоинт и ждёт TaskCompletionSource.</summary>
    public bool IsSynchronous { get; init; }
}

/// <summary>
/// Результат выполнения задачи рендеринга.
/// </summary>
public class RenderJobResult
{
    public string JobId { get; init; } = string.Empty;
    public bool Succeeded { get; init; }
    public string? VideoUrl { get; init; }
    public long FileSizeBytes { get; init; }
    public long RenderTimeMs { get; init; }
    public string? ObjectKey { get; init; }
    public string? ErrorMessage { get; init; }
}
