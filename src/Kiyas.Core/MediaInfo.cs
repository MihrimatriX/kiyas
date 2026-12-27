using System.Globalization;
using System.Text;
using FFmpeg.AutoGen;

namespace Kiyas.Core;

/// <summary>Dosyanın başlığından okunan, ekranda karşılaştırılan bilgiler.</summary>
public sealed record MediaInfo
{
    public required string Path { get; init; }
    public string Name => System.IO.Path.GetFileName(Path);
    public long FileSize { get; init; }
    public string Container { get; init; } = "";
    public bool IsImage { get; init; }
    public double Duration { get; init; }

    public string Codec { get; init; } = "";
    public string Profile { get; init; } = "";
    public string Level { get; init; } = "";
    public int Width { get; init; }
    public int Height { get; init; }
    public double SampleAspect { get; init; } = 1;
    public double FrameRate { get; init; }
    public string PixelFormat { get; init; } = "";
    public int BitDepth { get; init; }
    public string Chroma { get; init; } = "";
    public string Matrix { get; init; } = "";
    public string Primaries { get; init; } = "";
    public string Transfer { get; init; } = "";
    public string Range { get; init; } = "";
    public string Hdr { get; init; } = "";
    public string Scan { get; init; } = "";
    public string Encoder { get; init; } = "";
    /// <summary>x264/x265'in akışa yazdığı ayar satırı.</summary>
    public string EncoderSettings { get; init; } = "";
    public long VideoBitrate { get; init; }
    public long TotalBitrate { get; init; }

    public string AudioCodec { get; init; } = "";
    public int AudioChannels { get; init; }
    public string AudioLayout { get; init; } = "";
    public int AudioSampleRate { get; init; }
    public long AudioBitrate { get; init; }
    public int AudioTracks { get; init; }
    public int SubtitleTracks { get; init; }

    public bool HasAudio => AudioCodec.Length > 0;

    private static readonly HashSet<string> ImageCodecs =
        ["png", "mjpeg", "webp", "bmp", "tiff", "jpegxl", "jpeg2000", "exr", "dpx", "targa", "psd", "ppm", "pgm", "pam", "qoi", "hdr", "sgi", "gif"];

    internal static unsafe bool LooksLikeImage(AVFormatContext* format, AVStream* stream)
    {
        var demuxer = Ff.Text(format->iformat->name);
        var codec = ffmpeg.avcodec_get_name(stream->codecpar->codec_id);
        if (demuxer.Contains("image2") || demuxer.EndsWith("_pipe", StringComparison.Ordinal))
            return true;
        if (codec == "gif") return stream->nb_frames == 1;
        if (ImageCodecs.Contains(codec)) return stream->nb_frames <= 1 && stream->duration <= 1;
        // AVIF/HEIC: MP4 ailesinden bir kapsayıcı, tek kare.
        if (demuxer.Contains("mp4") && stream->codecpar->codec_id is AVCodecID.AV_CODEC_ID_AV1 or AVCodecID.AV_CODEC_ID_HEVC)
        {
            var brand = Ff.Tag(format->metadata, "major_brand") ?? "";
            return brand is "avif" or "heic" or "heix" or "mif1" or "msf1" && stream->nb_frames <= 1;
        }

        return false;
    }

