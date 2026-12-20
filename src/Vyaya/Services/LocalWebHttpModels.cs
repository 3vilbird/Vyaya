using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace Vyaya.Services;

public sealed class LocalWebHttpRequest
{
    public string Method { get; init; } = "GET";
    public string Path { get; init; } = "/";
    public Dictionary<string, string> Query { get; init; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, string> Headers { get; init; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, string> Cookies { get; init; } = new(StringComparer.Ordinal);
    public byte[] Body { get; init; } = Array.Empty<byte>();
    public string ClientIp { get; init; } = "127.0.0.1";

    public string GetBodyAsUtf8() => Encoding.UTF8.GetString(Body);
}

public sealed class LocalWebHttpResponse
{
    public int StatusCode { get; init; } = 200;
    public string ReasonPhrase { get; init; } = "OK";
    public string ContentType { get; init; } = "application/json; charset=utf-8";
    public byte[] Body { get; init; } = Array.Empty<byte>();
    public Dictionary<string, string> ExtraHeaders { get; init; } = new(StringComparer.OrdinalIgnoreCase);

    public static LocalWebHttpResponse Text(int code, string reason, string text, string contentType = "text/plain; charset=utf-8") =>
        new()
        {
            StatusCode = code,
            ReasonPhrase = reason,
            ContentType = contentType,
            Body = Encoding.UTF8.GetBytes(text)
        };

    public static LocalWebHttpResponse Json(int code, string reason, string json) =>
        Text(code, reason, json, "application/json; charset=utf-8");

    public static LocalWebHttpResponse Bytes(int code, string reason, byte[] bytes, string contentType) =>
        new()
        {
            StatusCode = code,
            ReasonPhrase = reason,
            ContentType = contentType,
            Body = bytes
        };
}

/// <summary>
/// Manages per-session PIN authentication, session cookies/tokens, and failed-attempt rate limiting.
/// </summary>
public sealed class LocalWebSessionAuth
{
    public const string SessionCookieName = "vyaya_session";
    private const int MaxFailedAttempts = 5;
    private static readonly TimeSpan LockoutDuration = TimeSpan.FromSeconds(60);

    private readonly ConcurrentDictionary<string, DateTime> _sessions = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, (int Count, DateTime? LockedUntilUtc)> _failedAttempts = new(StringComparer.Ordinal);
    private string _pin = string.Empty;

    public string Reset(string? newPin = null)
    {
        _sessions.Clear();
        _failedAttempts.Clear();
        _pin = newPin ?? RandomNumberGenerator.GetInt32(100000, 1000000).ToString();
        return _pin;
    }

    public void Clear()
    {
        _sessions.Clear();
        _failedAttempts.Clear();
        _pin = string.Empty;
    }

    public bool IsLockedOut(string clientIp, out int retryAfterSeconds)
    {
        retryAfterSeconds = 0;
        if (!_failedAttempts.TryGetValue(clientIp, out var entry) || entry.LockedUntilUtc == null)
            return false;

        var remaining = entry.LockedUntilUtc.Value - DateTime.UtcNow;
        if (remaining <= TimeSpan.Zero)
        {
            _failedAttempts.TryRemove(clientIp, out _);
            return false;
        }

        retryAfterSeconds = Math.Max(1, (int)Math.Ceiling(remaining.TotalSeconds));
        return true;
    }

    public bool TryLogin(string clientIp, string suppliedPin, out string token)
    {
        token = string.Empty;
        if (string.IsNullOrEmpty(_pin) || string.IsNullOrWhiteSpace(suppliedPin))
        {
            RecordFailure(clientIp);
            return false;
        }

        var expectedBytes = Encoding.UTF8.GetBytes(_pin);
        var actualBytes = Encoding.UTF8.GetBytes(suppliedPin.Trim());
        bool match = CryptographicOperations.FixedTimeEquals(expectedBytes, actualBytes);

        if (!match)
        {
            RecordFailure(clientIp);
            return false;
        }

        _failedAttempts.TryRemove(clientIp, out _);
        token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        _sessions[token] = DateTime.UtcNow;
        return true;
    }

    public bool IsAuthenticated(LocalWebHttpRequest request)
    {
        var token = ExtractToken(request);
        return !string.IsNullOrEmpty(token) && _sessions.ContainsKey(token);
    }

    public void Logout(LocalWebHttpRequest request)
    {
        var token = ExtractToken(request);
        if (!string.IsNullOrEmpty(token))
        {
            _sessions.TryRemove(token, out _);
        }
    }

    public static string? ExtractToken(LocalWebHttpRequest request)
    {
        if (request.Cookies.TryGetValue(SessionCookieName, out var cookieToken) &&
            !string.IsNullOrWhiteSpace(cookieToken))
        {
            return cookieToken;
        }

        if (request.Headers.TryGetValue("Authorization", out var authHeader) &&
            authHeader.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
        {
            return authHeader["Bearer ".Length..].Trim();
        }

        if (request.Headers.TryGetValue("X-Vyaya-Token", out var customHeader) &&
            !string.IsNullOrWhiteSpace(customHeader))
        {
            return customHeader.Trim();
        }

        return null;
    }

    public static bool IsAllowedClientIp(IPAddress? address)
    {
        if (address == null)
            return false;

        if (address.IsIPv4MappedToIPv6)
            address = address.MapToIPv4();

        if (IPAddress.IsLoopback(address))
            return true;

        if (address.AddressFamily != AddressFamily.InterNetwork)
            return false;

        var b = address.GetAddressBytes();
        return b[0] == 10 ||
               (b[0] == 172 && b[1] >= 16 && b[1] <= 31) ||
               (b[0] == 192 && b[1] == 168);
    }

    private void RecordFailure(string clientIp)
    {
        _failedAttempts.AddOrUpdate(
            clientIp,
            _ => (1, null),
            (_, existing) =>
            {
                int count = existing.Count + 1;
                DateTime? lockedUntil = count >= MaxFailedAttempts
                    ? DateTime.UtcNow.Add(LockoutDuration)
                    : null;
                return (count, lockedUntil);
            });
    }
}
