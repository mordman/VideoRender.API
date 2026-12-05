using System.Diagnostics;
using Microsoft.Extensions.Options;
using Microsoft.Playwright;

namespace VideoRender.Api.Services;

/// <summary>
/// Настройки рендеринга (секция RenderOptions в appsettings.json).
/// </summary>
public class RenderOptions
{
    public const string SectionName = "Render";

    /// <summary>Папка для временных файлов (webm/mp4), по умолчанию %TEMP%/videorender.</summary>
    public string TempDirectory { get; set; } = Path.Combine(Path.GetTempPath(), "videorender");

    /// <summary>Ширина видео в пикселях.</summary>
    public int Width { get; set; } = 1280;

    /// <summary>Высота видео в пикселях.</summary>
    public int Height { get; set; } = 720;

    /// <summary>Количество кадров в секунду записи Playwright.</summary>
    public int FramesPerSecond { get; set; } = 30;

    /// <summary>Путь к бинарнику ffmpeg (в Docker — /usr/bin/ffmpeg).</summary>
    public string FfmpegPath { get; set; } = "ffmpeg";

    /// <summary>Таймаут рендеринга одной задачи (секунды).</summary>
    public int RenderTimeoutSeconds { get; set; } = 180;

    /// <summary>Максимальное число параллельных рендеров (размер SemaphoreSlim).</summary>
    public int MaxConcurrentRenders { get; set; } = 2;

    /// <summary>Служебное имя файла для захвата аудио из браузера (не используется, звук идёт через ffmpeg).</summary>
    public bool MuteBrowserAudio { get; set; } = true;
}

/// <summary>
/// Рендерит HTML-шаблон в .webm через Playwright (singleton IBrowser,
/// изолированный IBrowserContext на каждый рендер).
/// </summary>
public class HtmlVideoRenderer : IAsyncDisposable
{
    private readonly RenderOptions _options;
    private readonly ILogger<HtmlVideoRenderer> _logger;
    private readonly SemaphoreSlim _browserLock = new(1, 1);
    private IPlaywright? _playwright;
    private IBrowser? _browser;
    private volatile bool _browserClosed;

    public HtmlVideoRenderer(IOptions<RenderOptions> options, ILogger<HtmlVideoRenderer> logger)
    {
        _options = options.Value;
        _logger = logger;
    }

    /// <summary>
    /// Ленивая инициализация singleton-браузера Chromium (headless).
    /// </summary>
    private async Task<IBrowser> GetBrowserAsync(CancellationToken cancellationToken)
    {
        if (_browser is not null && !_browserClosed) return _browser;

        await _browserLock.WaitAsync(cancellationToken);
        try
        {
            if (_browser is not null && !_browserClosed) return _browser;

            _logger.LogInformation("Запуск Chromium (Playwright)…");
            _playwright ??= await Playwright.CreateAsync();
            _browser = await _playwright.Chromium.LaunchAsync(new BrowserTypeLaunchOptions
            {
                Headless = true,
                Args =
                [
                    "--no-sandbox",
                    "--disable-dev-shm-usage",
                    "--disable-gpu",
                    "--autoplay-policy=no-user-gesture-required",
                    "--force-color-profile=srgb"
                ]
            });
            _browserClosed = false;
            _logger.LogInformation("Chromium запущен");
            return _browser;
        }
        finally
        {
            _browserLock.Release();
        }
    }

    /// <summary>
    /// Рендерит шаблон: открывает страницу, передаёт данные через window.__renderData
    /// (инжект до запуска скриптов страницы), вызывает window.initTemplate(data)
    /// и записывает durationSeconds секунд видео в .webm.
    /// Возвращает путь к .webm-файлу.
    /// </summary>
    public async Task<string> RenderToWebmAsync(
        string templateFilePath,
        string dataJson,
        int durationSeconds,
        string jobId,
        CancellationToken cancellationToken)
    {
        IBrowser browser = await GetBrowserAsync(cancellationToken);

        // Изолированная временная папка на задачу: параллельные рендеры не конфликтуют.
        string jobDir = Path.Combine(_options.TempDirectory, jobId);
        Directory.CreateDirectory(jobDir);
        string webmPath = Path.Combine(jobDir, $"{jobId}.webm");
        string templateUrl = new Uri(templateFilePath).AbsoluteUri;

        // Изолированный контекст на каждый рендер: свои cookies, viewport, права.
        await using IBrowserContext context = await browser.NewContextAsync(new BrowserNewContextOptions
        {
            ViewportSize = new ViewportSize { Width = _options.Width, Height = _options.Height },
            DeviceScaleFactor = 1,
            RecordVideoDir = jobDir,
            RecordVideoSize = new RecordVideoSize { Width = _options.Width, Height = _options.Height }
        });

        context.SetDefaultTimeout(30_000);

        // Данные шаблона: JSON превращаем в JS-строковый литерал и парсим в браузере,
        // чтобы исключить проблемы с U+2028/U+2029 и кавычками.
        string dataLiteral = System.Text.Json.JsonSerializer.Serialize(
            string.IsNullOrWhiteSpace(dataJson) ? "{}" : dataJson);
        await context.AddInitScriptAsync($"window.__renderData = JSON.parse({dataLiteral});");

        IPage page = await context.NewPageAsync();
        try
        {
            _logger.LogInformation("[{JobId}] Открытие шаблона {Url}", jobId, templateUrl);
            await page.GotoAsync(templateUrl, new PageGotoOptions { WaitUntil = WaitUntilState.Load });

            // Шаблон сам вызывает window.initTemplate(window.__renderData || {}) при загрузке;
            // гарантируем вызов контракта даже если шаблон его не сделал.
            await page.EvaluateAsync(
                "typeof window.initTemplate === 'function' && !window.__templateInitialized" +
                " ? (window.__templateInitialized = true, window.initTemplate(window.__renderData || {}))" +
                " : null");

            // Даём шрифтам и первому кадру время отрисоваться.
            await page.WaitForTimeoutAsync(400);

            // Записываем durationSeconds секунд анимации.
            _logger.LogInformation("[{JobId}] Запись {Duration}s видео…", jobId, durationSeconds);
            await page.WaitForTimeoutAsync(durationSeconds * 1000);
        }
        finally
        {
            // Закрытие контекста финализирует видеозапись: Playwright кладёт файл в jobDir.
            await context.CloseAsync();
        }

        // Playwright называет файл рандомно — находим .webm в папке задачи и переименовываем.
        string? recorded = Directory.EnumerateFiles(jobDir, "*.webm")
            .OrderByDescending(File.GetLastWriteTimeUtc)
            .FirstOrDefault();

        if (recorded is null)
            throw new InvalidOperationException($"[{jobId}] Playwright не создал .webm-файл после записи.");

        if (!string.Equals(recorded, webmPath, StringComparison.Ordinal))
        {
            File.Move(recorded, webmPath, overwrite: true);
        }

        _logger.LogInformation("[{JobId}] WebM готов: {Path} ({Size} байт)", jobId, webmPath, new FileInfo(webmPath).Length);
        return webmPath;
    }

    public async ValueTask DisposeAsync()
    {
        if (_browser is not null)
        {
            _browserClosed = true;
            await _browser.DisposeAsync();
        }
        _playwright?.Dispose();
        _browserLock.Dispose();
        GC.SuppressFinalize(this);
    }
}
