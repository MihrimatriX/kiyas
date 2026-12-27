using FFmpeg.AutoGen;

namespace Kiyas.Core;

public readonly record struct PacketEntry(double Time, int Size, char Type, bool Key);

/// <summary>
/// Görüntü paketlerini çözmeden okur: kare boyutları, anahtar kareler, I/P/B dağılımı ve gerçek bit hızı buradan çıkar.
/// </summary>
public sealed unsafe class PacketScan
{
    private readonly string _path;
    private readonly double _origin;
    private readonly object _gate = new();
    private PacketEntry[] _snapshot = [];

    public PacketScan(string path, double origin)
    {
        _path = path;
        _origin = origin;
    }

    public bool Done { get; private set; }
    public double Progress { get; private set; }
    /// <summary>Zamana göre sıralı kareler; tarama sürerken de okunabilir.</summary>
    public PacketEntry[] Entries { get { lock (_gate) return _snapshot; } }
    public event Action? Updated;

    public Task Start(CancellationToken cancel) => Task.Factory.StartNew(() =>
    {
        var previous = Thread.CurrentThread.Priority;
        Thread.CurrentThread.Priority = ThreadPriority.BelowNormal;
        try { Run(cancel); }
        catch (MediaException) { }
        finally
        {
            Thread.CurrentThread.Priority = previous;
            Done = true;
            Updated?.Invoke();
        }
    }, cancel, TaskCreationOptions.LongRunning, TaskScheduler.Default);

    private void Run(CancellationToken cancel)
    {
        Ff.Init();
        AVFormatContext* format = null;
        Ff.Check(ffmpeg.avformat_open_input(&format, _path, null, null), "Dosya açılamadı");
        AVCodecContext* codec = null;
        AVCodecParserContext* parser = null;
        var packet = ffmpeg.av_packet_alloc();
        try
        {
            Ff.Check(ffmpeg.avformat_find_stream_info(format, null), "Akış bilgisi okunamadı");
            AVCodec* decoder = null;
            var index = ffmpeg.av_find_best_stream(format, AVMediaType.AVMEDIA_TYPE_VIDEO, -1, -1, &decoder, 0);
            if (index < 0) return;
            var stream = format->streams[index];
            for (var i = 0; i < format->nb_streams; i++)
                if (i != index) format->streams[i]->discard = AVDiscard.AVDISCARD_ALL;

            codec = ffmpeg.avcodec_alloc_context3(decoder);
            ffmpeg.avcodec_parameters_to_context(codec, stream->codecpar);
            parser = ffmpeg.av_parser_init((int)stream->codecpar->codec_id);
            if (parser != null) parser->flags |= ffmpeg.PARSER_FLAG_COMPLETE_FRAMES;

            var unit = Ff.Q(stream->time_base);
            var total = Math.Max(1, new FileInfo(_path).Length);
            var list = new List<PacketEntry>(4096);
            var clock = System.Diagnostics.Stopwatch.StartNew();

            while (!cancel.IsCancellationRequested && ffmpeg.av_read_frame(format, packet) >= 0)
            {
                if (packet->stream_index == index && packet->size > 0)
                {
                    var type = ' ';
                    if (parser != null)
                    {
                        byte* output = null;
                        int size = 0;
                        ffmpeg.av_parser_parse2(parser, codec, &output, &size, packet->data, packet->size, packet->pts, packet->dts, packet->pos);
                        type = (AVPictureType)parser->pict_type switch
                        {
                            AVPictureType.AV_PICTURE_TYPE_I or AVPictureType.AV_PICTURE_TYPE_SI => 'I',
                            AVPictureType.AV_PICTURE_TYPE_P or AVPictureType.AV_PICTURE_TYPE_SP => 'P',
                            AVPictureType.AV_PICTURE_TYPE_B or AVPictureType.AV_PICTURE_TYPE_BI => 'B',
                            _ => ' ',
                        };
                    }

                    var key = (packet->flags & ffmpeg.AV_PKT_FLAG_KEY) != 0;
                    var stamp = packet->pts != ffmpeg.AV_NOPTS_VALUE ? packet->pts : packet->dts;
                    var time = stamp != ffmpeg.AV_NOPTS_VALUE ? stamp * unit - _origin
                        : list.Count * (stream->avg_frame_rate.num > 0 ? 1 / Ff.Q(stream->avg_frame_rate) : 0.04);
                    list.Add(new PacketEntry(time, packet->size, key ? 'I' : type, key));
                }

                if (packet->pos > 0) Progress = Math.Min(1, packet->pos / (double)total);
                ffmpeg.av_packet_unref(packet);
                if (clock.ElapsedMilliseconds > 700)
                {
                    Publish(list);
                    clock.Restart();
                }
            }

            Publish(list);
            Progress = 1;
        }
        finally
        {
            if (parser != null) ffmpeg.av_parser_close(parser);
            if (codec != null) ffmpeg.avcodec_free_context(&codec);
            ffmpeg.av_packet_free(&packet);
            ffmpeg.avformat_close_input(&format);
        }
    }