    public static unsafe MediaInfo Read(string path)
    {
        Ff.Init();
        AVFormatContext* format = null;
        Ff.Check(ffmpeg.avformat_open_input(&format, path, null, null), "Dosya açılamadı");
        try
        {
            Ff.Check(ffmpeg.avformat_find_stream_info(format, null), "Akış bilgisi okunamadı");
            var v = ffmpeg.av_find_best_stream(format, AVMediaType.AVMEDIA_TYPE_VIDEO, -1, -1, null, 0);
            if (v < 0) throw new MediaException("Dosyada görüntü yok");
            var stream = format->streams[v];
            var par = stream->codecpar;
            var descriptor = ffmpeg.av_pix_fmt_desc_get((AVPixelFormat)par->format);
            var image = LooksLikeImage(format, stream);
            var size = new FileInfo(path).Length;
            var duration = image ? 0 : format->duration > 0 ? format->duration / (double)ffmpeg.AV_TIME_BASE : stream->duration * Ff.Q(stream->time_base);

            var info = new MediaInfo
            {
                Path = path,
                FileSize = size,
                Container = ContainerName(format, path),
                IsImage = image,
                Duration = duration,
                Codec = CodecName(par->codec_id),
                Profile = ffmpeg.avcodec_profile_name(par->codec_id, par->profile) ?? "",
                Level = LevelName(par),
                Width = par->width,
                Height = par->height,
                SampleAspect = SampleAspectOf(stream),
                FrameRate = image ? 0 : Ff.Q(stream->avg_frame_rate.num > 0 ? stream->avg_frame_rate : stream->r_frame_rate),
                PixelFormat = descriptor == null ? "" : Ff.Text(descriptor->name),
                BitDepth = descriptor == null ? 0 : descriptor->comp[0].depth,
                Chroma = descriptor == null ? "" : ChromaName(descriptor),
                Matrix = MatrixName(par->color_space),
                Primaries = PrimariesName(par->color_primaries),
                Transfer = TransferName(par->color_trc),
                Range = par->color_range switch { AVColorRange.AVCOL_RANGE_JPEG => "Tam", AVColorRange.AVCOL_RANGE_MPEG => "Sınırlı", _ => "" },
                Hdr = HdrName(par),
                Scan = image ? "" : par->field_order is AVFieldOrder.AV_FIELD_UNKNOWN or AVFieldOrder.AV_FIELD_PROGRESSIVE ? "Aşamalı" : "Geçmeli",
                Encoder = Ff.Tag(stream->metadata, "encoder") ?? Ff.Tag(format->metadata, "encoder") ?? "",
                VideoBitrate = par->bit_rate > 0 ? par->bit_rate : long.TryParse(Ff.Tag(stream->metadata, "BPS"), out var bps) ? bps : 0,
                TotalBitrate = duration > 0 ? (long)(size * 8 / duration) : 0,
            };

            info = info with { EncoderSettings = image ? "" : FindEncoderSettings(format, v) };

            int audio = 0, subtitles = 0;
            for (var i = 0; i < format->nb_streams; i++)
            {
                var type = format->streams[i]->codecpar->codec_type;
                if (type == AVMediaType.AVMEDIA_TYPE_AUDIO) audio++;
                if (type == AVMediaType.AVMEDIA_TYPE_SUBTITLE) subtitles++;
            }

            var a = ffmpeg.av_find_best_stream(format, AVMediaType.AVMEDIA_TYPE_AUDIO, -1, v, null, 0);
            if (a >= 0)
            {
                var ap = format->streams[a]->codecpar;
                var name = stackalloc byte[64];
                ffmpeg.av_channel_layout_describe(&ap->ch_layout, name, 64);
                info = info with
                {
                    AudioCodec = CodecName(ap->codec_id),
                    AudioChannels = ap->ch_layout.nb_channels,
                    AudioLayout = Ff.Text(name),
                    AudioSampleRate = ap->sample_rate,
                    AudioBitrate = ap->bit_rate > 0 ? ap->bit_rate : long.TryParse(Ff.Tag(format->streams[a]->metadata, "BPS"), out var abps) ? abps : 0,
                };
            }

            return info with { AudioTracks = audio, SubtitleTracks = subtitles };
        }
        finally
        {
            ffmpeg.avformat_close_input(&format);
        }
    }

    internal static unsafe double SampleAspectOf(AVStream* stream)
    {
        var sar = stream->sample_aspect_ratio.num > 0 ? stream->sample_aspect_ratio : stream->codecpar->sample_aspect_ratio;
        return sar is { num: > 0, den: > 0 } ? Ff.Q(sar) : 1;
    }

    private static unsafe string FindEncoderSettings(AVFormatContext* format, int stream)
    {
        // Ayar satırı ya kodek başlığında (extradata) ya da ilk karenin SEI bölümünde durur.
        var par = format->streams[stream]->codecpar;
        var found = Search(new ReadOnlySpan<byte>(par->extradata, par->extradata_size));
        if (found.Length > 0) return found;

        var packet = ffmpeg.av_packet_alloc();
        try
        {
            for (int video = 0, reads = 0; video < 3 && reads < 400 && ffmpeg.av_read_frame(format, packet) >= 0; reads++)
            {
                if (packet->stream_index == stream)
                {
                    video++;
                    found = Search(new ReadOnlySpan<byte>(packet->data, packet->size));
                }

                ffmpeg.av_packet_unref(packet);
                if (found.Length > 0) return found;
            }

            return "";
        }
        finally
        {
            ffmpeg.av_packet_free(&packet);
        }

        static string Search(ReadOnlySpan<byte> data)
        {
            if (data.Length > 1 << 18) data = data[..(1 << 18)];
            var at = data.IndexOf("x264 - core"u8);
            if (at < 0) at = data.IndexOf("x265 (build"u8);
            if (at < 0) return "";
            var rest = data[at..];
            var end = 0;
            while (end < rest.Length && rest[end] is >= 32 and < 127) end++;
            return Encoding.ASCII.GetString(rest[..end]);
        }
    }

    private static unsafe string ContainerName(AVFormatContext* format, string path)
    {
        var name = Ff.Text(format->iformat->name);
        var extension = System.IO.Path.GetExtension(path).TrimStart('.').ToUpperInvariant();
        if (name.Contains("image2") || name.EndsWith("_pipe", StringComparison.Ordinal)) return extension;
        if (name.StartsWith("matroska", StringComparison.Ordinal)) return extension == "WEBM" ? "WebM" : "MKV";
        if (name.StartsWith("mov", StringComparison.Ordinal)) return extension is "MOV" ? "QuickTime" : extension is "AVIF" or "HEIC" or "HEIF" ? extension : "MP4";
        return name switch { "mpegts" => "MPEG-TS", "avi" => "AVI", "gif" => "GIF", _ => extension.Length > 0 ? extension : name };
    }

