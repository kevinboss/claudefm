using System.ComponentModel;
using FFmpeg.AutoGen;
using Spectre.Console.Cli;

namespace ClaudeFm;

sealed class RecordCommand : AsyncCommand<RecordCommand.Settings>
{
    public sealed class Settings : CommandSettings
    {
        [CommandArgument(0, "<file>")]
        [Description("MPEG-TS file to write")]
        public string File { get; init; } = "";

        [CommandOption("--seconds <N>")]
        [Description("Length of the recording")]
        [DefaultValue(20)]
        public int Seconds { get; init; } = 20;

        [CommandOption("--from-start")]
        [Description(
            "Start at the oldest segment the live playlist still holds instead of near the live edge"
        )]
        public bool FromStart { get; init; }

        [CommandOption("--input <INPUT>")]
        [Description("YouTube video id or URL. Default: the Claude FM live stream")]
        public string Input { get; init; } = StreamSource.DefaultVideoId;
    }

    /// <summary>
    /// Copies the video of the stream's 1080p variant, without audio and without re-encoding, from its next keyframe
    /// for the given number of seconds into an MPEG-TS file whose timestamps start at that keyframe. Returns 0 on success and 1 when the stream cannot be read.
    /// </summary>
    public override async Task<int> ExecuteAsync(
        CommandContext context,
        Settings settings,
        CancellationToken cancellationToken
    )
    {
        try
        {
            FFmpegLoader.Init();
            var urls = await StreamSource.ResolveAsync(settings.Input, 1080, cancellationToken);
            Copy(urls.VideoUrl, settings.File, settings.Seconds, settings.FromStart);
            return 0;
        }
        catch (Exception e)
        {
            await Console.Error.WriteLineAsync(
                $"Could not record: {e.Message}",
                CancellationToken.None
            );
            return 1;
        }
    }

    static unsafe void Copy(string url, string file, int seconds, bool fromStart)
    {
        AVFormatContext* input = null,
            output = null;
        AVPacket* pkt = ffmpeg.av_packet_alloc();
        try
        {
            AVDictionary* opts = null;
            ffmpeg.av_dict_set(&opts, "user_agent", "Mozilla/5.0", 0);
            ffmpeg.av_dict_set(&opts, "rw_timeout", "15000000", 0);
            if (fromStart)
                ffmpeg.av_dict_set(&opts, "live_start_index", "0", 0);
            int rc = ffmpeg.avformat_open_input(&input, url, null, &opts);
            ffmpeg.av_dict_free(&opts);
            Check(rc, "open stream");
            Check(ffmpeg.avformat_find_stream_info(input, null), "read stream info");
            int vi = ffmpeg.av_find_best_stream(
                input,
                AVMediaType.AVMEDIA_TYPE_VIDEO,
                -1,
                -1,
                null,
                0
            );
            Check(vi, "find video");

            Check(
                ffmpeg.avformat_alloc_output_context2(&output, null, "mpegts", file),
                "create output"
            );
            var stream = ffmpeg.avformat_new_stream(output, null);
            Check(
                ffmpeg.avcodec_parameters_copy(stream->codecpar, input->streams[vi]->codecpar),
                "copy parameters"
            );
            stream->codecpar->codec_tag = 0;
            Check(ffmpeg.avio_open(&output->pb, file, ffmpeg.AVIO_FLAG_WRITE), "open file");
            Check(ffmpeg.avformat_write_header(output, null), "write header");

            var from = input->streams[vi]->time_base;
            long start = ffmpeg.AV_NOPTS_VALUE,
                limit = (long)(seconds / ffmpeg.av_q2d(from));
            while (ffmpeg.av_read_frame(input, pkt) >= 0)
            {
                if (pkt->stream_index != vi || pkt->pts == ffmpeg.AV_NOPTS_VALUE)
                {
                    ffmpeg.av_packet_unref(pkt);
                    continue;
                }
                if (start == ffmpeg.AV_NOPTS_VALUE)
                {
                    if ((pkt->flags & ffmpeg.AV_PKT_FLAG_KEY) == 0)
                    {
                        ffmpeg.av_packet_unref(pkt);
                        continue;
                    }
                    start = pkt->pts;
                }
                if (pkt->pts - start >= limit)
                {
                    ffmpeg.av_packet_unref(pkt);
                    break;
                }
                pkt->stream_index = 0;
                pkt->pts -= start;
                if (pkt->dts != ffmpeg.AV_NOPTS_VALUE)
                    pkt->dts -= start;
                ffmpeg.av_packet_rescale_ts(pkt, from, stream->time_base);
                Check(ffmpeg.av_interleaved_write_frame(output, pkt), "write");
            }
            Check(ffmpeg.av_write_trailer(output), "write trailer");
        }
        finally
        {
            ffmpeg.av_packet_free(&pkt);
            if (output != null)
            {
                if (output->pb != null)
                    ffmpeg.avio_closep(&output->pb);
                ffmpeg.avformat_free_context(output);
            }
            if (input != null)
                ffmpeg.avformat_close_input(&input);
        }
    }

    static void Check(int rc, string what)
    {
        if (rc < 0)
            throw new InvalidOperationException($"{what} failed ({rc})");
    }
}
