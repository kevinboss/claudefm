using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace ClaudeFm;

/// <summary>Device-code challenge returned by YouTube's OAuth2 endpoint.</summary>
public sealed record DeviceCodeResponse(
    string DeviceCode,
    string UserCode,
    string VerificationUrl,
    int ExpiresInSeconds,
    int IntervalSeconds
);

/// <summary>Thrown when YouTube OAuth sign-in or token refresh fails.</summary>
public sealed class YouTubeAuthException(string message) : Exception(message);

public static class YouTubeAuth
{
    const string ClientId =
        "652469312169-4lvs9bnhr9lpns9v451j5oivd81vjvu1.apps.googleusercontent.com";
    const string ClientSecret = "3fTWrBJI5Uojm1TK7_iJCW5Z";
    const string Scope = "https://www.googleapis.com/auth/youtube";
    const string DeviceModel = "PICO4";

    const string DeviceCodeUrl = "https://www.youtube.com/o/oauth2/device/code";
    const string TokenUrl = "https://www.youtube.com/o/oauth2/token";
    const string RevokeUrl = "https://oauth2.googleapis.com/revoke";
    const string PlayerUrl = "https://youtubei.googleapis.com/youtubei/v1/player?prettyPrint=false";
    const string VisitorDataUrl = "https://www.youtube.com/sw.js_data";

    const string VrClientVersion = "1.64.34";
    const string VrUserAgent =
        "com.google.android.apps.youtube.vr.pico/1.64.34 (Linux; U; Android 10; en_US; A8110 Build/5.13.7) gzip";
    const string VisitorUserAgent =
        "com.google.android.youtube/20.10.38 (Linux; U; ANDROID 11) gzip";

    /// <summary>Creates an <see cref="HttpClient"/> that does not persist cookies across requests.</summary>
    public static HttpClient CreateHttpClient() =>
        new(new SocketsHttpHandler { UseCookies = false });

    /// <summary>Starts the YouTube OAuth2 device-code flow and returns the user code and verification URL.</summary>
    public static async Task<DeviceCodeResponse> RequestDeviceCodeAsync(
        HttpClient http,
        CancellationToken ct
    )
    {
        var payload = JsonSerializer.Serialize(
            new
            {
                client_id = ClientId,
                scope = Scope,
                device_id = Guid.NewGuid().ToString("N"),
                device_model = DeviceModel,
            }
        );

        using var req = new HttpRequestMessage(HttpMethod.Post, DeviceCodeUrl)
        {
            Content = new StringContent(payload, Encoding.UTF8, "application/json"),
        };
        using var resp = await http.SendAsync(req, ct);
        var body = await resp.Content.ReadAsStringAsync(ct);

        using var doc = ParseJsonOrNull(body);
        if (doc != null && TryGetString(doc.RootElement, "error", out var error))
            throw new YouTubeAuthException($"Could not start YouTube sign-in ({error}).");
        if (!resp.IsSuccessStatusCode || doc == null)
            throw new YouTubeAuthException(
                $"Could not start YouTube sign-in (HTTP {(int)resp.StatusCode})."
            );

        var root = doc.RootElement;
        if (
            !TryGetString(root, "device_code", out var deviceCode)
            || !TryGetString(root, "user_code", out var userCode)
            || !TryGetString(root, "verification_url", out var verificationUrl)
        )
            throw new YouTubeAuthException("YouTube returned an incomplete device-code response.");

        var expiresIn = TryGetInt(root, "expires_in", out var exp) && exp > 0 ? exp : 1800;
        var interval = TryGetInt(root, "interval", out var iv) && iv > 0 ? iv : 5;
        return new DeviceCodeResponse(deviceCode, userCode, verificationUrl, expiresIn, interval);
    }

