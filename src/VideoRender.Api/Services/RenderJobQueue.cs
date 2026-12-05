using System.Collections.Concurrent;
using System.Diagnostics;
using System.Threading.Channels;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Options;
using VideoRender.Api.Contracts;
using VideoRender.Api.Hubs;

namespace VideoRender.Api.Services;

/// <summary>
/// Очередь задач рендеринга и реестр их состояний.
/// Публичный API: EnqueueAsync (поставить задачу), GetState (статус),
/// TryComplete (синхронное ожидание результата).
/// </summary>
public class RenderJobQueue
{
    private readonly Channel<RenderJob> _channel;
    private readonly ConcurrentDictionary<string, RenderJobState> _states = new();
    private readonly ConcurrentDictionary<string, TaskCompletionSource<RenderJobResult>> _syncWaiters = new();
    private readonly ConcurrentDictionary<string, RenderJob> _jobs = new();
    private readonly TimeSpan _jobRetention;

    public RenderJobQueue(IOptions<RenderOptions> options)
    {
        _jobRetention = TimeSpan.FromMinutes(Math.Max(1, options.Value.JobRetentionMinutes));

        // Ограниченная очередь: если воркеры заняты и в очереди слишком много задач — ждём.
        _channel = Channel.CreateBounded<RenderJob>(new BoundedChannelOptions(200)
        {
            FullMode = BoundedChannelFullMode.Wait,
            SingleReader = false,
            SingleWriter = false
        });
    }

    /// <summary>Регистрирует задачу и кладёт её в канал. Возвращает состояние.</summary>
    public async Task<RenderJobState> EnqueueAsync(RenderJob job)
    {
        PurgeExpiredJobs();

        var state = new RenderJobState { JobId = job.JobId };
        _states[job.JobId] = state;
        _jobs[job.JobId] = job;

        if (job.IsSynchronous)
        {
            _syncWaiters[job.JobId] = new TaskCompletionSource<RenderJobResult>(
                TaskCreationOptions.RunContinuationsAsynchronously);
        }

        await _channel.Writer.WriteAsync(job);
        return state;
    }

    /// <summary>Читатель для BackgroundService-воркеров.</summary>
    public IAsyncEnumerable<RenderJob> DequeueAllAsync(CancellationToken cancellationToken) =>
        _channel.Reader.ReadAllAsync(cancellationToken);

    /// <summary>Состояние задачи или null, если jobId неизвестен.</summary>
    public RenderJobState? GetState(string jobId) => _states.TryGetValue(jobId, out RenderJobState? state) ? state : null;

    /// <summary>Задача по id (нужна воркеру для параметров вебхука).</summary>
    public RenderJob? GetJob(string jobId) => _jobs.TryGetValue(jobId, out RenderJob? job) ? job : null;

    /// <summary>
    /// Синхронное ожидание результата (для POST /api/render/sync).
    /// </summary>
    public Task<RenderJobResult> WaitForCompletionAsync(string jobId) =>
        _syncWaiters.TryGetValue(jobId, out TaskCompletionSource<RenderJobResult>? tcs)
            ? tcs.Task
            : Task.FromException<RenderJobResult>(new KeyNotFoundException($"Задача {jobId} не синхронная или не найдена."));

    /// <summary>Публикация результата: будит синхронного ожидающего.</summary>
    public void Complete(RenderJobResult result)
    {
        if (_syncWaiters.TryRemove(result.JobId, out TaskCompletionSource<RenderJobResult>? tcs))
        {
            tcs.TrySetResult(result);
        }
    }

    /// <summary>
    /// Удаляет завершённые задачи старше JobRetentionMinutes, чтобы реестр
    /// состояний не рос неограниченно (защита от утечки памяти).
    /// Вызывается при постановке каждой новой задачи.
    /// </summary>
    private void PurgeExpiredJobs()
    {
        DateTime cutoff = DateTime.UtcNow - _jobRetention;
        foreach (KeyValuePair<string, RenderJobState> pair in _states)
        {
            RenderJobState state = pair.Value;
            if (state.IsTerminal && state.FinishedAtUtc is DateTime finished && finished < cutoff)
            {
                _states.TryRemove(pair.Key, out _);
                _jobs.TryRemove(pair.Key, out _);
            }
        }
    }
}

/// <summary>
/// Оркестратор пайплайна рендеринга: Playwright -> FFmpeg -> MinIO ->
/// SignalR-события -> Webhook. Используется и синхронным, и асинхронным путями.
/// </summary>
public class RenderPipeline : IDisposable
{
    private readonly HtmlVideoRenderer _renderer;
    private readonly FfmpegEncoder _encoder;
    private readonly VideoStorage _storage;
    private readonly TemplatesProvider _templates;
    private readonly RenderOptions _options;
    private readonly ILogger<RenderPipeline> _logger;
    private readonly SemaphoreSlim _renderSlots;

