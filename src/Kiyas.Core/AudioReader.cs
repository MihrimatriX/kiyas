using FFmpeg.AutoGen;

namespace Kiyas.Core;

/// <summary>Bir dosyanın sesini 48 kHz, iki kanal, 16 bit olarak sırayla verir. Zamanlar görüntünün ilk karesine göredir.</summary>
public sealed unsafe class AudioReader : IDisposable
{
    public const int Rate = 48000;
    private readonly double _origin;
    private AVFormatContext* _format;
    private AVCodecContext* _codec;
    private SwrContext* _swr;
    private AVPacket* _packet;
    private AVFrame* _frame;
    private int _stream = -1;
    private short[] _left = [];
    private int _leftAt, _leftCount;
    private bool _finished;
    private (int Format, int Rate, int Channels, ulong Mask) _input;

    /// <param name="origin">Dosyadaki ilk görüntü karesinin zamanı (FrameSource.Origin).</param>
    public AudioReader(string path, double origin)
    {
        Ff.Init();
        _origin = origin;
        try
        {
            AVFormatContext* format = null;
            Ff.Check(ffmpeg.avformat_open_input(&format, path, null, null), "Dosya açılamadı");
            _format = format;
            Ff.Check(ffmpeg.avformat_find_stream_info(_format, null), "Akış bilgisi okunamadı");
            AVCodec* codec = null;
            _stream = ffmpeg.av_find_best_stream(_format, AVMediaType.AVMEDIA_TYPE_AUDIO, -1, -1, &codec, 0);
            if (_stream < 0) throw new MediaException("Dosyada çözülebilen ses yok");
            for (var i = 0; i < _format->nb_streams; i++)
                if (i != _stream) _format->streams[i]->discard = AVDiscard.AVDISCARD_ALL;
            _codec = ffmpeg.avcodec_alloc_context3(codec);
            Ff.Check(ffmpeg.avcodec_parameters_to_context(_codec, _format->streams[_stream]->codecpar), "Ses ayarı okunamadı");
            _codec->pkt_timebase = _format->streams[_stream]->time_base;
            Ff.Check(ffmpeg.avcodec_open2(_codec, codec, null), "Ses çözücüsü başlatılamadı");
            _packet = ffmpeg.av_packet_alloc();
            _frame = ffmpeg.av_frame_alloc();
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    /// <summary>Verilecek ilk örneğin zamanı.</summary>
    public double Time { get; private set; }

    public void Seek(double time)
    {
        _leftCount = _leftAt = 0;
        _finished = false;
        if (_swr != null) { fixed (SwrContext** s = &_swr) ffmpeg.swr_free(s); }
        var target = (long)((Math.Max(0, time) + _origin) * ffmpeg.AV_TIME_BASE);
        if (ffmpeg.avformat_seek_file(_format, -1, long.MinValue, target, target, 0) < 0) ffmpeg.avformat_seek_file(_format, -1, long.MinValue, 0, long.MaxValue, 0);
        ffmpeg.avcodec_flush_buffers(_codec);
        Time = double.NegativeInfinity;
        if (!Fill()) Time = time;
        else SkipTo(time);
    }

    /// <summary>Verilen ana kadarki sesi atar. Ses daha geç başlıyorsa Time o başlangıçta kalır.</summary>
    public void SkipTo(double time)
    {
        while (_leftCount > 0 || Fill())
        {
            var skip = (int)Math.Round((time - Time) * Rate);
            if (skip <= 0) return;
            var n = Math.Min(skip, _leftCount);
            _leftAt += n * 2;
            _leftCount -= n;
            Time += n / (double)Rate;
        }

        Time = time;
    }

    /// <summary>Tamponu doldurur; dönen değer çift kanallı örnek sayısı, dosya bittiyse 0.</summary>
    public int Read(Span<short> stereo)
    {
        var want = stereo.Length / 2;
        var done = 0;
        while (done < want)
        {
            if (_leftCount == 0 && !Fill()) break;
            var n = Math.Min(want - done, _leftCount);
            _left.AsSpan(_leftAt, n * 2).CopyTo(stereo[(done * 2)..]);
            _leftAt += n * 2;
            _leftCount -= n;
            done += n;
            Time += n / (double)Rate;
        }

        return done;
    }

    private bool Fill()
    {
        while (!_finished)
        {
            var got = ffmpeg.avcodec_receive_frame(_codec, _frame);
            if (got >= 0)
            {
                var ok = Convert();
                ffmpeg.av_frame_unref(_frame);
                if (ok) return true;
                continue;
            }

            if (got == ffmpeg.AVERROR_EOF) { _finished = true; return false; }
            if (ffmpeg.av_read_frame(_format, _packet) < 0) { ffmpeg.avcodec_send_packet(_codec, null); continue; }
            if (_packet->stream_index == _stream) ffmpeg.avcodec_send_packet(_codec, _packet);
            ffmpeg.av_packet_unref(_packet);
        }

        return false;
    }

    private bool Convert()
    {
        // Yayın kayıtlarında ses 5.1 ile stereo arasında geçebilir; eski ayarla çevirmek olmayan kanalları okur.
        var input = (_frame->format, _frame->sample_rate, _frame->ch_layout.nb_channels, _frame->ch_layout.u.mask);
        if (_swr != null && input != _input) { fixed (SwrContext** s = &_swr) ffmpeg.swr_free(s); }
        if (_swr == null)
        {
            _input = input;
            AVChannelLayout stereo;
            ffmpeg.av_channel_layout_default(&stereo, 2);
            SwrContext* swr = null;
            Ff.Check(ffmpeg.swr_alloc_set_opts2(&swr, &stereo, AVSampleFormat.AV_SAMPLE_FMT_S16, Rate, &_frame->ch_layout, (AVSampleFormat)_frame->format, _frame->sample_rate, 0, null), "Ses dönüştürülemiyor");
            _swr = swr;
            Ff.Check(ffmpeg.swr_init(_swr), "Ses dönüştürülemiyor");
        }

        if (double.IsNegativeInfinity(Time))
            Time = _frame->best_effort_timestamp == ffmpeg.AV_NOPTS_VALUE ? 0 : _frame->best_effort_timestamp * Ff.Q(_format->streams[_stream]->time_base) - _origin;
        var room = ffmpeg.swr_get_out_samples(_swr, _frame->nb_samples);
        if (_left.Length < room * 2) _left = new short[room * 2];
        int count;
        fixed (short* p = _left)
        {
            var target = (byte*)p;
            count = ffmpeg.swr_convert(_swr, &target, room, _frame->extended_data, _frame->nb_samples);
        }

        if (count <= 0) return false;
        _leftAt = 0;
        _leftCount = count;
        return true;
    }

    public void Dispose()
    {
        fixed (SwrContext** s = &_swr) if (*s != null) ffmpeg.swr_free(s);
        fixed (AVFrame** f = &_frame) if (*f != null) ffmpeg.av_frame_free(f);
        fixed (AVPacket** p = &_packet) if (*p != null) ffmpeg.av_packet_free(p);
        fixed (AVCodecContext** c = &_codec) if (*c != null) ffmpeg.avcodec_free_context(c);
        fixed (AVFormatContext** f = &_format) if (*f != null) ffmpeg.avformat_close_input(f);
    }
}
