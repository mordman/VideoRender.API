namespace VideoRender.Api.Contracts;

/// <summary>
/// Текущее состояние задачи: хранится в ConcurrentDictionary и раздаётся
/// эндпоинтом GET /api/render/status/{jobId}.
/// </summary>
public class RenderJobState
{
    public string JobId { get; init; } = string.Empty;

    public RenderStage Stage { get; set; } = RenderStage.Queued;

    /// <summary>Человекочитаемое имя этапа (совпадает с RenderStageExtensions.ToStageString).</summary>
    public string StageName => Stage.ToStageString();

    /// <summary>Прогресс 0–100.</summary>
    public int ProgressPercent { get; set; }

    public string? VideoUrl { get; set; }

    /// <summary>HTML страницы для page-задач (POST /api/render/page/async); null для видео-задач.</summary>
    public string? PageHtml { get; set; }

    public long? FileSizeBytes { get; set; }

    public long? RenderTimeMs { get; set; }

    public string? ObjectKey { get; set; }

    public string? Error { get; set; }

    /// <summary>Момент постановки в очередь (UTC, ISO 8601).</summary>
    public DateTime QueuedAtUtc { get; init; } = DateTime.UtcNow;

    /// <summary>Момент завершения (UTC, ISO 8601).</summary>
    public DateTime? FinishedAtUtc { get; set; }

    public bool IsTerminal => Stage is RenderStage.Completed or RenderStage.Failed;

    /// <summary>Вызывается воркером на каждом изменении прогресса.</summary>
    public event Func<RenderJobState, Task>? Updated;

    /// <summary>Потокобезопасное обновление состояния с уведомлением наблюдателей.</summary>
    public async Task UpdateAsync(RenderStage stage, int progressPercent, string? error = null)
    {
        Stage = stage;
        ProgressPercent = progressPercent;
        if (error is not null) Error = error;
        if (IsTerminal) FinishedAtUtc = DateTime.UtcNow;

        var handlers = Updated;
        if (handlers is not null)
        {
            foreach (Func<RenderJobState, Task> handler in handlers.GetInvocationList().Cast<Func<RenderJobState, Task>>())
            {
                await handler(this);
            }
        }
    }
}
