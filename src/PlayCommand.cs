using System.ComponentModel;
using Spectre.Console;
using Spectre.Console.Cli;

namespace ClaudeFm;

sealed class PlayCommand : AsyncCommand<PlayCommand.Settings>
{
    public sealed class Settings : CommandSettings
    {
        [CommandArgument(0, "[input]")]
        [Description(
            "YouTube video id or URL, a local file or an HLS playlist. Default: the Claude FM live stream"
        )]
        public string Input { get; init; } = StreamSource.DefaultVideoId;

        [CommandOption("--software-decoding")]
        [Description(
            "Decode the video on the CPU instead of the graphics chip's video decoder. Without this option, claudefm uses VA-API or NVDEC on Linux and D3D11VA, NVDEC or DXVA2 on Windows where one works, and the CPU otherwise"
        )]
        public bool SoftwareDecoding { get; init; }

        [CommandOption("--fps <N>")]
        [Description(
            "Frames per second to draw; the stream has 30. Fewer take less CPU and less bandwidth over SSH"
        )]
        [DefaultValue(15.0)]
        public double Fps { get; init; } = 15;

        [CommandOption("--stats <FILE>")]
        [Description("Write per-frame timing as CSV to FILE")]
        public string? Stats { get; init; }

        /// <summary>Checks that --fps is 1 to 60.</summary>
        public override ValidationResult Validate()
        {
            if (Fps is < 1 or > 60)
                return ValidationResult.Error("--fps must be between 1 and 60");
            return ValidationResult.Success();
        }
    }

    /// <summary>Runs the player with the parsed settings and returns its exit code.</summary>
    public override Task<int> ExecuteAsync(
        CommandContext context,
        Settings settings,
        CancellationToken cancellationToken
    ) => Player.RunAsync(settings.Input, settings.SoftwareDecoding, settings.Fps, settings.Stats);
}
