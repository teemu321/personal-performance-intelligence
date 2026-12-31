using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.Extensions.Configuration;

namespace Garmin.Api;

/// <summary>Token metadata that is safe to report. Never contains the token itself.</summary>
public sealed record TokenInfo(bool IsPlainTextJwt, DateTimeOffset ObtainedAt, DateTimeOffset? ExpiresAt);

/// <summary>Exchanges the personal API key for an access token and caches it in memory.</summary>
public sealed class GarminTokenProvider(HttpClient http, IConfiguration configuration)
{
    private const string TokenPath = "/personalapitoken-service/personal-api/personal-api-key/token";
    private static readonly TimeSpan RenewalMargin = TimeSpan.FromHours(1);
    private static readonly TimeSpan MinimumAge = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan DocumentedLifetime = TimeSpan.FromHours(24);

    private readonly SemaphoreSlim _gate = new(1, 1);
    private string? _token;
    private DateTimeOffset _renewAt;

    public TokenInfo? Info { get; private set; }

    public async Task<string> GetTokenAsync(CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            return _token is not null && DateTimeOffset.UtcNow < _renewAt
                ? _token
                : await ExchangeAsync(ct);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Returns a new token after a 401, or null when the current token is so fresh
    /// that the 401 cannot be explained by expiry.
    /// </summary>
    public async Task<string?> RenewAfterUnauthorizedAsync(CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var isFresh = Info is not null && DateTimeOffset.UtcNow - Info.ObtainedAt < MinimumAge;
            return isFresh ? null : await ExchangeAsync(ct);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Removes the API key and the token from a text, in case an error message quotes them.</summary>
    public string Redact(string text)
    {
        foreach (var secret in new[] { ConfiguredKey(), _token })
        {
            text = string.IsNullOrEmpty(secret) ? text : text.Replace(secret, "[redacted]");
        }
        return text;
    }

    private async Task<string> ExchangeAsync(CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, TokenPath);
        request.Headers.Authorization = new AuthenticationHeaderValue("ApiKey", ReadApiKey());
        using var response = await http.SendAsync(request, ct);
        if (response.IsSuccessStatusCode)
        {
            var body = (await response.Content.ReadAsStringAsync(ct)).Trim();
            var token = body.Trim('"');
            if (token.Length == 0 || token.Any(char.IsWhiteSpace) || token.StartsWith('{'))
            {
                throw new InvalidOperationException("The token endpoint answered successfully, but the body is not a plain token.");
            }
            var obtainedAt = DateTimeOffset.UtcNow;
            var expiresAt = ReadExpiry(token);
            Info = new TokenInfo(expiresAt is not null && body == token, obtainedAt, expiresAt);
            _renewAt = RenewalTime(obtainedAt, expiresAt ?? obtainedAt + DocumentedLifetime);
            _token = token;
            return token;
        }
        throw new InvalidOperationException($"Token exchange failed with HTTP {(int)response.StatusCode}. Check that the API key is valid.");
    }

    private string ReadApiKey()
    {
        var key = ConfiguredKey();
        return string.IsNullOrEmpty(key)
            ? throw new InvalidOperationException("API key is missing. Set Garmin:ApiKey with dotnet user-secrets or the GARMIN_PERSONAL_API_KEY environment variable.")
            : key;
    }

    private string? ConfiguredKey() =>
        (configuration["Garmin:ApiKey"] ?? configuration["GARMIN_PERSONAL_API_KEY"])?.Trim();

    /// <summary>A token that lives under an hour (the key itself expires soon) is used until it expires.</summary>
    private static DateTimeOffset RenewalTime(DateTimeOffset obtainedAt, DateTimeOffset expiresAt)
    {
        var normal = expiresAt - RenewalMargin;
        return normal > obtainedAt + MinimumAge ? normal : expiresAt;
    }

    /// <summary>Reads the exp claim without verifying the signature.</summary>
    private static DateTimeOffset? ReadExpiry(string token)
    {
        var parts = token.Split('.');
        if (parts.Length == 3)
        {
            try
            {
                var payload = parts[1].Replace('-', '+').Replace('_', '/');
                payload = payload.PadRight((payload.Length + 3) / 4 * 4, '=');
                using var json = JsonDocument.Parse(Convert.FromBase64String(payload));
                return json.RootElement.TryGetProperty("exp", out var exp) && exp.TryGetInt64(out var seconds)
                    ? DateTimeOffset.FromUnixTimeSeconds(seconds)
                    : null;
            }
            catch (Exception ex) when (ex is FormatException or JsonException or InvalidOperationException or ArgumentOutOfRangeException)
            {
                return null;
            }
        }
        return null;
    }
}
