using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using FFmpeg.AutoGen;

namespace Kiyas.Core;

/// <param name="Offset">B'nin A'ya göre kaydırması (saniye).</param>
/// <param name="Model">"auto", "vmaf_v0.6.1", "vmaf_v0.6.1neg", "vmaf_4k_v0.6.1", "vmaf_4k_v0.6.1neg"</param>
/// <param name="Step">VMAF her kaç karede bir hesaplansın.</param>
public sealed record MeasureOptions(double Offset, FitMode Fit, bool Vmaf, string Model, int Step, double From, double To, string Letter = "B");

/// <summary>Bir karenin puanları; Vmaf hesaplanmadıysa NaN.</summary>
public readonly record struct FrameScore(double Time, double Mse, double Psnr, double Ssim, double Vmaf);

/// <summary>Bir ölçütün bütün kareler üzerindeki özeti.</summary>
public sealed record MetricSummary(double Mean, double Harmonic, double Low1, double Min, double MinTime, int Count);

public sealed record MeasureResult(FrameScore[] Frames, MetricSummary? Vmaf, MetricSummary Psnr, MetricSummary Ssim, string? Model, List<string> Notes, double Seconds, bool Complete);

/// <summary>Bir A-B çiftini kare kare ölçer: PSNR ve SSIM her karede, VMAF istenen aralıkla.</summary>
public sealed class Measurement(MediaSide a, MediaSide b, MeasureOptions options)
{
    private readonly object _gate = new();
    private readonly List<FrameScore> _frames = [];

    public double Progress { get; private set; }
    /// <summary>Saniyede işlenen kare.</summary>
    public double Speed { get; private set; }
    public int Count { get { lock (_gate) return _frames.Count; } }
    public FrameScore[] Snapshot() { lock (_gate) return [.. _frames]; }

    public static bool HasVmaf => Ff.HasFilter("libvmaf");

    public Task<MeasureResult> Start(CancellationToken cancel) => Task.Factory.StartNew(() => Run(cancel), CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);

