using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using VideoRender.Client.Models;

namespace VideoRender.Client.Services;

/// <summary>
/// Typed-клиент поверх VideoRender.API: шаблоны, синхронный/асинхронный рендер, статус.
/// </summary>
public class VideoRenderApiClient
{
    private readonly HttpClient _http;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public VideoRenderApiClient()
    {
        // Android-эмулятор обращается к хост-машине через 10.0.2.2, поэтому
        // HttpClient создаём с ручным BaseAddress (обновляется из ViewModel).
        _http = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
    }

    public string BaseUrl
    {
        get => _http.BaseAddress?.ToString().TrimEnd('/') ?? string.Empty;
        set => _http.BaseAddress = new Uri(value.TrimEnd('/'));
    }

    /// <summary>GET /api/templates</summary>
    public async Task<List<TemplateInfo>> GetTemplatesAsync(CancellationToken ct = default)
    {
        TemplatesListResponse? response = await _http.GetFromJsonAsync<TemplatesListResponse>("/api/templates", Json, ct);
        return response?.Templates ?? [];
    }

    /// <summary>POST /api/render/sync — возвращает результат в рамках запроса.</summary>
    public async Task<RenderResultResponse> RenderSyncAsync(RenderRequest request, CancellationToken ct = default)
    {
        var payload = new
        {
            templateName = request.TemplateName,
            durationSeconds = request.DurationSeconds,
            audioFileName = request.AudioFileName,
            data = JsonSerializer.Deserialize<JsonElement>(string.IsNullOrWhiteSpace(request.DataJson) ? "{}" : request.DataJson)
        };
        using var response = await _http.PostAsJsonAsync("/api/render/sync", payload, Json, ct);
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
            data = JsonSerializer.Deserialize<JsonElement>(string.IsNullOrWhiteSpace(request.DataJson) ? "{}" : request.DataJson),
            webhookUrl = request.WebhookUrl,
            webhookSecret = request.WebhookSecret
        };
        using var response = await _http.PostAsJsonAsync("/api/render/async", payload, Json, ct);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<RenderAsyncAcceptedResponse>(Json, ct))!;
    }

    /// <summary>GET /api/render/status/{jobId} — fallback-поллинг статуса.</summary>
    public async Task<RenderResultResponse?> GetStatusAsync(string jobId, CancellationToken ct = default)
    {
        return await _http.GetFromJsonAsync<RenderResultResponse>($"/api/render/status/{jobId}", Json, ct);
    }
}
