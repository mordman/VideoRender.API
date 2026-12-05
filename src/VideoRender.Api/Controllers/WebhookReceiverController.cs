using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;
using VideoRender.Api.Contracts;
using VideoRender.Api.Hubs;
using VideoRender.Api.Services;

namespace VideoRender.Api.Controllers;

/// <summary>
/// Тестовый приёмник вебхуков: логирует входящие уведомления и проверяет подпись
/// X-Webhook-Signature, чтобы вебхуки можно было тестировать локально без внешних сервисов
/// (например, указав webhookUrl = http://localhost:5000/api/webhook-receiver).
/// </summary>
[ApiController]
[Route("api/webhook-receiver")]
public class WebhookReceiverController : ControllerBase
{
    /// <summary>Кольцевой буфер последних вебхуков (для отладки).</summary>
    private static readonly System.Collections.Concurrent.ConcurrentQueue<WebhookReceivedEvent> RecentEvents = new();

    private const int MaxStoredEvents = 20;
    private readonly IConfiguration _configuration;
    private readonly IHubContext<RenderHub> _hubContext;
    private readonly ILogger<WebhookReceiverController> _logger;

    public WebhookReceiverController(
        IConfiguration configuration,
        IHubContext<RenderHub> hubContext,
        ILogger<WebhookReceiverController> logger)
    {
        _configuration = configuration;
        _hubContext = hubContext;
        _logger = logger;
    }

    /// <summary>
    /// Принимает вебхук render.completed / render.failed, проверяет HMAC-SHA256 подпись
    /// (секрет из заголовка или настройки Webhook:TestSecret), логирует и рассылает в SignalR.
    /// </summary>
    [HttpPost]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public async Task<IActionResult> Receive()
    {
        using var reader = new StreamReader(Request.Body);
        string body = await reader.ReadToEndAsync();

        string? signature = Request.Headers[WebhookSigner.SignatureHeader].FirstOrDefault();

        // Секрет берём: 1) из заголовка X-Webhook-Secret (для тестов), 2) из конфигурации.
        string? secret = Request.Headers["X-Webhook-Secret"].FirstOrDefault()
            ?? _configuration["Webhook:TestSecret"];

        bool signatureValid = false;
        if (!string.IsNullOrEmpty(secret) && !string.IsNullOrEmpty(signature))
        {
            signatureValid = WebhookSigner.Verify(secret, System.Text.Encoding.UTF8.GetBytes(body), signature);
        }

        WebhookPayload? payload = null;
        try
        {
            payload = System.Text.Json.JsonSerializer.Deserialize<WebhookPayload>(body, new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web));
        }
        catch (System.Text.Json.JsonException)
        {
            // Пейлоад не обязателен быть нашим форматом — просто логируем тело.
        }

        _logger.LogInformation(
            "Вебхук получен: event={Event}, jobId={JobId}, status={Status}, videoUrl={VideoUrl}, подпись: {SignatureState}",
            payload?.Event ?? "?", payload?.JobId ?? "?", payload?.Status ?? "?", payload?.VideoUrl ?? "-",
            string.IsNullOrEmpty(signature) ? "отсутствует" : signatureValid ? "валидна" : "НЕВАЛИДНА");

        var received = new WebhookReceivedEvent
        {
            Signature = signature ?? string.Empty,
            SignatureValid = signatureValid,
            Payload = payload
        };
        RecentEvents.Enqueue(received);
        while (RecentEvents.Count > MaxStoredEvents && RecentEvents.TryDequeue(out _))
        {
            // Оставляем только последние MaxStoredEvents событий.
        }

        // Рассылаем вебхук всем подписанным на SignalR-группу "webhooks" (для MAUI-клиента).
        await _hubContext.Clients.Group("webhooks").SendAsync("WebhookReceived", received);

        // Подпись опциональна: 401 возвращаем только если секрет настроен и подпись не сошлась.
        if (!string.IsNullOrEmpty(secret) && !string.IsNullOrEmpty(signature) && !signatureValid)
        {
            return Unauthorized(new { error = "Неверная подпись X-Webhook-Signature." });
        }

        return Ok(new
        {
            received = true,
            signatureValid,
            @event = payload?.Event,
            jobId = payload?.JobId
        });
    }

    /// <summary>
    /// Последние полученные вебхуки (для быстрой проверки без логов).
    /// </summary>
    [HttpGet]
    public IActionResult Recent() => Ok(new { count = RecentEvents.Count, events = RecentEvents.ToArray() });
}