    /// <summary>Polls YouTube's OAuth2 token endpoint until the user completes sign-in or the code expires.</summary>
    public static async Task<YouTubeToken> PollForTokenAsync(
        HttpClient http,
        DeviceCodeResponse code,
        CancellationToken ct,
        TimeProvider? clock = null
    )
    {
        clock ??= TimeProvider.System;
        var deadline = clock.GetUtcNow().AddSeconds(code.ExpiresInSeconds);
        var interval = Math.Max(1, code.IntervalSeconds);

        var payload = JsonSerializer.Serialize(
            new
            {
                client_id = ClientId,
                client_secret = ClientSecret,
                code = code.DeviceCode,
                grant_type = "http://oauth.net/grant_type/device/1.0",
            }
        );

        while (true)
        {
            if (clock.GetUtcNow() >= deadline)
                throw new YouTubeAuthException("Sign-in timed out before the code was confirmed.");

            await Task.Delay(TimeSpan.FromSeconds(interval), clock, ct);

            using var req = new HttpRequestMessage(HttpMethod.Post, TokenUrl)
            {
                Content = new StringContent(payload, Encoding.UTF8, "application/json"),
            };
            using var resp = await http.SendAsync(req, ct);
            var body = await resp.Content.ReadAsStringAsync(ct);

            using var doc = ParseJsonOrNull(body);
            if (doc != null && TryGetString(doc.RootElement, "error", out var error))
            {
                switch (error)
                {
                    case "authorization_pending":
                        continue;
                    case "slow_down":
                        interval += 5;
                        continue;
                    case "expired_token":
                        throw new YouTubeAuthException(
                            "Sign-in timed out before the code was confirmed."
                        );
                    case "access_denied":
                        throw new YouTubeAuthException("Sign-in was cancelled.");
                    default:
                        throw new YouTubeAuthException($"YouTube rejected sign-in ({error}).");
                }
            }

            if (!resp.IsSuccessStatusCode || doc == null)
                throw new YouTubeAuthException(
                    $"YouTube sign-in failed (HTTP {(int)resp.StatusCode})."
                );

            var root = doc.RootElement;
            if (
                !TryGetString(root, "refresh_token", out var refreshToken)
                || !TryGetString(root, "access_token", out var accessToken)
            )
                throw new YouTubeAuthException("YouTube sign-in returned no usable token.");

            var expiresIn = TryGetInt(root, "expires_in", out var exp) && exp > 0 ? exp : 3600;
            var tokenType = TryGetString(root, "token_type", out var tt) ? tt : "Bearer";
            return new YouTubeToken(
                refreshToken,
                accessToken,
                clock.GetUtcNow().AddSeconds(expiresIn),
                tokenType
            );
        }
    }

    /// <summary>Exchanges a saved refresh token for a fresh access token.</summary>
    public static async Task<YouTubeToken> RefreshTokenAsync(
        HttpClient http,
        YouTubeToken token,
        CancellationToken ct,
        TimeProvider? clock = null
    )
    {
        clock ??= TimeProvider.System;
        var payload = JsonSerializer.Serialize(
            new
            {
                client_id = ClientId,
                client_secret = ClientSecret,
                refresh_token = token.RefreshToken,
                grant_type = "refresh_token",
            }
        );

        using var req = new HttpRequestMessage(HttpMethod.Post, TokenUrl)
        {
            Content = new StringContent(payload, Encoding.UTF8, "application/json"),
        };
        using var resp = await http.SendAsync(req, ct);
        var body = await resp.Content.ReadAsStringAsync(ct);

        using var doc = ParseJsonOrNull(body);
        if (doc != null && TryGetString(doc.RootElement, "error", out var error))
        {
            if (error is "invalid_grant" or "unauthorized_client")
                throw new YouTubeAuthException(
                    "Your YouTube sign-in has expired or been revoked. Run 'claudefm login' to sign in again, or 'claudefm logout' to play without an account."
                );
            throw new YouTubeAuthException($"Could not refresh YouTube sign-in ({error}).");
        }

        if (!resp.IsSuccessStatusCode || doc == null)
            throw new YouTubeAuthException(
                $"Could not refresh YouTube sign-in (HTTP {(int)resp.StatusCode})."
            );

        var root = doc.RootElement;
        if (!TryGetString(root, "access_token", out var accessToken))
            throw new YouTubeAuthException("YouTube returned no access token when refreshing.");

        var refreshToken = TryGetString(root, "refresh_token", out var newRefresh)
            ? newRefresh
            : token.RefreshToken;
        var expiresIn = TryGetInt(root, "expires_in", out var exp) && exp > 0 ? exp : 3600;
        var tokenType = TryGetString(root, "token_type", out var tt) ? tt : token.TokenType;
        return new YouTubeToken(
            refreshToken,
            accessToken,
            clock.GetUtcNow().AddSeconds(expiresIn),
            tokenType
        );
    }