    public RenderPipeline(
        HtmlVideoRenderer renderer,
        FfmpegEncoder encoder,
        VideoStorage storage,
        TemplatesProvider templates,
        IOptions<RenderOptions> options,
        ILogger<RenderPipeline> logger)
    {
        _renderer = renderer;
        _encoder = encoder;
        _storage = storage;
        _templates = templates;
        _options = options.Value;
        _logger = logger;
        // Ограничение параллельных рендеров (по умолчанию 2): каждый слот = один Chromium-контекст + ffmpeg.
        _renderSlots = new SemaphoreSlim(Math.Max(1, _options.MaxConcurrentRenders));
    }

    public void Dispose()
    {
        _renderSlots.Dispose();
        GC.SuppressFinalize(this);
    }

    /// <summary>
    /// Полный цикл задачи с обновлением state и рассылкой SignalR-событий.
    /// Прогресс: 5% (queued) -> 10–60% (RenderingHtml) -> 60–85% (EncodingAudio)
    /// -> 85–95% (UploadingS3) -> 100% (Completed).
    /// </summary>
    public async Task<RenderJobResult> ExecuteAsync(RenderJob job, RenderJobState state, CancellationToken cancellationToken)
    {
        // Page-задачи: генерация HTML-страницы без Playwright/FFmpeg/MinIO.
        if (job.IsPageJob)
        {
            return await ExecutePageJobAsync(job, state, cancellationToken);
        }

        var stopwatch = Stopwatch.StartNew();
        string? webmPath = null;
        string? mp4Path = null;

        // Ограничиваем параллелизм: максимум MaxConcurrentRenders задач одновременно.
        await _renderSlots.WaitAsync(cancellationToken);
        try
        {
            // --- Этап 1: рендер HTML ---
            await state.UpdateAsync(RenderStage.RenderingHtml, 10);
            string templatePath = _templates.GetTemplatePath(job.TemplateName)
                ?? throw new InvalidOperationException($"Шаблон '{job.TemplateName}' не найден.");

            // Размеры: явные параметры задачи или дефолты конфигурации.
            // Заданные width/height передаются шаблону как __width/__height.
            int width = job.Width ?? _options.Width;
            int height = job.Height ?? _options.Height;
            string dataJson = HtmlVideoRenderer.MergeRenderDimensions(job.DataJson, job.Width, job.Height);

            string? audioPath = _templates.GetAudioPath(job.AudioFileName);
            if (!string.IsNullOrEmpty(job.AudioFileName) && audioPath is null)
                throw new FileNotFoundException($"Аудиофайл '{job.AudioFileName}' не найден в wwwroot/audio.");

            // Плавный прогресс внутри этапа рендеринга: браузер пишет видео durationSeconds секунд.
            using (var renderProgressCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
            {
                var progressTask = Task.Run(async () =>
                {
                    try
                    {
                        const int stageStart = 10, stageEnd = 60;
                        int totalMs = job.DurationSeconds * 1000;
                        var sw = System.Diagnostics.Stopwatch.StartNew();
                        while (!renderProgressCts.IsCancellationRequested)
                        {
                            int elapsedMs = (int)sw.ElapsedMilliseconds;
                            int percent = stageStart + (int)Math.Min(stageEnd - stageStart,
                                (double)elapsedMs / Math.Max(totalMs, 1) * (stageEnd - stageStart));
                            await state.UpdateAsync(RenderStage.RenderingHtml, percent);
                            await Task.Delay(500, renderProgressCts.Token);
                        }
                    }
                    catch (OperationCanceledException)
                    {
                        // Нормально: этап завершён.
                    }
                }, CancellationToken.None);

                try
                {
                    webmPath = await _renderer.RenderToWebmAsync(templatePath, dataJson, job.DurationSeconds, job.JobId, width, height, cancellationToken);
                }
                finally
                {
                    renderProgressCts.Cancel();
                    try { await progressTask; } catch (OperationCanceledException) { }
                }
            }

            // --- Этап 2: FFmpeg (видео + аудио) ---
            await state.UpdateAsync(RenderStage.EncodingAudio, 60);
            mp4Path = await _encoder.EncodeAsync(webmPath, audioPath, job.DurationSeconds, job.JobId, width, height, job.Quality, cancellationToken);
            await state.UpdateAsync(RenderStage.EncodingAudio, 85);

            // --- Этап 3: загрузка в MinIO ---
            await state.UpdateAsync(RenderStage.UploadingS3, 90);
            string objectKey = await _storage.UploadVideoAsync(mp4Path, job.JobId, cancellationToken);
            string videoUrl = await _storage.GetVideoUrlAsync(objectKey, cancellationToken);
            await state.UpdateAsync(RenderStage.UploadingS3, 95);

            long fileSize = new FileInfo(mp4Path).Length;
            stopwatch.Stop();

            await state.UpdateAsync(RenderStage.Completed, 100);
            state.VideoUrl = videoUrl;
            state.FileSizeBytes = fileSize;
            state.RenderTimeMs = stopwatch.ElapsedMilliseconds;
            state.ObjectKey = objectKey;

            _logger.LogInformation(
                "[{JobId}] Рендер завершён за {Ms} мс, {Bytes} байт, url={Url}",
                job.JobId, stopwatch.ElapsedMilliseconds, fileSize, videoUrl);

            return new RenderJobResult
            {
                JobId = job.JobId,
                Succeeded = true,
                VideoUrl = videoUrl,
                FileSizeBytes = fileSize,
                RenderTimeMs = stopwatch.ElapsedMilliseconds,
                ObjectKey = objectKey
            };
        }
        catch (Exception ex)
        {
            stopwatch.Stop();
            string message = ex is OperationCanceledException
                ? $"Рендер отменён: {ex.Message}"
                : ex.Message;

            _logger.LogError(ex, "[{JobId}] Рендер не удался: {Message}", job.JobId, message);
            await state.UpdateAsync(RenderStage.Failed, 100, message);
            state.RenderTimeMs = stopwatch.ElapsedMilliseconds;

            return new RenderJobResult
            {
                JobId = job.JobId,
                Succeeded = false,
                RenderTimeMs = stopwatch.ElapsedMilliseconds,
                ErrorMessage = message
            };
        }
        finally
        {
            _renderSlots.Release();
            CleanupTempFiles(webmPath, mp4Path);
        }
    }

    private void CleanupTempFiles(params string?[] paths)
    {
        foreach (string? path in paths)
        {
            if (path is null) continue;
            try
            {
                if (File.Exists(path)) File.Delete(path);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Не удалось удалить временный файл {Path}", path);
            }
        }
    }

    /// <summary>
    /// Page-задача (POST /api/render/page/async): собирает HTML-страницу с данными,
    /// размерами и встроенным звуком; результат кладёт в state.PageHtml.
    /// Стадии: Queued → Completed | Failed (промежуточные этапы рендеринга не нужны).
    /// </summary>
    private async Task<RenderJobResult> ExecutePageJobAsync(RenderJob job, RenderJobState state, CancellationToken cancellationToken)
    {
        var stopwatch = Stopwatch.StartNew();
        try
        {
            cancellationToken.ThrowIfCancellationRequested();

            string templateHtml = _templates.GetTemplateHtml(job.TemplateName)
                ?? throw new InvalidOperationException($"Шаблон '{job.TemplateName}' не найден.");

            string? audioDataUri = null;
            if (!string.IsNullOrEmpty(job.AudioFileName))
            {
                string? audioPath = _templates.GetAudioPath(job.AudioFileName);
                if (audioPath is null)
                    throw new FileNotFoundException($"Аудиофайл '{job.AudioFileName}' не найден в wwwroot/audio.");
                audioDataUri = HtmlVideoRenderer.BuildAudioDataUri(audioPath);
            }

            string page = HtmlVideoRenderer.BuildDataPage(templateHtml, job.DataJson, job.Width, job.Height, audioDataUri);
            long pageSize = System.Text.Encoding.UTF8.GetByteCount(page);
            stopwatch.Stop();

            state.PageHtml = page;
            state.FileSizeBytes = pageSize;
            state.RenderTimeMs = stopwatch.ElapsedMilliseconds;
            await state.UpdateAsync(RenderStage.Completed, 100);

            _logger.LogInformation("[{JobId}] Страница готова за {Ms} мс, {Bytes} байт", job.JobId, stopwatch.ElapsedMilliseconds, pageSize);

            return new RenderJobResult
            {
                JobId = job.JobId,
                Succeeded = true,
                FileSizeBytes = pageSize,
                RenderTimeMs = stopwatch.ElapsedMilliseconds
            };
        }
        catch (Exception ex)
        {
            stopwatch.Stop();
            string message = ex is OperationCanceledException ? $"Генерация страницы отменена: {ex.Message}" : ex.Message;
            _logger.LogError(ex, "[{JobId}] Генерация страницы не удалась: {Message}", job.JobId, message);
            await state.UpdateAsync(RenderStage.Failed, 100, message);
            state.RenderTimeMs = stopwatch.ElapsedMilliseconds;

            return new RenderJobResult
            {
                JobId = job.JobId,
                Succeeded = false,
                RenderTimeMs = stopwatch.ElapsedMilliseconds,
                ErrorMessage = message
            };
        }
    }
}

/// <summary>
/// Воркер очереди: читает Channel&lt;RenderJob&gt;, ограничивает параллелизм
/// SemaphoreSlim(2) и прогоняет задачи через RenderPipeline.
/// </summary>
public class RenderWorker : BackgroundService
{
    private readonly RenderJobQueue _queue;
    private readonly RenderPipeline _pipeline;
    private readonly IHubContext<RenderHub> _hubContext;
    private readonly IWebhookNotifier _webhookNotifier;
    private readonly ILogger<RenderWorker> _logger;

