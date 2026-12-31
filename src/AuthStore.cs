using System.Text.Json;

namespace ClaudeFm;

/// <summary>OAuth credentials saved by <c>claudefm login</c>.</summary>
public sealed record YouTubeToken(
    string RefreshToken,
    string? AccessToken,
    DateTimeOffset ExpiresAt,
    string TokenType = "Bearer"
)
{
    static readonly TimeSpan RefreshMargin = TimeSpan.FromMinutes(2);

    /// <summary>True when the access token is missing or close to expiring.</summary>
    public bool IsExpired(DateTimeOffset now) =>
        string.IsNullOrWhiteSpace(AccessToken) || now >= ExpiresAt - RefreshMargin;
}

public static class AuthStore
{
    static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
    };

    /// <summary>Default path where OAuth credentials are stored, or null when no config directory is available.</summary>
    public static string? DefaultPath { get; } =
        Folder() is { } folder ? Path.Combine(folder, "claudefm", "auth.json") : null;

    static string? Folder()
    {
        var folder = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        return string.IsNullOrEmpty(folder) ? null : folder;
    }

    /// <summary>Loads the saved YouTube OAuth token, or returns null when absent, unreadable, or invalid.</summary>
    public static YouTubeToken? Load(string? path = null)
    {
        var target = path ?? DefaultPath;
        if (target == null)
            return null;
        try
        {
            var token = JsonSerializer.Deserialize<YouTubeToken>(
                File.ReadAllText(target),
                JsonOptions
            );
            if (token == null || string.IsNullOrWhiteSpace(token.RefreshToken))
                return null;
            return string.IsNullOrWhiteSpace(token.TokenType)
                ? token with
                {
                    TokenType = "Bearer",
                }
                : token;
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>Saves the YouTube OAuth token with user-only permissions on Unix. Returns false when writing fails.</summary>
    public static bool Save(YouTubeToken token, string? path = null)
    {
        var target = path ?? DefaultPath;
        if (target == null)
            return false;
        try
        {
            var dir = Path.GetDirectoryName(target);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);

            var json = JsonSerializer.Serialize(token, JsonOptions);
            if (OperatingSystem.IsWindows())
            {
                File.WriteAllText(target, json);
            }
            else
            {
                var mode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
                using var stream = File.Open(
                    target,
                    new FileStreamOptions
                    {
                        Mode = FileMode.Create,
                        Access = FileAccess.Write,
                        Share = FileShare.None,
                        UnixCreateMode = mode,
                    }
                );
                using var writer = new StreamWriter(stream);
                writer.Write(json);
                File.SetUnixFileMode(target, mode);
            }
            return true;
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>Deletes the saved YouTube OAuth token. Returns true when a file was removed and false when none existed.</summary>
    public static bool Delete(string? path = null)
    {
        var target = path ?? DefaultPath;
        if (target == null || !File.Exists(target))
            return false;
        File.Delete(target);
        return true;
    }
}
