using System.Net.Http.Json;
using System.Text.Json;
using VideoRender.Client.Models;

namespace VideoRender.Client.Services;

/// <summary>
/// Typed-клиент поверх VideoRender.API: шаблоны, синхронный/асинхронный рендер, статус.
/// BaseUrl можно менять в любой момент: HttpClient не мутируется после первого запроса
/// (свойства HttpClient запрещают изменение после начала использования),
/// а каждый запрос строится по абсолютному URI.
/// </summary>
public class VideoRenderApiClient : IDisposable
{
    private readonly HttpClient _http;
    private string _baseUrl = "http://localhost:5000";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public VideoRenderApiClient()
    {
        // Android-эмулятор обращается к хост-машине через 10.0.2.2 — URL задаёт ViewModel.
        _http = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
    }

    public string BaseUrl
    {
        get => _baseUrl;
        set
        {
            string trimmed = (value ?? string.Empty).Trim().TrimEnd('/');
            if (!Uri.TryCreate(trimmed, UriKind.Absolute, out Uri? uri)
                || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
                throw new ArgumentException($"Некорректный Base URL: '{value}'. Ожидается абсолютный http(s) URL.");
            _baseUrl = trimmed;
        }
    }

    private string RequestUrl(string path) => $"{_baseUrl}{path}";

    /// <summary>GET /api/templates</summary>
    public async Task<List<TemplateInfo>> GetTemplatesAsync(CancellationToken ct = default)
    {
        using var response = await _http.GetAsync(RequestUrl("/api/templates"), ct);
        response.EnsureSuccessStatusCode();
        TemplatesListResponse? result = await response.Content.ReadFromJsonAsync<TemplatesListResponse>(Json, ct);
        return result?.Templates ?? [];
    }

    /// <summary>POST /api/render/sync — возвращает результат в рамках запроса.</summary>
    public async Task<RenderResultResponse> RenderSyncAsync(RenderRequest request, CancellationToken ct = default)
    {
        var payload = new
        {
            templateName = request.TemplateName,
            durationSeconds = request.DurationSeconds,
            audioFileName = request.AudioFileName,
            width = request.Width,
            height = request.Height,
            quality = request.Quality,
            data = JsonSerializer.Deserialize<JsonElement>(string.IsNullOrWhiteSpace(request.DataJson) ? "{}" : request.DataJson)
        };
        using var response = await _http.PostAsJsonAsync(RequestUrl("/api/render/sync"), payload, Json, ct);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<RenderResultResponse>(Json, ct))!;
    }

    /// <summary>POST /api/render/async — 202 Accepted + jobId.</summary>
    public async Task<RenderAsyncAcceptedResponse> RenderAsyncAsync(RenderRequest request, CancellationToken ct = default)
    {
        var payload = new
        {
            templateName = request.TemplateName,
            durationSeconds = request.DurationSeconds,
            audioFileName = request.AudioFileName,
            width = request.Width,
            height = request.Height,
            quality = request.Quality,
            data = JsonSerializer.Deserialize<JsonElement>(string.IsNullOrWhiteSpace(request.DataJson) ? "{}" : request.DataJson),
            webhookUrl = request.WebhookUrl,
            webhookSecret = request.WebhookSecret
        };
        using var response = await _http.PostAsJsonAsync(RequestUrl("/api/render/async"), payload, Json, ct);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<RenderAsyncAcceptedResponse>(Json, ct))!;
    }

    /// <summary>GET /api/render/status/{jobId} — fallback-поллинг статуса.</summary>
    public async Task<RenderResultResponse?> GetStatusAsync(string jobId, CancellationToken ct = default)
    {
        using var response = await _http.GetAsync(RequestUrl($"/api/render/status/{jobId}"), ct);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<RenderResultResponse>(Json, ct);
    }

    /// <summary>
    /// POST /api/render/page — HTML-страница, на которой основан рендер
    /// (шаблон + внедрённые данные), без генерации видео.
    /// Тело запроса совпадает с sync; ответ — JSON-конверт с полем html.
    /// </summary>
    public async Task<string> GetRenderPageAsync(RenderRequest request, CancellationToken ct = default)
    {
        var payload = new
        {
            templateName = request.TemplateName,
            durationSeconds = request.DurationSeconds,
            audioFileName = request.AudioFileName,
            width = request.Width,
            height = request.Height,
            quality = request.Quality,
            data = JsonSerializer.Deserialize<JsonElement>(string.IsNullOrWhiteSpace(request.DataJson) ? "{}" : request.DataJson)
        };
        using var response = await _http.PostAsJsonAsync(RequestUrl("/api/render/page"), payload, Json, ct);
        response.EnsureSuccessStatusCode();
        RenderPageResponse? result = await response.Content.ReadFromJsonAsync<RenderPageResponse>(Json, ct);
        return result?.Html ?? string.Empty;
    }

    /// <summary>Скачивает видео по публичному URL в память (ролики небольшие, до нескольких МБ).</summary>
    public async Task<Stream> DownloadVideoAsync(string videoUrl, CancellationToken ct = default)
    {
        using var response = await _http.GetAsync(videoUrl, ct);
        response.EnsureSuccessStatusCode();
        var buffer = new MemoryStream();
        await response.Content.CopyToAsync(buffer, ct);
        buffer.Position = 0;
        return buffer;
    }

    public void Dispose()
    {
        _http.Dispose();
        GC.SuppressFinalize(this);
    }
}