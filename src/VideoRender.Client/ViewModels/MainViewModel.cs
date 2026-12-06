using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.AspNetCore.SignalR.Client;
using VideoRender.Client.Models;
using VideoRender.Client.Services;

namespace VideoRender.Client.ViewModels;

/// <summary>
/// Главный экран: подключение к API, выбор шаблона, редактирование JSON,
/// запуск синхронного/асинхронного рендера, приём прогресса по SignalR и плеер.
/// </summary>
public partial class MainViewModel : ObservableObject, IAsyncDisposable
{
    private readonly VideoRenderApiClient _api;
    private HubConnection? _hub;
    private CancellationTokenSource? _renderCts;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ConnectCommand))]
    [NotifyCanExecuteChangedFor(nameof(LoadTemplatesCommand))]
    private string _baseUrl = "http://localhost:5000";

    [ObservableProperty]
    private string _connectionStatus = "Disconnected";

    [ObservableProperty]
    private bool _isConnected;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RenderCommand))]
    [NotifyCanExecuteChangedFor(nameof(PreviewPageCommand))]
    private bool _isBusy;

    [ObservableProperty]
    private string _busyText = string.Empty;

    [ObservableProperty]
    private ObservableCollection<TemplateInfo> _templates = [];

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RenderCommand))]
    [NotifyCanExecuteChangedFor(nameof(PreviewPageCommand))]
    private TemplateInfo? _selectedTemplate;

    [ObservableProperty]
    private ObservableCollection<string> _audioTracks = [];

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RenderCommand))]
    private string? _selectedAudioTrack;

    [ObservableProperty]
    private string _dataJson = "{\n  \n}";

    [ObservableProperty]
    private int _durationSeconds = 10;

    [ObservableProperty]
    private double _durationValue = 10;

    [ObservableProperty]
    private string _durationLabel = "10 сек";

    /// <summary>Ширина видео (чётное, 16–4096); передаётся API и шаблону как __width.</summary>
    [ObservableProperty]
    private int _videoWidth = 1280;

    /// <summary>Высота видео (чётное, 16–4096); передаётся API и шаблону как __height.</summary>
    [ObservableProperty]
    private int _videoHeight = 720;

    [ObservableProperty]
    private ObservableCollection<string> _qualityOptions = ["— по умолчанию —", "low", "medium", "high"];

    [ObservableProperty]
    private string? _selectedQuality = "— по умолчанию —";

    [ObservableProperty]
    private bool _isAsyncMode = true;

    [ObservableProperty]
    private string _webhookUrl = "http://localhost:5000/api/webhook-receiver";

    [ObservableProperty]
    private string _webhookSecret = "test-webhook-secret";

    [ObservableProperty]
    private double _progressPercent;

    [ObservableProperty]
    private string _statusText = "Готов к работе";

    [ObservableProperty]
    private string _currentJobId = string.Empty;

    [ObservableProperty]
    private string? _resultVideoUrl;

    [ObservableProperty]
    private string _resultInfo = string.Empty;

    /// <summary>HTML страницы, на которой основан рендер (POST /api/render/page); null — предпросмотр скрыт.</summary>
    [ObservableProperty]
    private string? _pagePreviewHtml;

    public bool IsPagePreviewVisible => !string.IsNullOrEmpty(PagePreviewHtml);

    partial void OnPagePreviewHtmlChanged(string? value) => OnPropertyChanged(nameof(IsPagePreviewVisible));

    [ObservableProperty]
    private ObservableCollection<VideoLogEntry> _videoLog = [];

    [ObservableProperty]
    private VideoLogEntry? _selectedLogEntry;

    public MainViewModel()
    {
        _api = new VideoRenderApiClient();
    }

    // ---------- Подключение / SignalR ----------

    [RelayCommand(CanExecute = nameof(CanConnect))]
    private async Task ConnectAsync()
    {
        if (IsConnected)
        {
            await DisconnectAsync();
            return;
        }

        await EnsureConnectedAsync();

        // После успешного подключения сразу обновляем каталог шаблонов.
        if (IsConnected) await LoadTemplatesAsync();
    }

    /// <summary>
    /// Гарантирует активное SignalR-соединение. Предыдущее соединение всегда освобождается,
    /// чтобы не оставалось «зависших» сессий с фоновым автопереподключением.
    /// </summary>
    private async Task EnsureConnectedAsync()
    {
        if (_hub is { State: HubConnectionState.Connected }) return;

        try
        {
            IsBusy = true;
            BusyText = "Подключение к API…";
            _api.BaseUrl = BaseUrl;

            await DisposeHubAsync();

            string hubUrl = $"{BaseUrl.TrimEnd('/')}/hubs/render";
            HubConnection hub = new HubConnectionBuilder()
                .WithUrl(hubUrl)
                .WithAutomaticReconnect()
                .Build();
            _hub = hub;

            RegisterHubHandlers(hub);

            hub.Closed += async error =>
            {
                ConnectionStatus = "Disconnected";
                IsConnected = false;
                await MainThread.InvokeOnMainThreadAsync(() => StatusText = $"Соединение потеряно: {error?.Message ?? "нет данных"}");
            };
            hub.Reconnected += async id =>
            {
                ConnectionStatus = "Connected";
                IsConnected = true;
                await MainThread.InvokeOnMainThreadAsync(() => StatusText = "Соединение восстановлено");
            };

            await hub.StartAsync();
            ConnectionStatus = "Connected";
            IsConnected = true;
            StatusText = "Подключено к " + BaseUrl;
        }
        catch (Exception ex)
        {
            // Не оставляем полуоткрытое соединение, продолжающее переподключаться в фоне.
            await DisposeHubAsync();
            ConnectionStatus = "Disconnected";
            IsConnected = false;
            StatusText = "Ошибка подключения: " + ex.Message;
        }
        finally
        {
            IsBusy = false;
            LoadTemplatesCommand.NotifyCanExecuteChanged();
            RenderCommand.NotifyCanExecuteChanged();
        }
    }

    private async Task DisposeHubAsync()
    {
        HubConnection? hub = Interlocked.Exchange(ref _hub, null);
        if (hub is not null)
        {
            try { await hub.DisposeAsync(); } catch { /* соединение уже закрыто */ }
        }
    }

    private bool CanConnect() => !string.IsNullOrWhiteSpace(BaseUrl) && !IsBusy;

    private void RegisterHubHandlers(HubConnection hub)
    {
        hub.On<string, string, int>("RenderProgressUpdated", (jobId, stage, percent) =>
            MainThread.InvokeOnMainThreadAsync(() =>
            {
                if (jobId != CurrentJobId) return;
                ProgressPercent = percent;
                StatusText = $"{RenderStages.ToRussian(stage)} — {percent}%";
            }));

        hub.On<string, string?, long, long>("RenderCompleted", (jobId, videoUrl, renderTimeMs, fileSizeBytes) =>
            MainThread.InvokeOnMainThreadAsync(() =>
            {
                if (jobId != CurrentJobId) return;
                ProgressPercent = 100;
                StatusText = "Готово!";
                ResultVideoUrl = videoUrl;
                ResultInfo = $"{fileSizeBytes / 1024.0 / 1024.0:F2} МБ · {renderTimeMs / 1000.0:F1} с";
                AddToLog(videoUrl, renderTimeMs, fileSizeBytes);
            }));

        hub.On<string, string>("RenderFailed", (jobId, error) =>
            MainThread.InvokeOnMainThreadAsync(() =>
            {
                if (jobId != CurrentJobId) return;
                ProgressPercent = 0;
                StatusText = "Ошибка: " + error;
            }));

        hub.On<object>("WebhookReceived", payload =>
            MainThread.InvokeOnMainThreadAsync(() =>
            {
                StatusText += " | Вебхук получен";
            }));
    }

    private async Task DisconnectAsync()
    {
        // Отменяем активный рендер/поллинг, чтобы после отключения не осталось фоновых запросов.
        _renderCts?.Cancel();
        await DisposeHubAsync();
        ConnectionStatus = "Disconnected";
        IsConnected = false;
        StatusText = "Отключено";
    }

    // ---------- Шаблоны ----------

    [RelayCommand(CanExecute = nameof(CanLoadTemplates))]
    private async Task LoadTemplatesAsync()
    {
        try
        {
            IsBusy = true;
            BusyText = "Загрузка шаблонов…";
            _api.BaseUrl = BaseUrl;

            List<TemplateInfo> templates = await _api.GetTemplatesAsync();
            Templates = new ObservableCollection<TemplateInfo>(templates);
            AudioTracks = templates.Count > 0
                ? new ObservableCollection<string>(templates[0].AudioTracks.Prepend("— без звука —"))
                : [];
            SelectedAudioTrack = AudioTracks.FirstOrDefault();
            StatusText = $"Загружено шаблонов: {templates.Count}";
        }
        catch (Exception ex)
        {
            StatusText = "Не удалось загрузить шаблоны: " + ex.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    private bool CanLoadTemplates() => !IsBusy;

    partial void OnSelectedTemplateChanged(TemplateInfo? value)
    {
        if (value is null) return;

        // Автоподстановка JSON-примера, длительности и списка аудио.
        DataJson = System.Text.Json.JsonSerializer.Serialize(value.SampleData, new System.Text.Json.JsonSerializerOptions
        {
            WriteIndented = true,
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        });
        DurationValue = value.DefaultDurationSeconds;
        DurationSeconds = value.DefaultDurationSeconds;
        DurationLabel = $"{value.DefaultDurationSeconds} сек";
        AudioTracks = new ObservableCollection<string>(value.AudioTracks.Prepend("— без звука —"));
        SelectedAudioTrack = AudioTracks.FirstOrDefault();
        RenderCommand.NotifyCanExecuteChanged();
    }

    partial void OnDurationValueChanged(double value)
    {
        DurationSeconds = (int)value;
        DurationLabel = $"{(int)value} сек";
    }

    // ---------- Рендер ----------

    private bool CanRender() => SelectedTemplate is not null && !IsBusy;

    /// <summary>Размеры видео: чётные, 16–4096 (требование yuv420p, как на сервере).</summary>
    private bool ValidateVideoSize()
    {
        if (VideoWidth < 16 || VideoWidth > 4096 || VideoWidth % 2 != 0
            || VideoHeight < 16 || VideoHeight > 4096 || VideoHeight % 2 != 0)
        {
            StatusText = "Размеры видео: чётные числа от 16 до 4096 (ширина и высота).";
            return false;
        }
        return true;
    }

    private string? QualityOrNull => SelectedQuality is null || SelectedQuality.StartsWith("—") ? null : SelectedQuality;

    // ---------- Предпросмотр страницы (без рендеринга видео) ----------

    /// <summary>
    /// Запрашивает у API HTML-страницу, на которой основан рендер (шаблон + данные),
    /// и показывает её в WebView. Видео не генерируется.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanRender))]
    private async Task PreviewPageAsync()
    {
        if (SelectedTemplate is null) return;
        if (!ValidateVideoSize()) return;

        try
        {
            IsBusy = true;
            BusyText = "Формирование страницы…";
            StatusText = "Запрос страницы предпросмотра…";
            _api.BaseUrl = BaseUrl;

            var request = new RenderRequest
            {
                TemplateName = SelectedTemplate.Name,
                DurationSeconds = DurationSeconds,
                AudioFileName = SelectedAudioTrack is null || SelectedAudioTrack.StartsWith("—") ? null : SelectedAudioTrack,
                Width = VideoWidth,
                Height = VideoHeight,
                Quality = QualityOrNull,
                DataJson = DataJson
            };
            PagePreviewHtml = await _api.GetRenderPageAsync(request);
            StatusText = $"Страница «{SelectedTemplate.Title}» готова (видео не генерировалось)";
        }
        catch (Exception ex)
        {
            StatusText = "Ошибка предпросмотра: " + ex.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private void ClosePagePreview() => PagePreviewHtml = null;

    /// <summary>Скачивание ролика из журнала: кнопка ⬇ в строке списка.</summary>
    [RelayCommand]
    private async Task DownloadVideoAsync(VideoLogEntry? entry)
    {
        if (entry is null || string.IsNullOrWhiteSpace(entry.VideoUrl)) return;

        try
        {
            IsBusy = true;
            BusyText = "Скачивание видео…";
            StatusText = "Скачивание ролика…";

            using Stream content = await _api.DownloadVideoAsync(entry.VideoUrl);
            string fileName = BuildVideoFileName(entry);
            VideoSaveResult result = await VideoFileSaver.SaveAsync(fileName, content);
            StatusText = result.Message ?? (result.Saved ? "Видео сохранено" : "Сохранение отменено");
        }
        catch (Exception ex)
        {
            StatusText = "Ошибка скачивания: " + ex.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    private static string BuildVideoFileName(VideoLogEntry entry)
    {
        string title = string.Join('_', entry.TemplateTitle.Split(
            Path.GetInvalidFileNameChars(), StringSplitOptions.RemoveEmptyEntries));
        if (string.IsNullOrWhiteSpace(title)) title = "video";
        string shortId = entry.JobId.Length >= 8 ? entry.JobId[..8] : entry.JobId;
        return $"{title}_{shortId}.mp4";
    }

    [RelayCommand(CanExecute = nameof(CanRender))]
    private async Task RenderAsync()
    {
        if (SelectedTemplate is null) return;
        if (!ValidateVideoSize()) return;

        _renderCts?.Cancel();
        _renderCts?.Dispose();
        _renderCts = new CancellationTokenSource();
        CancellationToken ct = _renderCts.Token;

        var request = new RenderRequest
        {
            TemplateName = SelectedTemplate.Name,
            DurationSeconds = DurationSeconds,
            AudioFileName = SelectedAudioTrack is null || SelectedAudioTrack.StartsWith("—") ? null : SelectedAudioTrack,
            Width = VideoWidth,
            Height = VideoHeight,
            Quality = QualityOrNull,
            DataJson = DataJson,
            WebhookUrl = string.IsNullOrWhiteSpace(WebhookUrl) ? null : WebhookUrl,
            WebhookSecret = string.IsNullOrWhiteSpace(WebhookSecret) ? null : WebhookSecret
        };

        try
        {
            IsBusy = true;
            ProgressPercent = 0;
            ResultVideoUrl = null;
            ResultInfo = string.Empty;
            _api.BaseUrl = BaseUrl;

            if (IsAsyncMode)
            {
                await RenderViaQueueAsync(request, ct);
            }
            else
            {
                await RenderSynchronouslyAsync(request, ct);
            }
        }
        catch (OperationCanceledException)
        {
            StatusText = "Рендер отменён";
        }
        catch (Exception ex)
        {
            StatusText = "Ошибка: " + ex.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>Синхронный режим: ждём ответа POST /api/render/sync.</summary>
    private async Task RenderSynchronouslyAsync(RenderRequest request, CancellationToken ct)
    {
        StatusText = "Синхронный рендер… (запрос выполняется до готовности видео)";
        CurrentJobId = "…";
        RenderResultResponse result = await _api.RenderSyncAsync(request, ct);
        CurrentJobId = result.JobId;
        ProgressPercent = 100;
        StatusText = "Готово!";
        ResultVideoUrl = result.VideoUrl;
        ResultInfo = $"{(result.FileSizeBytes ?? 0) / 1024.0 / 1024.0:F2} МБ · {(result.RenderTimeMs ?? 0) / 1000.0:F1} с";
        AddToLog(result.VideoUrl, result.RenderTimeMs, result.FileSizeBytes);
    }

    /// <summary>Асинхронный режим: 202 + jobId, подписка через SignalR, прогресс без поллинга.</summary>
    private async Task RenderViaQueueAsync(RenderRequest request, CancellationToken ct)
    {
        // Убеждаемся, что SignalR-соединение активно (нужно для прогресса в реальном времени).
        if (_hub is null || _hub.State != HubConnectionState.Connected)
        {
            await EnsureConnectedAsync();
        }
        if (_hub is null || _hub.State != HubConnectionState.Connected)
        {
            throw new InvalidOperationException("SignalR не подключён — недоступен режим реального времени. Проверьте Base URL.");
        }

        StatusText = "Постановка задачи в очередь…";
        RenderAsyncAcceptedResponse accepted = await _api.RenderAsyncAsync(request, ct);
        CurrentJobId = accepted.JobId;
        StatusText = $"Задача {accepted.JobId[..8]}… в очереди";

        // Подписываемся на группу job-{jobId} и ждём финального события.
        var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var registration = ct.Register(() => completion.TrySetCanceled(ct));

        void OnCompleted(string jobId, string? videoUrl, long ms, long bytes)
        {
            if (jobId != accepted.JobId) return;
            MainThread.BeginInvokeOnMainThread(() =>
            {
                ResultVideoUrl = videoUrl;
                ResultInfo = $"{bytes / 1024.0 / 1024.0:F2} МБ · {ms / 1000.0:F1} с";
                AddToLog(videoUrl, ms, bytes);
            });
            completion.TrySetResult(true);
        }

        void OnFailed(string jobId, string error)
        {
            if (jobId != accepted.JobId) return;
            completion.TrySetException(new InvalidOperationException(error));
        }

        IDisposable completedSubscription = _hub.On<string, string?, long, long>("RenderCompleted", OnCompleted);
        IDisposable failedSubscription = _hub.On<string, string>("RenderFailed", OnFailed);

        try
        {
            await _hub.InvokeAsync("SubscribeToJob", accepted.JobId, ct);

            // Без SignalR-события (например, клиент переподключился) — fallback на поллинг статуса.
            using var pollingCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            Task signalrTask = completion.Task;
            Task pollingTask = PollStatusFallbackAsync(accepted.JobId, completion, pollingCts.Token);
            await Task.WhenAny(signalrTask, pollingTask);

            // Останавливаем поллинг сразу после финального события и наблюдаем его исключение.
            pollingCts.Cancel();
            try { await pollingTask; } catch (OperationCanceledException) { }

            if (signalrTask.IsFaulted) throw signalrTask.Exception!.GetBaseException();
            ProgressPercent = 100;
            StatusText = "Готово!";
        }
        finally
        {
            completedSubscription.Dispose();
            failedSubscription.Dispose();
            try { await _hub.InvokeAsync("UnsubscribeFromJob", accepted.JobId, CancellationToken.None); }
            catch { /* хаб уже недоступен — не критично */ }
        }
    }

    /// <summary>Fallback: раз в 2 секунды опрашиваем статус, если SignalR-события не приходят.</summary>
    private async Task PollStatusFallbackAsync(string jobId, TaskCompletionSource<bool> completion, CancellationToken ct)
    {
        while (!completion.Task.IsCompleted && !ct.IsCancellationRequested)
        {
            await Task.Delay(2000, ct);
            if (completion.Task.IsCompleted) return;

            try
            {
                RenderResultResponse? status = await _api.GetStatusAsync(jobId, ct);
                if (status is null) continue;

                await MainThread.InvokeOnMainThreadAsync(() =>
                {
                    ProgressPercent = status.ProgressPercent;
                    StatusText = $"{RenderStages.ToRussian(status.Stage)} — {status.ProgressPercent}%";
                });

                if (status.Status == "Completed")
                {
                    await MainThread.InvokeOnMainThreadAsync(() =>
                    {
                        ResultVideoUrl = status.VideoUrl;
                        ResultInfo = $"{(status.FileSizeBytes ?? 0) / 1024.0 / 1024.0:F2} МБ · {(status.RenderTimeMs ?? 0) / 1000.0:F1} с";
                        if (status.VideoUrl is not null) AddToLog(status.VideoUrl, status.RenderTimeMs, status.FileSizeBytes);
                    });
                    completion.TrySetResult(true);
                }
                else if (status.Status == "Failed")
                {
                    completion.TrySetException(new InvalidOperationException(status.Error ?? "Рендер не удался"));
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch
            {
                // Сетевая ошибка поллинга — попробуем в следующий раз.
            }
        }
    }

    private void AddToLog(string? videoUrl, long? renderTimeMs, long? fileSizeBytes)
    {
        if (string.IsNullOrEmpty(videoUrl)) return;
        VideoLog.Insert(0, new VideoLogEntry
        {
            JobId = CurrentJobId,
            TemplateTitle = SelectedTemplate?.Title ?? SelectedTemplate?.Name ?? "Видео",
            VideoUrl = videoUrl,
            RenderTimeMs = renderTimeMs,
            FileSizeBytes = fileSizeBytes
        });
        if (VideoLog.Count > 30) VideoLog.RemoveAt(VideoLog.Count - 1);
    }

    partial void OnSelectedLogEntryChanged(VideoLogEntry? value)
    {
        if (value is null) return;
        ResultVideoUrl = value.VideoUrl;
    }

    // ---------- Действия с результатом ----------

    [RelayCommand]
    private async Task OpenInBrowserAsync()
    {
        if (string.IsNullOrEmpty(ResultVideoUrl)) return;
        try
        {
            await Browser.OpenAsync(ResultVideoUrl, BrowserLaunchMode.External);
        }
        catch (Exception ex)
        {
            StatusText = "Не удалось открыть браузер: " + ex.Message;
        }
    }

    [RelayCommand]
    private async Task CopyUrlAsync()
    {
        if (string.IsNullOrEmpty(ResultVideoUrl)) return;
        try
        {
            await Clipboard.SetTextAsync(ResultVideoUrl);
            StatusText = "Ссылка скопирована в буфер обмена";
        }
        catch (Exception ex)
        {
            StatusText = "Копирование не удалось: " + ex.Message;
        }
    }

    public async ValueTask DisposeAsync()
    {
        _renderCts?.Cancel();
        _renderCts?.Dispose();
        await DisposeHubAsync();
        _api.Dispose();
        GC.SuppressFinalize(this);
    }
}