    private MeasureResult Run(CancellationToken cancel)
    {
        Ff.Init();
        var clock = System.Diagnostics.Stopwatch.StartNew();
        Thread.CurrentThread.Priority = ThreadPriority.BelowNormal;
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        using var decoderA = new Decoder(a.Path);
        using var decoderB = new Decoder(b.Path);
        using var queueA = new BlockingCollection<VideoFrame>(6);
        using var queueB = new BlockingCollection<VideoFrame>(6);
        var tolerance = Math.Max(decoderA.FrameDuration, 1e-3) * 0.4;
        // Kaydırma B'yi A'nın başından öncesine atıyorsa ölçüm ortak ilk andan başlar.
        var from = Math.Max(options.From, -options.Offset);
        var to = options.To > 0 ? options.To : double.PositiveInfinity;
        var pumpA = Pump(decoderA, queueA, from, tolerance, stop.Token);
        var pumpB = Pump(decoderB, queueB, from + options.Offset, Math.Max(decoderB.FrameDuration, 1e-3) * 0.4, stop.Token);

        FilterGraph? graph = null;
        Pairing? pairing = null;
        VideoFrame? currentB = null, nextB = null;
        var times = new List<double>();
        var log = options.Vmaf ? $"vmaf-{Guid.NewGuid():N}.json" : null;
        string? model = null;
        var cancelled = false;
        try
        {
            var span = Math.Max(1e-3, Math.Min(to, decoderA.Duration) - from);
            var endedB = false;
            foreach (var frameA in queueA.GetConsumingEnumerable(CancellationToken.None))
            {
                try
                {
                    if (cancel.IsCancellationRequested) { cancelled = true; break; }
                    if (frameA.Time >= to - tolerance) break;
                    var want = frameA.Time + options.Offset + tolerance;
                    while (!endedB && (nextB == null || nextB.Time <= want))
                    {
                        if (nextB != null) { currentB?.Release(); currentB = nextB; nextB = null; }
                        if (!queueB.TryTake(out nextB, Timeout.Infinite)) endedB = true;
                    }

                    if (currentB == null) continue;
                    // B bittiyse A'nın kalanı ölçülmez; son kareyi tekrarlayıp puanı düşürmek yanıltır.
                    if (endedB && nextB == null && want > currentB.Time + Math.Max(currentB.Duration, decoderB.FrameDuration) * 1.45) break;

                    if (graph == null)
                    {
                        pairing = Pairing.Of(frameA, a, currentB, b, options.Fit, false, options.Letter);
                        AddNotes(pairing, frameA, decoderA, decoderB);
                        var chain = $"[bb]{pairing.FilterB}[d0];[aa]{pairing.FilterA}";
                        if (options.Vmaf)
                        {
                            model = options.Model == "auto" ? pairing.Height >= 1800 || pairing.Width >= 3200 ? "vmaf_4k_v0.6.1" : "vmaf_v0.6.1" : options.Model;
                            chain += $",split=3[r1][r2][r3];[d0][r1]psnr[d1];[d1][r2]ssim[d2];[d2][r3]libvmaf=log_fmt=json:log_path={log}:n_threads={Math.Max(1, Environment.ProcessorCount - 1)}:n_subsample={Math.Max(1, options.Step)}:model='version={model}'[out]";
                        }
                        else chain += ",split=2[r1][r2];[d0][r1]psnr[d1];[d1][r2]ssim[out]";

                        graph = new FilterGraph(chain, [("aa", frameA), ("bb", currentB)], ["out"]);
                    }

                    graph.Push("aa", frameA, times.Count);
                    graph.Push("bb", currentB, times.Count);
                    times.Add(frameA.Time);
                    Drain(graph, times);
                    Progress = Math.Clamp((frameA.Time - from) / span, 0, 1);
                    Speed = times.Count / Math.Max(0.01, clock.Elapsed.TotalSeconds);
                }
                finally
                {
                    frameA.Release();
                }
            }

            cancelled |= cancel.IsCancellationRequested;
            if (graph == null || pairing == null) throw cancelled ? new OperationCanceledException() : new MediaException("İki dosyanın ortak bir anı yok; kaydırmayı ve aralığı kontrol et");
            graph.End();
            Drain(graph, times);
            graph.Dispose();
            graph = null;
            var frames = Snapshot();
            if (log != null) ReadVmaf(log, frames, options.Step);
            return new MeasureResult(frames, options.Vmaf ? Summary(frames, f => f.Vmaf, true) : null, SummaryPsnr(frames, pairing.Depth), Summary(frames, f => f.Ssim, false),
                model, pairing.Notes, clock.Elapsed.TotalSeconds, !cancelled);
        }
        finally
        {
            graph?.Dispose();
            stop.Cancel();
            currentB?.Release();
            nextB?.Release();
            foreach (var queue in (BlockingCollection<VideoFrame>[])[queueA, queueB])
                foreach (var left in queue.GetConsumingEnumerable(CancellationToken.None)) left.Release();
            Task.WaitAll(pumpA, pumpB);
            if (log != null) try { File.Delete(log); } catch (IOException) { }
        }
    }

    private static Task Pump(Decoder decoder, BlockingCollection<VideoFrame> queue, double from, double tolerance, CancellationToken stop) => Task.Factory.StartNew(() =>
    {
        try
        {
            VideoFrame? held = null;
            var frame = from > tolerance ? decoder.SeekAndRead(from) : decoder.Next();
            while (frame != null && !stop.IsCancellationRequested)
            {
                // Aralık başından önceki kareler atılır, ama o anda ekranda olan son kare tutulur.
                if (frame.Time < from - tolerance)
                {
                    held?.Release();
                    held = frame;
                }
                else
                {
                    if (held != null)
                    {
                        if (frame.Time > from + tolerance) Give(queue, held, stop);
                        else held.Release();
                        held = null;
                    }

                    Give(queue, frame, stop);
                }

                frame = decoder.Next();
            }

            frame?.Release();
            held?.Release();
        }
        catch (MediaException) { }
        finally { queue.CompleteAdding(); }
    }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);

