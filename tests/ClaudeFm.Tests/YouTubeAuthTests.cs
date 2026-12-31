using System.Net;
using System.Text;
using System.Text.Json;

namespace ClaudeFm.Tests;

public sealed class YouTubeAuthTests
{
    sealed class FakeHandler(Func<HttpRequestMessage, HttpResponseMessage> respond)
        : HttpMessageHandler
    {
        public List<(
            HttpMethod Method,
            Uri Uri,
            string? Auth,
            string? VisitorId,
            string Body
        )> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken
        )
        {
            var body =
                request.Content != null
                    ? await request.Content.ReadAsStringAsync(cancellationToken)
                    : "";
            var visitorId = request.Headers.TryGetValues("X-Goog-Visitor-Id", out var vals)
                ? vals.FirstOrDefault()
                : null;
            Requests.Add(
                (
                    request.Method,
                    request.RequestUri!,
                    request.Headers.Authorization?.ToString(),
                    visitorId,
                    body
                )
            );
            return respond(request);
        }
    }

    sealed class InstantClock(DateTimeOffset start) : TimeProvider
    {
        DateTimeOffset _now = start;

        public List<TimeSpan> Delays { get; } = [];

        public override DateTimeOffset GetUtcNow() => _now;

        public override ITimer CreateTimer(
            TimerCallback callback,
            object? state,
            TimeSpan dueTime,
            TimeSpan period
        )
        {
            Delays.Add(dueTime);
            _now += dueTime;
            callback(state);
            return new NoopTimer();
        }

        sealed class NoopTimer : ITimer
        {
            public bool Change(TimeSpan dueTime, TimeSpan period) => true;

            public void Dispose() { }

            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }
    }

    static HttpResponseMessage JsonResponse(
        object body,
        HttpStatusCode status = HttpStatusCode.OK
    ) =>
        new(status)
        {
            Content = new StringContent(
                JsonSerializer.Serialize(body),
                Encoding.UTF8,
                "application/json"
            ),
        };

    [Fact]
    public void AuthStoreRoundTripsAndDeletes()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"claudefm-auth-{Guid.NewGuid():N}");
        var path = Path.Combine(dir, "auth.json");
        try
        {
            Assert.Null(AuthStore.Load(path));
            Assert.False(AuthStore.Delete(path));

            var expires = new DateTimeOffset(2026, 12, 31, 12, 0, 0, TimeSpan.Zero);
            var saved = new YouTubeToken("refresh-1", "access-1", expires, "Bearer");
            Assert.True(AuthStore.Save(saved, path));

            if (!OperatingSystem.IsWindows())
            {
                var mode = File.GetUnixFileMode(path);
                Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, mode);
            }

            var loaded = AuthStore.Load(path);
            Assert.Equal(saved, loaded);

            Assert.True(AuthStore.Delete(path));
            Assert.Null(AuthStore.Load(path));
            Assert.False(AuthStore.Delete(path));
        }
        finally
        {
            if (Directory.Exists(dir))
                Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void AuthStoreRejectsCorruptOrIncompleteFiles()
    {
        var path = Path.Combine(Path.GetTempPath(), $"claudefm-auth-{Guid.NewGuid():N}.json");
        try
        {
            File.WriteAllText(path, "{not json");
            Assert.Null(AuthStore.Load(path));

            File.WriteAllText(path, """{"refreshToken":"","accessToken":"a"}""");
            Assert.Null(AuthStore.Load(path));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void TokenExpiryIncludesSafetyMargin()
    {
        var expires = new DateTimeOffset(2026, 12, 31, 12, 0, 0, TimeSpan.Zero);
        var token = new YouTubeToken("r", "a", expires);

        Assert.False(token.IsExpired(expires.AddMinutes(-5)));
        Assert.True(token.IsExpired(expires.AddMinutes(-1)));
        Assert.True(new YouTubeToken("r", null, expires).IsExpired(expires.AddHours(-1)));
    }

    [Fact]
    public async Task RequestDeviceCodeParsesChallenge()
    {
        var handler = new FakeHandler(_ =>
            JsonResponse(
                new
                {
                    device_code = "dev-123",
                    user_code = "ABCD-EFGH",
                    verification_url = "https://www.google.com/device",
                    expires_in = 1800,
                    interval = 5,
                }
            )
        );
        using var http = new HttpClient(handler);

        var code = await YouTubeAuth.RequestDeviceCodeAsync(http, CancellationToken.None);

        Assert.Equal("dev-123", code.DeviceCode);
        Assert.Equal("ABCD-EFGH", code.UserCode);
        Assert.Equal("https://www.google.com/device", code.VerificationUrl);
        Assert.Equal(1800, code.ExpiresInSeconds);
        Assert.Equal(5, code.IntervalSeconds);
        Assert.Single(handler.Requests);
        Assert.Contains("PICO4", handler.Requests[0].Body);
    }

    [Fact]
    public async Task PollHandlesPendingSlowDownAndSuccess()
    {
        int calls = 0;
        var handler = new FakeHandler(_ =>
            (++calls) switch
            {
                1 => JsonResponse(
                    new { error = "authorization_pending" },
                    HttpStatusCode.PreconditionRequired
                ),
                2 => JsonResponse(new { error = "slow_down" }, HttpStatusCode.BadRequest),
                _ => JsonResponse(
                    new
                    {
                        access_token = "acc-99",
                        refresh_token = "ref-99",
                        expires_in = 3600,
                        token_type = "Bearer",
                    }
                ),
            }
        );
        using var http = new HttpClient(handler);
        var start = new DateTimeOffset(2026, 12, 31, 0, 0, 0, TimeSpan.Zero);
        var clock = new InstantClock(start);
        var challenge = new DeviceCodeResponse(
            "dev-1",
            "CODE",
            "https://www.google.com/device",
            600,
            5
        );

        var token = await YouTubeAuth.PollForTokenAsync(
            http,
            challenge,
            CancellationToken.None,
            clock
        );

        Assert.Equal("ref-99", token.RefreshToken);
        Assert.Equal("acc-99", token.AccessToken);
        Assert.Equal(
            [TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(10)],
            clock.Delays
        );
    }

    [Fact]
    public async Task PollThrowsOnAccessDenied()
    {
        var handler = new FakeHandler(_ =>
            JsonResponse(new { error = "access_denied" }, HttpStatusCode.BadRequest)
        );
        using var http = new HttpClient(handler);
        var clock = new InstantClock(DateTimeOffset.UtcNow);
        var challenge = new DeviceCodeResponse(
            "dev-1",
            "CODE",
            "https://www.google.com/device",
            600,
            5
        );

        var ex = await Assert.ThrowsAsync<YouTubeAuthException>(() =>
            YouTubeAuth.PollForTokenAsync(http, challenge, CancellationToken.None, clock)
        );
        Assert.Contains("cancelled", ex.Message);
    }

    [Fact]
    public async Task RefreshKeepsExistingRefreshTokenAndHandlesRevocation()
    {
        var handler = new FakeHandler(req =>
            req.Content!.ReadAsStringAsync().Result.Contains("good-ref")
                ? JsonResponse(
                    new
                    {
                        access_token = "new-acc",
                        expires_in = 1800,
                        token_type = "Bearer",
                    }
                )
                : JsonResponse(new { error = "invalid_grant" }, HttpStatusCode.BadRequest)
        );
        using var http = new HttpClient(handler);
        var now = new DateTimeOffset(2026, 12, 31, 1, 0, 0, TimeSpan.Zero);
        var clock = new InstantClock(now);

        var refreshed = await YouTubeAuth.RefreshTokenAsync(
            http,
            new YouTubeToken("good-ref", "old-acc", now.AddHours(-1)),
            CancellationToken.None,
            clock
        );
        Assert.Equal("good-ref", refreshed.RefreshToken);
        Assert.Equal("new-acc", refreshed.AccessToken);
        Assert.Equal(now.AddSeconds(1800), refreshed.ExpiresAt);

        var ex = await Assert.ThrowsAsync<YouTubeAuthException>(() =>
            YouTubeAuth.RefreshTokenAsync(
                http,
                new YouTubeToken("revoked-ref", "old-acc", now.AddHours(-1)),
                CancellationToken.None,
                clock
            )
        );
        Assert.Contains("claudefm login", ex.Message);
    }

    [Fact]
    public async Task GetHlsManifestRefreshesOn401AndReturnsUrl()
    {
        int playerCalls = 0;
        var handler = new FakeHandler(req =>
        {
            if (req.RequestUri!.AbsolutePath == "/sw.js_data")
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(
                        """)]}'[["yt.sw.adr",null,[[[0,1,2,3,4,5,6,7,8,9,10,11,12,"visitor-abc"]]]]]"""
                    ),
                };
            }
            if (req.RequestUri.AbsolutePath == "/o/oauth2/token")
                return JsonResponse(
                    new
                    {
                        access_token = "fresh-acc",
                        expires_in = 3600,
                        token_type = "Bearer",
                    }
                );

            playerCalls++;
            if (playerCalls == 1)
                return new HttpResponseMessage(HttpStatusCode.Unauthorized);

            return JsonResponse(
                new
                {
                    playabilityStatus = new { status = "OK" },
                    streamingData = new
                    {
                        hlsManifestUrl = "https://manifest.googlevideo.com/live/master.m3u8",
                    },
                }
            );
        });

        using var http = new HttpClient(handler);
        var now = new DateTimeOffset(2026, 12, 31, 1, 0, 0, TimeSpan.Zero);
        var clock = new InstantClock(now);
        YouTubeToken? updated = null;

        var url = await YouTubeAuth.GetHlsManifestUrlAsync(
            http,
            "tRsQsTMvPNg",
            new YouTubeToken("ref-1", "stale-acc", now.AddHours(1)),
            t => updated = t,
            CancellationToken.None,
            clock
        );

        Assert.Equal("https://manifest.googlevideo.com/live/master.m3u8", url);
        Assert.NotNull(updated);
        Assert.Equal("fresh-acc", updated!.AccessToken);

        var playerReqs = handler
            .Requests.Where(r => r.Uri.AbsolutePath.Contains("/player"))
            .ToList();
        Assert.Equal(2, playerReqs.Count);
        Assert.Equal("Bearer stale-acc", playerReqs[0].Auth);
        Assert.Equal("Bearer fresh-acc", playerReqs[1].Auth);
        Assert.Equal("visitor-abc", playerReqs[1].VisitorId);
        Assert.Contains("ANDROID_VR", playerReqs[1].Body);
    }

    [Fact]
    public async Task GetHlsManifestThrowsBotCheckWhenBlocked()
    {
        var handler = new FakeHandler(req =>
        {
            if (req.RequestUri!.AbsolutePath == "/sw.js_data")
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            return JsonResponse(
                new
                {
                    playabilityStatus = new
                    {
                        status = "LOGIN_REQUIRED",
                        reason = "Sign in to confirm you're not a bot",
                    },
                }
            );
        });
        using var http = new HttpClient(handler);
        var now = new DateTimeOffset(2026, 12, 31, 1, 0, 0, TimeSpan.Zero);
        var clock = new InstantClock(now);

        var ex = await Assert.ThrowsAsync<BotCheckException>(() =>
            YouTubeAuth.GetHlsManifestUrlAsync(
                http,
                "tRsQsTMvPNg",
                new YouTubeToken("ref-1", "acc-1", now.AddHours(1)),
                null,
                CancellationToken.None,
                clock
            )
        );
        Assert.Contains("still blocking", ex.Message);
    }

    [Fact]
    public async Task RevokeTokenHandlesSuccessInvalidTokenAndFailure()
    {
        int calls = 0;
        var handler = new FakeHandler(_ =>
            (++calls) switch
            {
                1 => new HttpResponseMessage(HttpStatusCode.OK),
                2 => JsonResponse(new { error = "invalid_token" }, HttpStatusCode.BadRequest),
                _ => new HttpResponseMessage(HttpStatusCode.InternalServerError),
            }
        );
        using var http = new HttpClient(handler);

        Assert.True(await YouTubeAuth.RevokeTokenAsync(http, "ref-1", CancellationToken.None));
        Assert.True(await YouTubeAuth.RevokeTokenAsync(http, "ref-2", CancellationToken.None));
        Assert.False(await YouTubeAuth.RevokeTokenAsync(http, "ref-3", CancellationToken.None));

        Assert.Equal(3, handler.Requests.Count);
        Assert.Equal("https://oauth2.googleapis.com/revoke", handler.Requests[0].Uri.ToString());
        Assert.Equal("token=ref-1", handler.Requests[0].Body);
    }

    [Fact]
    public void BotCheckMessageSuggestsLoginWhenSignedOut()
    {
        Assert.Contains("claudefm login", new BotCheckException(signedIn: false).Message);
    }
}