    private static string CodecName(AVCodecID id) => ffmpeg.avcodec_get_name(id) switch
    {
        "h264" => "H.264", "hevc" => "HEVC (H.265)", "vvc" => "H.266 (VVC)", "av1" => "AV1", "vp9" => "VP9", "vp8" => "VP8",
        "mpeg2video" => "MPEG-2", "mpeg4" => "MPEG-4", "prores" => "ProRes", "dnxhd" => "DNxHD/HR", "ffv1" => "FFV1",
        "mjpeg" => "JPEG", "png" => "PNG", "webp" => "WebP", "jpegxl" => "JPEG XL", "gif" => "GIF",
        "aac" => "AAC", "ac3" => "AC-3", "eac3" => "E-AC-3", "opus" => "Opus", "vorbis" => "Vorbis", "flac" => "FLAC",
        "mp3" => "MP3", "dts" => "DTS", "truehd" => "TrueHD",
        var other when other.StartsWith("pcm_", StringComparison.Ordinal) => "PCM",
        var other => other.ToUpperInvariant(),
    };

    private static unsafe string LevelName(AVCodecParameters* par)
    {
        if (par->level <= 0) return "";
        return par->codec_id switch
        {
            AVCodecID.AV_CODEC_ID_H264 => (par->level / 10.0).ToString("0.0", CultureInfo.InvariantCulture),
            AVCodecID.AV_CODEC_ID_HEVC => (par->level / 30.0).ToString("0.0", CultureInfo.InvariantCulture),
            AVCodecID.AV_CODEC_ID_AV1 => $"{2 + (par->level >> 2)}.{par->level & 3}",
            _ => "",
        };
    }

    private static unsafe string ChromaName(AVPixFmtDescriptor* d)
    {
        if ((d->flags & (ffmpeg.AV_PIX_FMT_FLAG_RGB | ffmpeg.AV_PIX_FMT_FLAG_PAL)) != 0) return "RGB";
        if (d->nb_components < 3) return "Gri";
        return ((int)d->log2_chroma_w, (int)d->log2_chroma_h) switch
        {
            (0, 0) => "4:4:4", (1, 0) => "4:2:2", (1, 1) => "4:2:0", (2, 0) => "4:1:1", (0, 1) => "4:4:0", _ => "",
        };
    }

    private static string MatrixName(AVColorSpace s) => s switch
    {
        AVColorSpace.AVCOL_SPC_RGB => "RGB", AVColorSpace.AVCOL_SPC_BT709 => "BT.709",
        AVColorSpace.AVCOL_SPC_BT470BG or AVColorSpace.AVCOL_SPC_SMPTE170M => "BT.601",
        AVColorSpace.AVCOL_SPC_BT2020_NCL or AVColorSpace.AVCOL_SPC_BT2020_CL => "BT.2020",
        AVColorSpace.AVCOL_SPC_UNSPECIFIED => "", _ => s.ToString().Replace("AVCOL_SPC_", ""),
    };

    private static string PrimariesName(AVColorPrimaries p) => p switch
    {
        AVColorPrimaries.AVCOL_PRI_BT709 => "BT.709", AVColorPrimaries.AVCOL_PRI_BT2020 => "BT.2020",
        AVColorPrimaries.AVCOL_PRI_SMPTE432 => "Display P3", AVColorPrimaries.AVCOL_PRI_SMPTE431 => "DCI-P3",
        AVColorPrimaries.AVCOL_PRI_BT470BG or AVColorPrimaries.AVCOL_PRI_SMPTE170M => "BT.601",
        AVColorPrimaries.AVCOL_PRI_UNSPECIFIED => "", _ => p.ToString().Replace("AVCOL_PRI_", ""),
    };

    private static string TransferName(AVColorTransferCharacteristic t) => t switch
    {
        AVColorTransferCharacteristic.AVCOL_TRC_BT709 or AVColorTransferCharacteristic.AVCOL_TRC_BT2020_10 or AVColorTransferCharacteristic.AVCOL_TRC_BT2020_12 or AVColorTransferCharacteristic.AVCOL_TRC_SMPTE170M => "BT.709",
        AVColorTransferCharacteristic.AVCOL_TRC_SMPTE2084 => "PQ (HDR)", AVColorTransferCharacteristic.AVCOL_TRC_ARIB_STD_B67 => "HLG (HDR)",
        AVColorTransferCharacteristic.AVCOL_TRC_IEC61966_2_1 => "sRGB", AVColorTransferCharacteristic.AVCOL_TRC_LINEAR => "Doğrusal",
        AVColorTransferCharacteristic.AVCOL_TRC_UNSPECIFIED => "", _ => t.ToString().Replace("AVCOL_TRC_", ""),
    };

    private static unsafe string HdrName(AVCodecParameters* par)
    {
        for (var i = 0; i < par->nb_coded_side_data; i++)
            if (par->coded_side_data[i].type == AVPacketSideDataType.AV_PKT_DATA_DOVI_CONF) return "Dolby Vision";
        return par->color_trc switch
        {
            AVColorTransferCharacteristic.AVCOL_TRC_SMPTE2084 => "HDR10",
            AVColorTransferCharacteristic.AVCOL_TRC_ARIB_STD_B67 => "HLG",
            _ => "",
        };
    }
}
