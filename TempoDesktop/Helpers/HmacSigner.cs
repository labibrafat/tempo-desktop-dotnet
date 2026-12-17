using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace TempoDesktop.Helpers;

public static class HmacSigner
{
    private static readonly byte[] TokenRotationMsg = Encoding.UTF8.GetBytes("tempo-token-rotation-v1");

    public static Dictionary<string, string> SignRequest(string authToken, string bodyStr = "{}")
    {
        long timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        string timestampStr = timestamp.ToString();
        string nonce = Guid.NewGuid().ToString("N");

        string signedMessage = $"{bodyStr}\n{timestampStr}\n{nonce}";

        using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(authToken));
        byte[] hash = hmac.ComputeHash(Encoding.UTF8.GetBytes(signedMessage));
        string signature = Convert.ToHexString(hash).ToLowerInvariant();

        return new Dictionary<string, string>
        {
            { "Authorization", $"Bearer {authToken}" },
            { "X-Tempo-Signature", signature },
            { "X-Tempo-Timestamp", timestampStr },
            { "X-Tempo-Nonce", nonce },
            { "Content-Type", "application/json" }
        };
    }

    public static string RotateToken(string currentToken)
    {
        using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(currentToken));
        byte[] hash = hmac.ComputeHash(TokenRotationMsg);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    public static (string Signature, long TimestampMs) SignWebSocketPayload(string authToken, string rawJson)
    {
        long ts = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        string message = $"{rawJson}\n{ts}";

        using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(authToken));
        byte[] hash = hmac.ComputeHash(Encoding.UTF8.GetBytes(message));
        string sig = Convert.ToHexString(hash).ToLowerInvariant();

        return (sig, ts);
    }

    public static string BuildPlaysPayload(string deviceName, object plays)
    {
        var payload = new
        {
            device_name = deviceName,
            plays = plays
        };
        return JsonSerializer.Serialize(payload);
    }
}
