using System.Globalization;
using System.Text.RegularExpressions;
using YoutubeExplode;
using YoutubeExplode.Exceptions;
using YoutubeExplode.Videos;

namespace ClaudeFm;

public sealed record MediaUrls(string VideoUrl, string? AudioUrl);

/// <summary>
/// Thrown when YouTube refuses to return the stream without a sign-in to confirm the user is not a bot.
/// </summary>
public sealed class BotCheckException(bool signedIn = false)
    : Exception(
        signedIn
            ? "YouTube is still blocking requests from this network (\"Sign in to confirm you're not a bot\"). "
                + "Try again later, sign in with another account ('claudefm login'), or use another network."
            : "YouTube is blocking requests from this network for now (\"Sign in to confirm you're not a bot\"). "
                + "Run 'claudefm login' to sign in, or try again later or from another network."
    );

public static partial class StreamSource
{
    public const string DefaultVideoId = "tRsQsTMvPNg";

    const int AnonymousAttempts = 3;

    static readonly HttpClient Http = new();
    static readonly HttpClient ApiHttp = YouTubeAuth.CreateHttpClient();

    /// <summary>
    /// Resolves the input to the URLs to play. For a YouTube video id or URL it fetches the live stream's HLS master
    /// playlist, using the saved OAuth token when signed in and throwing <see cref="BotCheckException"/> when YouTube
    /// asks for a sign-in instead. That playlist, and any other input ending in .m3u8, is read as a master playlist:
    /// the video variant and the audio rendition are picked with <see cref="PickVariant"/>, and a playlist without
    /// variants is played as it is. Any other input, such as a local media file or a plain http URL, is passed through
    /// unchanged.
    /// </summary>
    public static async Task<MediaUrls> ResolveAsync(
        string input,
        int targetHeight,
        CancellationToken ct
    )
    {
        if (
            File.Exists(input)
            || !(IsYouTubeId(input) || input.Contains("youtube.com") || input.Contains("youtu.be"))
        )
        {
            if (!input.Split('?')[0].EndsWith(".m3u8", StringComparison.OrdinalIgnoreCase))
                return new MediaUrls(input, null);
            return await FromMasterAsync(input, targetHeight, ct);
        }

        var videoId = VideoId.Parse(input);
        var master = AuthStore.Load() is { } token
            ? await YouTubeAuth.GetHlsManifestUrlAsync(
                ApiHttp,
                videoId.Value,
                token,
                updated => AuthStore.Save(updated),
                ct
            )
            : await ResolveAnonymousAsync(videoId, ct);
        return await FromMasterAsync(master, targetHeight, ct);
    }

    static async Task<string> ResolveAnonymousAsync(VideoId videoId, CancellationToken ct)
    {
        for (int attempt = 1; ; attempt++)
        {
            // YoutubeExplode manages its own CookieContainer. SocketsHttpHandler's default
            // UseCookies=true duplicates Set-Cookie headers and pins a rejected visitor across retries.
            using var http = YouTubeAuth.CreateHttpClient();
            using var yt = new YoutubeClient(http);
            try
            {
                return await yt.Videos.Streams.GetHttpLiveStreamUrlAsync(videoId, ct);
            }
            catch (Exception e)
                when (e is VideoUnavailableException or VideoUnplayableException
                    && e.Message.Contains("not a bot", StringComparison.OrdinalIgnoreCase)
                )
            {
                if (attempt >= AnonymousAttempts)
                    throw new BotCheckException(signedIn: false);
                await Task.Delay(300, ct);
            }
        }
    }

    static async Task<MediaUrls> FromMasterAsync(
        string master,
        int targetHeight,
        CancellationToken ct
    )
    {
        var isFile = File.Exists(master);
        var text = isFile
            ? await File.ReadAllTextAsync(master, ct)
            : await Http.GetStringAsync(master, ct);
        var baseUri = isFile ? new Uri(Path.GetFullPath(master)) : new Uri(master);
        var (videoUrl, audioUrl) = PickVariant(text, baseUri, targetHeight);
        return new MediaUrls(Local(videoUrl) ?? master, Local(audioUrl));

        static string? Local(string? u) =>
            u != null && u.StartsWith("file://") ? new Uri(u).LocalPath : u;
    }

    static bool IsYouTubeId(string s) => YouTubeIdRegex().IsMatch(s);

    /// <summary>
    /// Picks the smallest video variant at least <paramref name="targetHeight"/> high (or the largest
    /// below it) and the audio rendition it refers to, if audio is delivered separately.
    /// </summary>
    public static (string? Video, string? Audio) PickVariant(
        string master,
        Uri baseUri,
        int targetHeight
    )
    {
        var lines = master.Split(
            '\n',
            StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries
        );
        var audioByGroup = new Dictionary<string, string>();
        var variants = new List<(int Height, long Bandwidth, string? AudioGroup, string Uri)>();

        for (int i = 0; i < lines.Length; i++)
        {
            var line = lines[i];
            if (line.StartsWith("#EXT-X-MEDIA:"))
            {
                var attrs = ParseAttributes(line["#EXT-X-MEDIA:".Length..]);
                if (
                    attrs.GetValueOrDefault("TYPE") == "AUDIO"
                    && attrs.TryGetValue("URI", out var uri)
                    && attrs.TryGetValue("GROUP-ID", out var group)
                    && (
                        !audioByGroup.ContainsKey(group)
                        || attrs.GetValueOrDefault("DEFAULT") == "YES"
                    )
                )
                    audioByGroup[group] = Absolute(baseUri, uri);
            }
            else if (
                line.StartsWith("#EXT-X-STREAM-INF:")
                && i + 1 < lines.Length
                && !lines[i + 1].StartsWith('#')
            )
            {
                var attrs = ParseAttributes(line["#EXT-X-STREAM-INF:".Length..]);
                int height = 0;
                if (attrs.TryGetValue("RESOLUTION", out var res) && res.Split('x') is [_, var h])
                    int.TryParse(h, NumberStyles.Integer, CultureInfo.InvariantCulture, out height);
                long.TryParse(
                    attrs.GetValueOrDefault("BANDWIDTH"),
                    NumberStyles.Integer,
                    CultureInfo.InvariantCulture,
                    out var bw
                );
                variants.Add(
                    (height, bw, attrs.GetValueOrDefault("AUDIO"), Absolute(baseUri, lines[i + 1]))
                );
            }
        }

        if (variants.Count == 0)
            return (null, null);

        var chosen = variants
            .Where(v => v.Height >= targetHeight)
            .OrderBy(v => v.Height)
            .ThenBy(v => v.Bandwidth)
            .FirstOrDefault();
        if (chosen.Uri is null)
            chosen = variants
                .OrderByDescending(v => v.Height)
                .ThenByDescending(v => v.Bandwidth)
                .First();

        string? audio = null;
        if (chosen.AudioGroup is { } g && audioByGroup.TryGetValue(g, out var a))
            audio = a;
        return (chosen.Uri, audio);
    }

    static string Absolute(Uri baseUri, string uri) => new Uri(baseUri, uri).ToString();

    static Dictionary<string, string> ParseAttributes(string s)
    {
        var result = new Dictionary<string, string>();
        foreach (var groups in AttributeRegex().Matches(s).Select(m => m.Groups))
            result[groups[1].Value] = groups[2].Value.Trim('"');
        return result;
    }

    [GeneratedRegex("""([A-Z0-9-]+)=("[^"]*"|[^,]*)""")]
    private static partial Regex AttributeRegex();

    [GeneratedRegex("^[A-Za-z0-9_-]{11}$")]
    private static partial Regex YouTubeIdRegex();
}
