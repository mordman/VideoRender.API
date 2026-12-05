using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.SignalR;
using VideoRender.Api.Contracts;
using VideoRender.Api.Hubs;

namespace VideoRender.Api.Services;

/// <summary>
/// Отправка исходящих вебхуков с HMAC-SHA256 подписью и retry-политикой
/// (3 попытки с экспоненциальной задержкой: 2s, 4s, 8s).
/// </summary>
public class WebhookNotifier : IWebhookNotifier
{
    private const int MaxAttempts = 3;
    private static readonly TimeSpan[] RetryDelays =
    [
        TimeSpan.FromSeconds(2),
        TimeSpan.FromSeconds(4),
        TimeSpan.FromSeconds(8)
    ];

    private readonly IHttpClientFactory _httpClientFactory;
    private readonly IHubContext<RenderHub> _hubContext;
    private readonly ILogger<WebhookNotifier> _logger;

    private static readonly JsonSerializerOptions PayloadJsonOptions = new(JsonSerializerDefaults.Web);

    public WebhookNotifier(IHttpClientFactory httpClientFactory, IHubContext<RenderHub> hubContext, ILogger<WebhookNotifier> logger)
    {
        _httpClientFactory = httpClientFactory;
        _hubContext = hubContext;
        _logger = logger;
    }

    public async Task NotifyAsync(string webhookUrl, string? webhookSecret, WebhookPayload payload, CancellationToken cancellationToken = default)
    {
        byte[] body = JsonSerializer.SerializeToUtf8Bytes(payload, PayloadJsonOptions);

        for (int attempt = 1; attempt <= MaxAttempts; attempt++)
        {
            try
            {
                using HttpClient client = _httpClientFactory.CreateClient("webhooks");
                using var request = new HttpRequestMessage(HttpMethod.Post, webhookUrl)
                {
                    Content = new ByteArrayContent(body)
                };
                request.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/json");

                if (!string.IsNullOrEmpty(webhookSecret))
                {
                    request.Headers.Add(WebhookSigner.SignatureHeader, WebhookSigner.Sign(webhookSecret, body));
                }

                using HttpResponseMessage response = await client.SendAsync(request, cancellationToken);
                if (response.IsSuccessStatusCode)
                {
                    _logger.LogInformation(
                        "Вебхук {Event} для задачи {JobId} доставлен в {Url} (попытка {Attempt})",
                        payload.Event, payload.JobId, webhookUrl, attempt);
                    return;
                }

                _logger.LogWarning(
                    "Вебхук {Event} для задачи {JobId}: {Url} ответил {Status} (попытка {Attempt}/{Max})",
                    payload.Event, payload.JobId, webhookUrl, (int)response.StatusCode, attempt, MaxAttempts);
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException
                && !cancellationToken.IsCancellationRequested)
            {
                _logger.LogWarning(ex,
                    "Ошибка доставки вебхука {Event} для задачи {JobId} в {Url} (попытка {Attempt}/{Max})",
                    payload.Event, payload.JobId, webhookUrl, attempt, MaxAttempts);
            }

            if (attempt < MaxAttempts)
            {
                TimeSpan delay = RetryDelays[Math.Min(attempt - 1, RetryDelays.Length - 1)];
                await Task.Delay(delay, cancellationToken);
            }
        }

        _logger.LogError(
            "Вебхук {Event} для задачи {JobId} не доставлен в {Url} после {Max} попыток",
            payload.Event, payload.JobId, webhookUrl, MaxAttempts);
    }
}

/// <summary>
/// Контракт сервиса доставки вебхуков.
/// </summary>
public interface IWebhookNotifier
{
    /// <summary>
    /// Отправляет POST с JSON-пейлоадом на webhookUrl. При заданном секретe
    /// добавляет заголовок X-Webhook-Signature (HMAC-SHA256 от тела запроса).
    /// </summary>
    Task NotifyAsync(string webhookUrl, string? webhookSecret, WebhookPayload payload, CancellationToken cancellationToken = default);
}