    private static void Give(BlockingCollection<VideoFrame> queue, VideoFrame frame, CancellationToken stop)
    {
        try { queue.Add(frame, stop); }
        catch (OperationCanceledException) { frame.Release(); }
    }

    private void AddNotes(Pairing pairing, VideoFrame frame, Decoder one, Decoder two)
    {
        if (Math.Abs(one.FrameRate / two.FrameRate - 1) > 0.001)
            pairing.Notes.Add($"Kare hızları farklı: A'nın her karesi, {options.Letter} dosyasında o anda ekranda olan kareyle ölçüldü.");
        unsafe
        {
            if (options.Vmaf && ColorInfo.Of(frame.Ptr).IsHdr) pairing.Notes.Add("VMAF modelleri SDR için eğitildi: HDR'da puanı yalnız aynı kaynağın kodlamalarını sıralamak için kullan.");
        }
    }

    private void Drain(FilterGraph graph, List<double> times)
    {
        while (graph.Pull("out") is { } frame)
        {
            var index = (int)frame.Time;
            double mse = Meta(frame, "lavfi.psnr.mse_avg"), psnr = Meta(frame, "lavfi.psnr.psnr_avg"), ssim = Meta(frame, "lavfi.ssim.All");
            frame.Release();
            lock (_gate) _frames.Add(new FrameScore(times[Math.Min(index, times.Count - 1)], mse, psnr, ssim, double.NaN));
        }
    }

    internal static unsafe double Meta(VideoFrame frame, string key)
    {
        var text = Ff.Tag(frame.Ptr->metadata, key);
        if (text == null) return double.NaN;
        return text.StartsWith("inf", StringComparison.Ordinal) ? double.PositiveInfinity : double.Parse(text, CultureInfo.InvariantCulture);
    }

    private static void ReadVmaf(string log, FrameScore[] frames, int step)
    {
        if (!File.Exists(log)) throw new MediaException("VMAF sonucu yazılamadı");
        using var json = JsonDocument.Parse(File.ReadAllBytes(log));
        foreach (var entry in json.RootElement.GetProperty("frames").EnumerateArray())
        {
            var index = entry.GetProperty("frameNum").GetInt32();
            if (index >= 0 && index < frames.Length && index % Math.Max(1, step) == 0 && entry.GetProperty("metrics").TryGetProperty("vmaf", out var value))
                frames[index] = frames[index] with { Vmaf = value.GetDouble() };
        }
    }

    private static MetricSummary SummaryPsnr(FrameScore[] frames, int depth)
    {
        // FFmpeg gibi: önce ortalama hata, sonra tek bir PSNR. Kare PSNR'larının ortalaması iyi kareleri kayırır.
        var one = Summary(frames, f => f.Psnr, false);
        var mse = frames.Length == 0 ? 0 : frames.Average(f => f.Mse);
        var peak = (1 << depth) - 1.0;
        return one with { Mean = mse <= 0 ? double.PositiveInfinity : 10 * Math.Log10(peak * peak / mse) };
    }

    private static MetricSummary Summary(FrameScore[] frames, Func<FrameScore, double> value, bool harmonic)
    {
        var scored = frames.Where(f => !double.IsNaN(value(f))).ToArray();
        if (scored.Length == 0) return new MetricSummary(double.NaN, double.NaN, double.NaN, double.NaN, 0, 0);
        var worst = scored.MinBy(value);
        var sorted = scored.Select(value).Order().ToArray();
        return new MetricSummary(sorted.Average(), harmonic ? sorted.Length / sorted.Sum(v => 1 / (v + 1)) - 1 : double.NaN,
            sorted[(int)(sorted.Length * 0.01)], value(worst), worst.Time, sorted.Length);
    }

    /// <summary>En düşük puanlı anlar; birbirine yakın kareler tek an sayılır.</summary>
    public static List<FrameScore> Worst(FrameScore[] frames, Func<FrameScore, double> value, int count, double apart = 0.5)
    {
        var result = new List<FrameScore>();
        foreach (var frame in frames.Where(f => double.IsFinite(value(f))).OrderBy(value))
        {
            if (result.Any(r => Math.Abs(r.Time - frame.Time) < apart)) continue;
            result.Add(frame);
            if (result.Count == count) break;
        }

        return result;
    }
}

