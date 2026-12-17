using System.Security.Cryptography;
using System.Text;
using System.Buffers.Text;

namespace ModeSync.Infrastructure.Notifications;

/// <summary>
/// Підписаний токен відписки з листа: хто й від якого типу сповіщень. Ключ виводиться з ключа підпису JWT,
/// тож окремий секрет не потрібен; зміна ключа JWT робить старі посилання недійсними.
/// </summary>
public static class UnsubscribeToken
{
    public static string Create(string secret, Guid userId, string typeKey)
    {
        var payload = userId.ToByteArray().Concat(Encoding.UTF8.GetBytes(typeKey)).ToArray();
        return $"{Base64Url.EncodeToString(payload)}.{Base64Url.EncodeToString(Sign(secret, payload))}";
    }

    public static bool TryRead(string secret, string token, out Guid userId, out string typeKey)
    {
        (userId, typeKey) = (Guid.Empty, "");
        var parts = token.Split('.');
        try
        {
            if (parts.Length != 2)
            {
                return false;
            }

            var payload = Base64Url.DecodeFromChars(parts[0]);
            if (payload.Length <= 16 || !CryptographicOperations.FixedTimeEquals(Sign(secret, payload), Base64Url.DecodeFromChars(parts[1])))
            {
                return false;
            }

            (userId, typeKey) = (new Guid(payload.AsSpan(0, 16)), Encoding.UTF8.GetString(payload, 16, payload.Length - 16));
            return true;
        }
        catch (FormatException)
        {
            return false;
        }
    }

    private static byte[] Sign(string secret, byte[] payload) =>
        HMACSHA256.HashData(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), "unsubscribe"u8), payload)[..16];
}
