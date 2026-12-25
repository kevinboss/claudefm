using System.Runtime.InteropServices;
using FFmpeg.AutoGen;

namespace ClaudeFm;

static class FFmpegLoader
{
    static readonly string[] Libraries = ["avutil", "swresample", "swscale", "avcodec", "avformat"];

    /// <summary>Points FFmpeg.AutoGen at the FFmpeg libraries: the "ffmpeg" folder bundled with the app, otherwise the system libraries.</summary>
    public static void Init()
    {
        var bundled = FindBundledDir();
        if (bundled is not null)
        {
            ffmpeg.RootPath = bundled;
            foreach (var name in Libraries)
                NativeLibrary.Load(Path.Combine(bundled, FileName(name)));
        }
        else if (OperatingSystem.IsLinux())
        {
            ffmpeg.RootPath = new[]
            {
                "/usr/lib/x86_64-linux-gnu",
                "/usr/lib64",
                "/usr/lib",
            }.FirstOrDefault(d => File.Exists(Path.Combine(d, FileName("avcodec")))) ?? "/usr/lib";
        }

        ffmpeg.av_log_set_level(ffmpeg.AV_LOG_QUIET);
        ffmpeg.avformat_network_init();
    }

    static string? FindBundledDir()
    {
        var probe = FileName("avcodec");
        var adjacent = Path.Combine(AppContext.BaseDirectory, "ffmpeg");
        if (File.Exists(Path.Combine(adjacent, probe)))
            return adjacent;

        if (AppContext.GetData("NATIVE_DLL_SEARCH_DIRECTORIES") is string dirs)
        {
            foreach (
                var dir in dirs.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            )
            {
                var nested = Path.Combine(dir, "ffmpeg");
                if (File.Exists(Path.Combine(nested, probe)))
                    return nested;
                if (File.Exists(Path.Combine(dir, probe)))
                    return Path.TrimEndingDirectorySeparator(dir);
            }
        }

        return null;
    }

    static string FileName(string lib)
    {
        var version = ffmpeg.LibraryVersionMap[lib];
        return OperatingSystem.IsWindows() ? $"{lib}-{version}.dll" : $"lib{lib}.so.{version}";
    }

    public static string Version => ffmpeg.av_version_info();
}