/// <summary>Tek kare ya da resim için puanlar.</summary>
/// <param name="Psnr">Resimde RGB, videoda YUV ağırlıklı ortalama.</param>
public sealed record StillScore(double Psnr, double Ssim, double Ssimulacra2, List<string> Notes)
{
    public static StillScore Of(VideoFrame a, MediaSide sideA, VideoFrame b, MediaSide sideB, FitMode fit, bool image, string letter, CancellationToken cancel = default)
    {
        var yuv = Pairing.Of(a, sideA, b, sideB, fit, false, letter);
        double psnr, ssim;
        using (var graph = new FilterGraph($"[bb]{yuv.FilterB}[d0];[aa]{yuv.FilterA},split=2[r1][r2];[d0][r1]psnr[d1];[d1][r2]ssim[out]", [("aa", a), ("bb", b)], ["out"]))
        {
            graph.Push("aa", a, 0);
            graph.Push("bb", b, 0);
            graph.End();
            var scored = graph.Pull("out") ?? throw new MediaException("Kare ölçülemedi");
            psnr = Measurement.Meta(scored, "lavfi.psnr.psnr_avg");
            ssim = Measurement.Meta(scored, image ? "lavfi.ssim.Y" : "lavfi.ssim.All");
            scored.Release();
        }

        cancel.ThrowIfCancellationRequested();
        var rgb = Pairing.Of(a, sideA, b, sideB, fit, true, letter);
        float[][] one, two;
        using (var graph = new FilterGraph($"[aa]{rgb.FilterA}[oa];[bb]{rgb.FilterB}[ob]", [("aa", a), ("bb", b)], ["oa", "ob"]))
        {
            graph.Push("aa", a, 0);
            graph.Push("bb", b, 0);
            graph.End();
            one = Planes(graph, "oa", rgb.Depth);
            two = Planes(graph, "ob", rgb.Depth);
        }

        if (image) psnr = RgbPsnr(one, two);
        var score = Core.Ssimulacra2.Score(one, two, rgb.Width, rgb.Height, cancel);
        return new StillScore(psnr, ssim, score, rgb.Notes);
    }

    private static unsafe float[][] Planes(FilterGraph graph, string output, int depth)
    {
        var frame = graph.Pull(output) ?? throw new MediaException("Kare ölçülemedi");
        try
        {
            int width = frame.Width, height = frame.Height;
            var scale = 1f / ((1 << depth) - 1);
            // gbrp düzlem sırası: G, B, R
            var result = new float[3][];
            uint[] plane = [2, 0, 1];
            for (var c = 0; c < 3; c++)
            {
                var to = result[c] = new float[width * height];
                var from = (IntPtr)frame.Ptr->data[plane[c]];
                var stride = frame.Ptr->linesize[plane[c]];
                Parallel.For(0, height, y =>
                {
                    var row = (byte*)from + (long)y * stride;
                    for (var x = 0; x < width; x++) to[y * width + x] = (depth > 8 ? ((ushort*)row)[x] : row[x]) * scale;
                });
            }

            return result;
        }
        finally { frame.Release(); }
    }

    private static double RgbPsnr(float[][] a, float[][] b)
    {
        double total = 0;
        for (var c = 0; c < 3; c++)
        {
            double sum = 0;
            for (var i = 0; i < a[c].Length; i++) { double d = a[c][i] - b[c][i]; sum += d * d; }
            total += sum / a[c].Length;
        }

        total /= 3;
        return total <= 0 ? double.PositiveInfinity : -10 * Math.Log10(total);
    }
}

/// <summary>İki videonun arasındaki zaman kaymasını görüntüden bulur.</summary>
public static class AutoAlign
{
    public sealed record Found(double Offset, double Confidence);