    private void Publish(List<PacketEntry> list)
    {
        var sorted = list.ToArray();
        Array.Sort(sorted, static (a, b) => a.Time.CompareTo(b.Time));
        lock (_gate) _snapshot = sorted;
        Updated?.Invoke();
    }

    /// <summary>Verilen andan önceki (veya sonraki) anahtar karenin zamanı.</summary>
    public double? Keyframe(double time, int direction)
    {
        const double slack = 0.002;
        var entries = Entries;
        if (direction > 0)
        {
            foreach (var e in entries)
                if (e.Key && e.Time > time + slack) return e.Time;
            return null;
        }

        for (var i = entries.Length - 1; i >= 0; i--)
            if (entries[i].Key && entries[i].Time < time - slack) return Math.Max(0, entries[i].Time);
        return null;
    }

    public ScanSummary Summarize()
    {
        var entries = Entries;
        if (entries.Length == 0) return default;
        long bytes = 0;
        int i = 0, p = 0, b = 0, keys = 0, max = 0;
        foreach (var e in entries)
        {
            bytes += e.Size;
            max = Math.Max(max, e.Size);
            if (e.Key) keys++;
            switch (e.Type) { case 'I': i++; break; case 'P': p++; break; case 'B': b++; break; }
        }

        var span = entries[^1].Time - entries[0].Time;
        var duration = entries.Length > 1 ? span * entries.Length / (entries.Length - 1) : 0;
        return new ScanSummary(entries.Length, bytes, duration > 0 ? bytes * 8 / duration : 0, i, p, b, keys, max, keys > 0 ? entries.Length / (double)keys : 0);
    }

    /// <summary>Kayan pencereyle anlık bit hızı (bit/sn).</summary>
    public static (double[] Times, double[] Rates) Bitrate(PacketEntry[] entries, double window = 1)
    {
        var times = new double[entries.Length];
        var rates = new double[entries.Length];
        if (entries.Length == 0) return (times, rates);
        double end = entries[^1].Time + (entries.Length > 1 ? (entries[^1].Time - entries[0].Time) / (entries.Length - 1) : 0.04);
        long sum = 0;
        int lo = 0, hi = 0;
        for (var k = 0; k < entries.Length; k++)
        {
            var from = Math.Max(0, entries[k].Time - window / 2);
            var to = Math.Min(end, entries[k].Time + window / 2);
            while (hi < entries.Length && entries[hi].Time < to) sum += entries[hi++].Size;
            while (lo < hi && entries[lo].Time < from) sum -= entries[lo++].Size;
            times[k] = entries[k].Time;
            rates[k] = sum * 8 / Math.Max(to - from, 0.05);
        }

        return (times, rates);
    }
}

public readonly record struct ScanSummary(
    int Frames, long Bytes, double Bitrate, int I, int P, int B, int Keys, int LargestFrame, double AverageGop);
