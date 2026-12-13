using System.Runtime.InteropServices;
using FFmpeg.AutoGen;

namespace ClaudeFm;

static class FFmpegLoader
{
    static readonly string[] Libraries = ["avutil", "swresample", "swscale", "avcodec", "avformat"];

    /// <summary>Points FFmpeg.AutoGen at the FFmpeg libraries: the "ffmpeg" folder bundled with the app, otherwise the system libraries.</summary>
    public static void Init()
    {
        var bundled = Path.Combine(AppContext.BaseDirectory, "ffmpeg");
        if (Directory.Exists(bundled))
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

    static string FileName(string lib)
    {
        var version = ffmpeg.LibraryVersionMap[lib];
        return OperatingSystem.IsWindows() ? $"{lib}-{version}.dll" : $"lib{lib}.so.{version}";
    }

    public static string Version => ffmpeg.av_version_info();
}
