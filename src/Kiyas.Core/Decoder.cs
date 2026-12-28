using System.Runtime.InteropServices;
using FFmpeg.AutoGen;

namespace Kiyas.Core;

public enum HardwareMode { Off, D3D11 }

/// <summary>
/// Bir dosyanın görüntü akışını sırayla çözer. İş parçacığı güvenli değildir; her okuyucu kendi çözücüsünü açar.
/// Zamanlar dosyanın ilk karesine göredir, böylece MP4 ile MKV'nin farklı başlangıçları birbirine oturur.
/// </summary>
public sealed unsafe class Decoder : IDisposable
{
    private readonly string _path;
    private readonly int _threads;
    private AVFormatContext* _format;
    private AVCodecContext* _codec;
    private AVPacket* _packet;
    private AVFrame* _scratch;
    private AVBufferRef* _hardware;
    private AVCodecContext_get_format? _getFormat;
    private int _stream = -1;
    private AVRational _timeBase;
    private double _origin = double.NaN;
    private double _lastTime = double.NegativeInfinity;
    private bool _draining, _finished, _tileGridDone;
    private VideoFrame? _first;

    public Decoder(string path, HardwareMode hardware = HardwareMode.Off, int threads = 0)
    {
        Ff.Init();
        _path = path;
        _threads = threads;
        try
        {
            Open(hardware);
            _first = ReadRaw() ?? throw new MediaException("Dosyada çözülebilen görüntü bulunamadı");
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    public string Path => _path;
    public bool IsImage { get; private set; }
    public bool IsHardware { get; private set; }
    /// <summary>Ortalama kare süresi; resimde 0.</summary>
    public double FrameDuration { get; private set; }
    public double FrameRate => FrameDuration > 0 ? 1 / FrameDuration : 0;
    /// <summary>Kapsayıcının bildirdiği süre; kesin son, çözüm bitince belli olur.</summary>
    public double Duration { get; private set; }
    public double Origin => double.IsNaN(_origin) ? 0 : _origin;

    private void Open(HardwareMode hardware)
    {
        AVFormatContext* format = null;
        Ff.Check(ffmpeg.avformat_open_input(&format, _path, null, null), "Dosya açılamadı");
        _format = format;
        Ff.Check(ffmpeg.avformat_find_stream_info(_format, null), "Akış bilgisi okunamadı");

        AVCodec* codec = null;
        _stream = ffmpeg.av_find_best_stream(_format, AVMediaType.AVMEDIA_TYPE_VIDEO, -1, -1, &codec, 0);
        if (_stream == ffmpeg.AVERROR_DECODER_NOT_FOUND) throw new MediaException("Bu görüntü biçimi için çözücü yok");
        if (_stream < 0) throw new MediaException("Dosyada görüntü yok");

        var stream = _format->streams[_stream];
        _timeBase = stream->time_base;
        IsImage = MediaInfo.LooksLikeImage(_format, stream);

        var rate = stream->avg_frame_rate;
        if (rate.num <= 0 || rate.den <= 0) rate = stream->r_frame_rate;
        FrameDuration = IsImage ? 0 : rate is { num: > 0, den: > 0 } ? 1 / Ff.Q(rate) : 1 / 25.0;
        Duration = IsImage ? 0
            : stream->duration > 0 ? stream->duration * Ff.Q(_timeBase)
            : _format->duration > 0 ? _format->duration / (double)ffmpeg.AV_TIME_BASE : 0;

        for (var i = 0; i < _format->nb_streams; i++)
            if (i != _stream && !(IsImage && _format->nb_stream_groups > 0))
                _format->streams[i]->discard = AVDiscard.AVDISCARD_ALL;

        OpenCodec(codec, stream, hardware);
        _packet = ffmpeg.av_packet_alloc();
        _scratch = ffmpeg.av_frame_alloc();
    }

    private void OpenCodec(AVCodec* codec, AVStream* stream, HardwareMode hardware)
    {
        if (hardware == HardwareMode.D3D11 && !IsImage)
        {
            // libdav1d gibi yazılım çözücüleri donanıma kapalıdır; aynı kodeğin yerleşik çözücüsünü ara.
            var native = FindHardwareDecoder(stream->codecpar->codec_id);
            if (native != null && TryOpen(native, stream, true)) return;
        }

        if (!TryOpen(codec, stream, false)) throw new MediaException("Çözücü başlatılamadı");
    }

    /// <summary>AV_CODEC_HW_CONFIG_METHOD_HW_DEVICE_CTX</summary>
    private const int HwDeviceContext = 1;

    private static AVCodec* FindHardwareDecoder(AVCodecID id)
    {
        void* state = null;
        AVCodec* codec;
        while ((codec = ffmpeg.av_codec_iterate(&state)) != null)
        {
            if (codec->id != id || ffmpeg.av_codec_is_decoder(codec) == 0) continue;
            for (var i = 0; ; i++)
            {
                var config = ffmpeg.avcodec_get_hw_config(codec, i);
                if (config == null) break;
                if (config->device_type == AVHWDeviceType.AV_HWDEVICE_TYPE_D3D11VA &&
                    (config->methods & HwDeviceContext) != 0)
                    return codec;
            }
        }

        return null;
    }

    private bool TryOpen(AVCodec* codec, AVStream* stream, bool hardware)
    {
        var context = ffmpeg.avcodec_alloc_context3(codec);
        Ff.Check(ffmpeg.avcodec_parameters_to_context(context, stream->codecpar), "Kodek ayarı okunamadı");
        context->pkt_timebase = stream->time_base;
        context->thread_count = _threads;
        context->thread_type = IsImage ? ffmpeg.FF_THREAD_SLICE : ffmpeg.FF_THREAD_FRAME | ffmpeg.FF_THREAD_SLICE;

        if (hardware)
        {
            AVBufferRef* device = null;
            if (ffmpeg.av_hwdevice_ctx_create(&device, AVHWDeviceType.AV_HWDEVICE_TYPE_D3D11VA, null, null, 0) < 0)
            {
                ffmpeg.avcodec_free_context(&context);
                return false;
            }

            _hardware = device;
            context->hw_device_ctx = ffmpeg.av_buffer_ref(device);
            context->extra_hw_frames = 4;
            _getFormat = (_, formats) =>
            {
                for (var p = formats; *p != AVPixelFormat.AV_PIX_FMT_NONE; p++)
                    if (*p == AVPixelFormat.AV_PIX_FMT_D3D11) return *p;
                // Ekran kartı bu profili çözemiyor: aynı çözücü yazılımla sürsün.
                for (var p = formats; *p != AVPixelFormat.AV_PIX_FMT_NONE; p++)
                    if ((ffmpeg.av_pix_fmt_desc_get(*p)->flags & ffmpeg.AV_PIX_FMT_FLAG_HWACCEL) == 0) return *p;
                return AVPixelFormat.AV_PIX_FMT_NONE;
            };
            context->get_format = _getFormat;
        }

        if (ffmpeg.avcodec_open2(context, codec, null) < 0)
        {
            ffmpeg.avcodec_free_context(&context);
            return false;
        }

        _codec = context;
        return true;
    }

    /// <summary>Sıradaki kare; dosya bittiyse null. Dönen karenin bir başvurusu çağırana aittir.</summary>
    public VideoFrame? Next()
    {
        if (_first is { } first)
        {
            _first = null;
            return first;
        }

        return ReadRaw();
    }

    private VideoFrame? ReadRaw()
    {
        if (_finished) return null;
        if (IsImage && _format->nb_stream_groups > 0 && !_tileGridDone && TileGrid.Find(_format) is var grid && grid != null)
        {
            _tileGridDone = _finished = true;
            _origin = 0;
            return new VideoFrame(TileGrid.Compose(_format, grid), 0, 0);
        }

        while (true)
        {
            var received = ffmpeg.avcodec_receive_frame(_codec, _scratch);
            if (received == 0)
            {
                if ((_scratch->flags & ffmpeg.AV_FRAME_FLAG_CORRUPT) != 0 && !double.IsNaN(_origin))
                {
                    ffmpeg.av_frame_unref(_scratch);
                    continue;
                }

                var frame = Wrap();
                if (IsImage) _finished = true;
                return frame;
            }

            if (received == ffmpeg.AVERROR_EOF)
            {
                _finished = true;
                return null;
            }

            if (received != ffmpeg.AVERROR(ffmpeg.EAGAIN))
            {
                if (_draining) { _finished = true; return null; }
            }

            if (_draining) continue;
            var read = ffmpeg.av_read_frame(_format, _packet);
            if (read < 0)
            {
                // Dosya yarım kalmış olsa da eldeki kareler gösterilir.
                _draining = true;
                ffmpeg.avcodec_send_packet(_codec, null);
                continue;
            }

            if (_packet->stream_index == _stream) ffmpeg.avcodec_send_packet(_codec, _packet);
            ffmpeg.av_packet_unref(_packet);
        }
    }

    private VideoFrame Wrap()
    {
        var frame = ffmpeg.av_frame_alloc();
        if ((AVPixelFormat)_scratch->format == AVPixelFormat.AV_PIX_FMT_D3D11)
        {
            IsHardware = true;
            Ff.Check(ffmpeg.av_hwframe_transfer_data(frame, _scratch, 0), "Kare ekran kartından alınamadı");
            ffmpeg.av_frame_copy_props(frame, _scratch);
        }
        else
        {
            ffmpeg.av_frame_move_ref(frame, _scratch);
        }

        ffmpeg.av_frame_unref(_scratch);

        var stamp = frame->best_effort_timestamp != ffmpeg.AV_NOPTS_VALUE ? frame->best_effort_timestamp : frame->pts;
        double absolute = stamp != ffmpeg.AV_NOPTS_VALUE ? stamp * Ff.Q(_timeBase)
            : double.IsNaN(_origin) ? 0
            : _origin + (double.IsNegativeInfinity(_lastTime) ? 0 : _lastTime + FrameDuration);
        if (double.IsNaN(_origin)) _origin = absolute;
        var time = absolute - _origin;
        // Bozuk damgalı dosyalarda zaman geri gitmesin.
        if (time <= _lastTime) time = _lastTime + Math.Max(FrameDuration * 0.5, 1e-4);
        _lastTime = time;
        var duration = frame->duration > 0 ? frame->duration * Ff.Q(_timeBase) : FrameDuration;
        return new VideoFrame(Drawable(frame), time, duration);
    }

    /// <summary>Çizilebilir düzende olmayan kareyi (palet, alfa düzlemi, kayan nokta vb.) dönüştürür.</summary>
    internal static AVFrame* Drawable(AVFrame* frame)
    {
        var format = (AVPixelFormat)frame->format;
        var negative = frame->linesize[0] < 0;
        if (PixelLayout.Of(format) != null && !negative) return frame;
        var target = PixelLayout.Of(format) != null ? format : PixelLayout.Fallback(format);
        var converted = FrameTools.Convert(frame, target, frame->width, frame->height, SwsFlags.SWS_BICUBIC | SwsFlags.SWS_ACCURATE_RND | SwsFlags.SWS_FULL_CHR_H_INT);
        ffmpeg.av_frame_free(&frame);
        return converted;
    }

    /// <summary>
    /// Verilen andan önceki bir anahtar kareye gider. Dönen kare hedeften sonraysa (açık GOP, bozuk dizin)
    /// kendiliğinden daha geriden dener.
    /// </summary>
    public VideoFrame? SeekAndRead(double time)
    {
        if (IsImage)
        {
            if (_first != null) return Next();
            Reopen();
            return Next();
        }

        _first?.Release();
        _first = null;
        foreach (var back in (ReadOnlySpan<double>)[0, 1, 4, 12, 40, double.PositiveInfinity])
        {
            var target = time - back;
            if (target <= 0 || double.IsInfinity(back)) return Rewind();
            var stamp = (long)Math.Floor((target + _origin + FrameDuration * 0.25) / Ff.Q(_timeBase));
            if (ffmpeg.av_seek_frame(_format, _stream, stamp, ffmpeg.AVSEEK_FLAG_BACKWARD) < 0) continue;
            Flush();
            var frame = ReadRaw();
            if (frame == null) continue;
            if (frame.Time <= time + FrameDuration * 0.4) return frame;
            frame.Release();
        }

        return Rewind();
    }

    private VideoFrame? Rewind()
    {
        var start = _format->streams[_stream]->start_time;
        var stamp = start != ffmpeg.AV_NOPTS_VALUE ? start : 0;
        if (ffmpeg.avformat_seek_file(_format, _stream, long.MinValue, stamp, stamp, 0) >= 0 ||
            ffmpeg.av_seek_frame(_format, _stream, stamp, ffmpeg.AVSEEK_FLAG_BACKWARD) >= 0)
        {
            Flush();
            var frame = ReadRaw();
            if (frame != null && frame.Time < Math.Max(FrameDuration * 0.5, 1e-3)) return frame;
            frame?.Release();
        }

        Reopen();
        return ReadRaw();
    }

    private void Flush()
    {
        ffmpeg.avcodec_flush_buffers(_codec);
        _draining = _finished = false;
        _lastTime = double.NegativeInfinity;
    }

    private void Reopen()
    {
        var origin = _origin;
        var hardware = IsHardware ? HardwareMode.D3D11 : HardwareMode.Off;
        Close();
        _draining = _finished = _tileGridDone = false;
        _lastTime = double.NegativeInfinity;
        Open(hardware);
        _origin = origin;
    }

    private void Close()
    {
        fixed (AVCodecContext** c = &_codec) if (*c != null) ffmpeg.avcodec_free_context(c);
        fixed (AVFormatContext** f = &_format) if (*f != null) ffmpeg.avformat_close_input(f);
        fixed (AVPacket** p = &_packet) if (*p != null) ffmpeg.av_packet_free(p);
        fixed (AVFrame** s = &_scratch) if (*s != null) ffmpeg.av_frame_free(s);
        fixed (AVBufferRef** h = &_hardware) if (*h != null) ffmpeg.av_buffer_unref(h);
    }

    public void Dispose()
    {
        _first?.Release();
        _first = null;
        Close();
        GC.SuppressFinalize(this);
    }
}
