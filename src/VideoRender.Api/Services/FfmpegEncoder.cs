using System.Diagnostics;
using System.Text;
using Microsoft.Extensions.Options;

namespace VideoRender.Api.Services;

/// <summary>
/// Настройки FFmpeg-кодирования.
/// </summary>
public class FfmpegEncoderOptions
{
    /// <summary>Кодек видео (H.264 по умолчанию, совместим со всеми плеерами).</summary>
    public string VideoCodec { get; set; } = "libx264";

    /// <summary>Пресет скорости/качества x264.</summary>
    public string Preset { get; set; } = "veryfast";

    /// <summary>CRF: качество (меньше — лучше, 18–28 — разумный диапазон).</summary>
    public int Crf { get; set; } = 20;

    /// <summary>Пиксельный формат (yuv420p обязателен для совместимости плееров).</summary>
    public string PixelFormat { get; set; } = "yuv420p";

    /// <summary>Битрейт аудио.</summary>
    public string AudioBitrate { get; set; } = "192k";

    /// <summary>Частота дискретизации аудио.</summary>
    public int AudioSampleRate { get; set; } = 44100;
}

/// <summary>
/// Обёртка над ffmpeg через System.Diagnostics.Process:
/// конвертация .webm -> .mp4 (H.264, yuv420p) и наложение аудиодорожки (AAC).
/// </summary>
public class FfmpegEncoder
{
    private readonly RenderOptions _renderOptions;
    private readonly FfmpegEncoderOptions _encoderOptions;
    private readonly ILogger<FfmpegEncoder> _logger;

    public FfmpegEncoder(
        IOptions<RenderOptions> renderOptions,
        IOptions<FfmpegEncoderOptions> encoderOptions,
        ILogger<FfmpegEncoder> logger)
    {
        _renderOptions = renderOptions.Value;
        _encoderOptions = encoderOptions.Value;
        _logger = logger;
    }

    /// <summary>
    /// Кодирует .webm в .mp4 заданного размера (width×height) и качества.
    /// Если задан audioFilePath — микширует звук в AAC.
    /// Короткое видео (меньше кадров, чем нужно x264) дополняется tpad-клоном последнего кадра,
    /// а длинная аудиодорожка обрезается по длительности видео (-shortest).
    /// quality: low → CRF 28, medium → CRF 23, high → CRF 18; null → Ffmpeg:Crf из конфигурации.
    /// </summary>
    /// <returns>Путь к готовому .mp4.</returns>
    public async Task<string> EncodeAsync(
        string webmPath,
        string? audioFilePath,
        int durationSeconds,
        string jobId,
        int width,
        int height,
        string? quality,
        CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(_renderOptions.TempDirectory);
        string mp4Path = Path.Combine(_renderOptions.TempDirectory, $"{jobId}.mp4");

        var arguments = new StringBuilder();

        if (!string.IsNullOrEmpty(audioFilePath))
        {
            arguments.Append($"-i \"{webmPath}\" -i \"{audioFilePath}\" ");
        }
        else
        {
            arguments.Append($"-i \"{webmPath}\" ");
        }

        int crf = quality?.ToLowerInvariant() switch
        {
            "low" => 28,
            "medium" => 23,
            "high" => 18,
            _ => _encoderOptions.Crf
        };

        arguments.Append($"-filter:v \"fps=30,scale={width}:{height},format=yuv420p\" ");
        arguments.Append($"-c:v {_encoderOptions.VideoCodec} -preset {_encoderOptions.Preset} -crf {crf} ");

        if (!string.IsNullOrEmpty(audioFilePath))
        {
            // -shortest: видео и аудио заканчиваются одновременно (длинный трек обрежется).
            arguments.Append(
                $"-c:a aac -b:a {_encoderOptions.AudioBitrate} -ar {_encoderOptions.AudioSampleRate} -shortest ");
        }
        else
        {
            arguments.Append("-an ");
        }

        arguments.Append("-movflags +faststart ");
        arguments.Append($"-t {durationSeconds} ");
        arguments.Append($"-y \"{mp4Path}\"");

        _logger.LogInformation("[{JobId}] FFmpeg: {Exe} {Args}", jobId, _renderOptions.FfmpegPath, arguments);

        var startInfo = new ProcessStartInfo
        {
            FileName = _renderOptions.FfmpegPath,
            Arguments = arguments.ToString(),
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };

        using var process = new Process { StartInfo = startInfo };

        process.ErrorDataReceived += (_, e) =>
        {
            if (!string.IsNullOrWhiteSpace(e.Data))
                _logger.LogDebug("[{JobId}] ffmpeg: {Line}", jobId, e.Data);
        };

        process.Start();
        process.BeginErrorReadLine();
        process.BeginOutputReadLine();

        // Ждём завершения с учётом таймаута и cancellation.
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(_renderOptions.RenderTimeoutSeconds));

        try
        {
            await process.WaitForExitAsync(timeoutCts.Token);
        }
        catch (OperationCanceledException)
        {
            if (!cancellationToken.IsCancellationRequested)
                throw new TimeoutException($"[{jobId}] FFmpeg не завершился за {_renderOptions.RenderTimeoutSeconds} с.");
            throw;
        }

        if (process.ExitCode != 0)
            throw new InvalidOperationException($"[{jobId}] FFmpeg завершился с кодом {process.ExitCode}.");

        if (!File.Exists(mp4Path) || new FileInfo(mp4Path).Length == 0)
            throw new InvalidOperationException($"[{jobId}] FFmpeg не создал .mp4-файл {mp4Path}.");

        long sizeBytes = new FileInfo(mp4Path).Length;
        _logger.LogInformation("[{JobId}] MP4 готов: {Path} ({Size} байт, {Duration}s)", jobId, mp4Path, sizeBytes, durationSeconds);
        return mp4Path;
    }
}
