using System.Security.Cryptography;
using System.Text;

namespace VideoRender.Api.Services;

/// <summary>
/// Утилита для вычисления HMAC-SHA256 подписи тела вебхука.
/// Сигнатура: hex(HMAC-SHA256(secret, body)) — кладётся в заголовок X-Webhook-Signature.
/// </summary>
public static class WebhookSigner
{
    public const string SignatureHeader = "X-Webhook-Signature";

    /// <summary>Вычисляет подпись тела запроса.</summary>
    public static string Sign(string secret, byte[] body)
    {
        using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(secret));
        byte[] hash = hmac.ComputeHash(body);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    /// <summary>Проверяет подпись в формате "sha256={hex}" или "{hex}".</summary>
    public static bool Verify(string secret, byte[] body, string? receivedSignature)
    {
        if (string.IsNullOrWhiteSpace(receivedSignature)) return false;

        string expected = Sign(secret, body);
        string received = receivedSignature.Trim();
        if (received.StartsWith("sha256=", StringComparison.OrdinalIgnoreCase))
            received = received["sha256=".Length..];

        return CryptographicOperations.FixedTimeEquals(
            Convert.FromHexString(expected),
            Convert.FromHexString(received));
    }
}