    /// <summary>
    /// Revokes a refresh token with Google. Returns true when Google revoked the token or reported
    /// it already invalid, and false on other HTTP error responses.
    /// </summary>
    public static async Task<bool> RevokeTokenAsync(
        HttpClient http,
        string refreshToken,
        CancellationToken ct
    )
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, RevokeUrl)
        {
            Content = new FormUrlEncodedContent([new("token", refreshToken)]),
        };
        using var resp = await http.SendAsync(req, ct);
        if (resp.IsSuccessStatusCode)
            return true;

        if (resp.StatusCode == HttpStatusCode.BadRequest)
        {
            var body = await resp.Content.ReadAsStringAsync(ct);
            using var doc = ParseJsonOrNull(body);
            if (
                doc != null
                && TryGetString(doc.RootElement, "error", out var error)
                && error == "invalid_token"
            )
                return true;
        }

        return false;
    }

    /// <summary>Fetches a live stream's HLS master playlist URL using the signed-in ANDROID_VR InnerTube client.</summary>
    public static async Task<string> GetHlsManifestUrlAsync(
        HttpClient http,
        string videoId,
        YouTubeToken token,
        Action<YouTubeToken>? onTokenUpdated,
        CancellationToken ct,
        TimeProvider? clock = null
    )
    {
        clock ??= TimeProvider.System;
        bool refreshed = false;
        if (token.IsExpired(clock.GetUtcNow()))
        {
            token = await RefreshTokenAsync(http, token, ct, clock);
            refreshed = true;
            onTokenUpdated?.Invoke(token);
        }

        var visitorData = await TryGetVisitorDataAsync(http, ct);
        using var first = await SendPlayerRequestAsync(http, videoId, token, visitorData, ct);
        var resp = first;
        HttpResponseMessage? retry = null;
        try
        {
            if (resp.StatusCode == HttpStatusCode.Unauthorized && !refreshed)
            {
                token = await RefreshTokenAsync(http, token, ct, clock);
                onTokenUpdated?.Invoke(token);
                retry = await SendPlayerRequestAsync(http, videoId, token, visitorData, ct);
                resp = retry;
            }

            if (resp.StatusCode == HttpStatusCode.Unauthorized)
                throw new YouTubeAuthException(
                    "Your YouTube sign-in was rejected. Run 'claudefm login' to sign in again, or 'claudefm logout' to play without an account."
                );

            var body = await resp.Content.ReadAsStringAsync(ct);
            if (!resp.IsSuccessStatusCode)
                throw new InvalidOperationException(
                    $"YouTube player request failed (HTTP {(int)resp.StatusCode})."
                );

            using var doc = ParseJsonOrNull(body)
                ?? throw new InvalidOperationException("YouTube returned an unreadable response.");
            var root = doc.RootElement;

            if (root.TryGetProperty("playabilityStatus", out var playability))
            {
                var status = TryGetString(playability, "status", out var s) ? s : "";
                if (!string.Equals(status, "OK", StringComparison.Ordinal))
                {
                    var reason = ExtractReason(playability) ?? status;
                    if (reason.Contains("not a bot", StringComparison.OrdinalIgnoreCase))
                        throw new BotCheckException(signedIn: true);
                    throw new InvalidOperationException(
                        $"Video '{videoId}' is not playable: {reason}"
                    );
                }
            }

            if (
                root.TryGetProperty("streamingData", out var streaming)
                && TryGetString(streaming, "hlsManifestUrl", out var hlsUrl)
            )
                return hlsUrl;

            throw new InvalidOperationException($"Video '{videoId}' is not a live stream.");
        }
        finally
        {
            retry?.Dispose();
        }
    }

    static async Task<HttpResponseMessage> SendPlayerRequestAsync(
        HttpClient http,
        string videoId,
        YouTubeToken token,
        string? visitorData,
        CancellationToken ct
    )
    {
        var client = new Dictionary<string, object?>
        {
            ["clientName"] = "ANDROID_VR",
            ["clientVersion"] = VrClientVersion,
            ["androidSdkVersion"] = 29,
            ["deviceMake"] = "Pico",
            ["deviceModel"] = "A8110",
            ["osName"] = "Android",
            ["osVersion"] = "10",
            ["hl"] = "en",
            ["gl"] = "US",
        };
        if (!string.IsNullOrWhiteSpace(visitorData))
            client["visitorData"] = visitorData;

        var payload = JsonSerializer.Serialize(
            new
            {
                videoId,
                contentCheckOk = true,
                racyCheckOk = true,
                context = new { client, user = new { lockedSafetyMode = false } },
            }
        );

        using var req = new HttpRequestMessage(HttpMethod.Post, PlayerUrl)
        {
            Content = new StringContent(payload, Encoding.UTF8, "application/json"),
        };
        req.Headers.TryAddWithoutValidation("User-Agent", VrUserAgent);
        req.Headers.Authorization = new AuthenticationHeaderValue(
            token.TokenType,
            token.AccessToken
        );
        if (!string.IsNullOrWhiteSpace(visitorData))
            req.Headers.TryAddWithoutValidation("X-Goog-Visitor-Id", visitorData);

        return await http.SendAsync(req, ct);
    }

    static async Task<string?> TryGetVisitorDataAsync(HttpClient http, CancellationToken ct)
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, VisitorDataUrl);
            req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            req.Headers.TryAddWithoutValidation("User-Agent", VisitorUserAgent);
            using var resp = await http.SendAsync(req, ct);
            if (!resp.IsSuccessStatusCode)
                return null;
            var raw = await resp.Content.ReadAsStringAsync(ct);
            if (raw.StartsWith(")]}'", StringComparison.Ordinal))
                raw = raw[4..];
            using var doc = ParseJsonOrNull(raw);
            if (doc == null)
                return null;
            var value = doc.RootElement[0][2][0][0][13].GetString();
            return string.IsNullOrWhiteSpace(value) ? null : value;
        }
        catch (Exception ex)
            when (ex
                    is HttpRequestException
                        or JsonException
                        or IndexOutOfRangeException
                        or InvalidOperationException
            )
        {
            return null;
        }
    }

    static string? ExtractReason(JsonElement playability)
    {
        if (TryGetString(playability, "reason", out var reason))
            return reason;
        if (
            playability.TryGetProperty("messages", out var messages)
            && messages.ValueKind == JsonValueKind.Array
        )
        {
            foreach (var msg in messages.EnumerateArray())
                if (
                    msg.ValueKind == JsonValueKind.String
                    && !string.IsNullOrWhiteSpace(msg.GetString())
                )
                    return msg.GetString();
        }
        return null;
    }

    static JsonDocument? ParseJsonOrNull(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;
        try
        {
            return JsonDocument.Parse(text);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    static bool TryGetString(JsonElement obj, string name, out string value)
    {
        if (
            obj.ValueKind == JsonValueKind.Object
            && obj.TryGetProperty(name, out var prop)
            && prop.ValueKind == JsonValueKind.String
            && !string.IsNullOrWhiteSpace(prop.GetString())
        )
        {
            value = prop.GetString()!;
            return true;
        }
        value = "";
        return false;
    }

    static bool TryGetInt(JsonElement obj, string name, out int value)
    {
        if (
            obj.ValueKind == JsonValueKind.Object
            && obj.TryGetProperty(name, out var prop)
            && prop.ValueKind == JsonValueKind.Number
            && prop.TryGetInt32(out value)
        )
            return true;
        value = 0;
        return false;
    }
}