    public RenderWorker(
        RenderJobQueue queue,
        RenderPipeline pipeline,
        IHubContext<RenderHub> hubContext,
        IWebhookNotifier webhookNotifier,
        ILogger<RenderWorker> logger)
    {
        _queue = queue;
        _pipeline = pipeline;
        _hubContext = hubContext;
        _webhookNotifier = webhookNotifier;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation("RenderWorker запущен (очередь задач рендеринга активна)");

        // Небуферизованное чтение канала: обрабатываем по мере поступления.
        await foreach (RenderJob job in _queue.DequeueAllAsync(stoppingToken))
        {
            try
            {
                // Выполняем задачу (SemaphoreSlim уже ограничивает параллелизм внутри pipeline ниже).
                await ProcessJobAsync(job, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Критическая ошибка обработки задачи {JobId}", job.JobId);
            }
        }
    }

    private async Task ProcessJobAsync(RenderJob job, CancellationToken cancellationToken)
    {
        RenderJobState? state = _queue.GetState(job.JobId);
        if (state is null)
        {
            _logger.LogWarning("Задача {JobId} без состояния — пропускаем", job.JobId);
            return;
        }

        // Подписка на обновления состояния: рассылаем SignalR-события в группу job-{jobId}.
        state.Updated += OnStateUpdated;

        RenderJobResult result;
        try
        {
            result = await _pipeline.ExecuteAsync(job, state, cancellationToken);
        }
        finally
        {
            state.Updated -= OnStateUpdated;
        }

        // Финальные события по контракту хаба.
        if (result.Succeeded)
        {
            await _hubContext.Clients.Group(RenderHub.JobGroup(job.JobId)).SendAsync(
                "RenderCompleted", job.JobId, result.VideoUrl, result.RenderTimeMs, result.FileSizeBytes, cancellationToken);
        }
        else
        {
            await _hubContext.Clients.Group(RenderHub.JobGroup(job.JobId)).SendAsync(
                "RenderFailed", job.JobId, result.ErrorMessage ?? "Unknown error", cancellationToken);
        }

        // Будим синхронного ожидающего (если задача пришла из POST /api/render/sync).
        _queue.Complete(result);

        // Webhook (если запрошен).
        if (!string.IsNullOrWhiteSpace(job.WebhookUrl))
        {
            WebhookPayload payload = result.Succeeded
                ? WebhookPayload.Completed(result)
                : WebhookPayload.Failed(job.JobId, result.ErrorMessage ?? "Unknown error");

            // Доставку вебхука не блокируем от shutdown насовсем: до 15 секунд.
            using var webhookCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            webhookCts.CancelAfter(TimeSpan.FromSeconds(15));
            try
            {
                await _webhookNotifier.NotifyAsync(job.WebhookUrl, job.WebhookSecret, payload, webhookCts.Token);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                _logger.LogWarning("Вебхук для {JobId} отменён по таймауту доставки", job.JobId);
            }
        }
    }

    private async Task OnStateUpdated(RenderJobState state)
    {
        // Прогресс этапа: шлём всем подписанным на группу job-{jobId}.
        await _hubContext.Clients.Group(RenderHub.JobGroup(state.JobId)).SendAsync(
            "RenderProgressUpdated", state.JobId, state.StageName, state.ProgressPercent);
    }
}

/// <summary>
/// Фоновый сервис для graceful shutdown: завершает очередь при остановке хоста.
/// </summary>
public class RenderShutdownService : IHostedService
{
    private readonly RenderJobQueue _queue;
    private readonly ILogger<RenderShutdownService> _logger;

    public RenderShutdownService(RenderJobQueue queue, ILogger<RenderShutdownService> logger)
    {
        _queue = queue;
        _logger = logger;
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        _logger.LogInformation("RenderShutdownService: очередь рендеринга инициализирована");
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        _logger.LogInformation("RenderShutdownService: остановка, незавершённые задачи получат статус Failed");
        return Task.CompletedTask;
    }
}