    /// <summary>A'nın verilen anından başlayan bölümünü, B'de ± reach saniye içinde arar.</summary>
    public static Task<Found> Find(MediaSide a, MediaSide b, FitMode fit, double around, double guess, double reach, CancellationToken cancel) => Task.Run(() =>
    {
        const int w = 64, h = 36;
        const double length = 4;
        using var da = new Decoder(a.Path);
        using var db = new Decoder(b.Path);
        var start = Math.Clamp(around - length / 2, 0, Math.Max(0, Math.Min(da.Duration, db.Duration) - length));
        VideoFrame firstA = da.Next() ?? throw new MediaException("A okunamadı"), firstB = db.Next() ?? throw new MediaException("B okunamadı");
        Pairing pairing;
        try { pairing = Pairing.Of(firstA, a, firstB, b, fit, false); }
        finally { firstA.Release(); firstB.Release(); }

        List<(double Time, float[] Thumb)> Read(Decoder decoder, string filter, double from, double to)
        {
            var result = new List<(double, float[])>();
            FilterGraph? graph = null;
            try
            {
                for (var frame = decoder.SeekAndRead(Math.Max(0, from)); frame != null; frame = decoder.Next())
                {
                    try
                    {
                        cancel.ThrowIfCancellationRequested();
                        if (frame.Time > to) break;
                        if (frame.Time < from - 0.001) continue;
                        graph ??= new FilterGraph($"[in]{filter},scale={w}:{h}:flags=area,format=gray[out]", [("in", frame)], ["out"]);
                        graph.Push("in", frame, result.Count);
                        if (graph.Pull("out") is { } small)
                        {
                            result.Add((frame.Time, Normalize(small, w, h)));
                            small.Release();
                        }
                    }
                    finally { frame.Release(); }
                }
            }
            finally { graph?.Dispose(); }
            return result;
        }

        var taskA = Task.Run(() => Read(da, pairing.FilterA, start, start + length));
        var listB = Read(db, pairing.FilterB, start + guess - reach, start + guess + length + reach);
        var listA = taskA.GetAwaiter().GetResult();
        if (listA.Count < 8 || listB.Count < 8) throw new MediaException("Karşılaştırmaya yetecek kare yok");

        var step = Math.Min(da.FrameDuration, db.FrameDuration);
        var scores = new List<(double Offset, double Cost)>();
        for (var k = (int)Math.Ceiling((guess - reach) / step); k * step <= guess + reach; k++)
        {
            double offset = k * step, cost = 0;
            int used = 0, at = 0;
            foreach (var (time, thumb) in listA)
            {
                var want = time + offset + step * 0.4;
                while (at + 1 < listB.Count && listB[at + 1].Time <= want) at++;
                if (listB[at].Time > want || want - listB[at].Time > db.FrameDuration * 1.5) continue;
                cost += Distance(thumb, listB[at].Thumb);
                used++;
            }

            if (used >= listA.Count * 0.6) scores.Add((offset, cost / used));
        }

        if (scores.Count == 0) throw new MediaException("Ortak bölüm bulunamadı");
        var best = scores.MinBy(s => s.Cost);
        // Güven: en iyi kayma, birkaç kare ötesindeki en iyi rakipten ne kadar iyi?
        var rivals = scores.Where(s => Math.Abs(s.Offset - best.Offset) > step * 1.5).Select(s => s.Cost).DefaultIfEmpty(best.Cost).Min();
        return new Found(best.Offset, rivals <= 0 ? 0 : Math.Clamp(1 - best.Cost / rivals, 0, 1));
    }, cancel);

    private static unsafe float[] Normalize(VideoFrame frame, int w, int h)
    {
        var result = new float[w * h];
        float mean = 0;
        for (var y = 0; y < h; y++)
            for (var x = 0; x < w; x++) mean += result[y * w + x] = frame.Ptr->data[0][y * frame.Ptr->linesize[0] + x];
        mean /= result.Length;
        for (var i = 0; i < result.Length; i++) result[i] -= mean;
        return result;
    }

    private static double Distance(float[] a, float[] b)
    {
        double sum = 0;
        for (var i = 0; i < a.Length; i++) sum += Math.Abs(a[i] - b[i]);
        return sum / a.Length;
    }
}
