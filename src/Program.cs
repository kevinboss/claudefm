using ClaudeFm;
using Spectre.Console.Cli;

if (args is ["-v" or "--version"])
{
    Console.WriteLine(Version());
    return 0;
}

var app = new CommandApp<PlayCommand>().WithDescription(
    "Plays the Claude FM live stream in the terminal, the video drawn as ASCII art.\nKeys: q quit, + and - volume, m mute, t keep on top, b border, z zen, d debug overlay."
);
app.Configure(config =>
{
    config.SetApplicationName("claudefm");
    config.AddCommand<TestCommand>("test").IsHidden();
    config.AddCommand<RecordCommand>("record").IsHidden();
    config.AddCommand<ZenCommand>("zen").IsHidden();
    config.UseStrictParsing();
    config.SetApplicationVersion(typeof(PlayCommand).Assembly.GetName().Version?.ToString() ?? "");
    config.AddExample("--fps", "10");
});
return await app.RunAsync(args);

static string Version()
{
    var version = typeof(PlayCommand).Assembly.GetName().Version;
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
