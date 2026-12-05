using ClaudeFm;

if (args is ["-v" or "--version"])
{
    Console.WriteLine(Version());
    return 0;
}

await Console.Error.WriteLineAsync("Usage: claudefm --version");
return 1;

static string Version()
{
    var version = typeof(FFmpegLoader).Assembly.GetName().Version;
    try
    {
        FFmpegLoader.Init();
        return $"{version}, FFmpeg {FFmpegLoader.Version} from {FFmpeg.AutoGen.ffmpeg.RootPath}";
    }
    catch (Exception e)
    {
        return $"{version}, FFmpeg not loaded: {e.Message}";
    }
}
