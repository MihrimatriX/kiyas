namespace Kiyas.Core;

public readonly record struct FrameLookup(VideoFrame? Frame, bool Ready, bool PastEnd);

/// <summary>
/// Bir dosyanın karelerini arka planda çözer ve istenen anın çevresini bellekte tutar.
/// Ekran hiçbir zaman çözümü beklemez: kare hazır değilse saat durur, dosyalar birbirinden kopmaz.
/// </summary>
public sealed class FrameSource : IDisposable
{
    private readonly object _gate = new();
    private readonly List<VideoFrame> _cache = [];
    private readonly Thread? _worker;
    private Decoder _decoder;
    private double _want;
    private double _soughtFor = double.NegativeInfinity;
    private long _cacheBytes;
    private bool _endReached;
    private bool _stop;
    private bool _reposition;
    private double _knownEnd = double.NaN;
    private double _busy, _decodedSpan;

    public FrameSource(string path, HardwareMode hardware = HardwareMode.Off, int threads = 0, long memoryLimit = 600L << 20)
    {
        Info = MediaInfo.Read(path);
        MemoryLimit = memoryLimit;
        _decoder = new Decoder(path, hardware, threads);
        FrameDuration = _decoder.FrameDuration;
        IsImage = _decoder.IsImage;
        Origin = _decoder.Origin;
        var first = _decoder.Next()!;
        Color = Describe(first);
        Append(first);
        if (IsImage) _endReached = true;
        else
        {
            _worker = new Thread(Work) { IsBackground = true, Name = "Kıyas çözücü" };
            _worker.Start();
        }
    }

    public MediaInfo Info { get; }
    public string Path => Info.Path;
    public bool IsImage { get; }
    public double FrameDuration { get; }
    public double Origin { get; }
    public ColorInfo Color { get; }
    public long MemoryLimit { get; set; }
    public bool IsHardware => _decoder.IsHardware;
    public string? Failure { get; private set; }
    public event Action? FrameReady;

    /// <summary>Son karenin bittiği an. Çözüm sona varınca kesinleşir.</summary>
    public double Duration
    {
        get
        {
            if (IsImage) return 0;
            lock (_gate) return double.IsNaN(_knownEnd) ? Math.Max(_decoder.Duration, FrameDuration) : _knownEnd;
        }
    }

    /// <summary>Çözümün gerçek zamana oranı; 1'in altı, bu dosyanın akıcı oynatılamadığını gösterir.</summary>
    public double DecodeSpeed { get { lock (_gate) return _busy > 0.05 ? _decodedSpan / _busy : 0; } }

    private double Tolerance => FrameDuration > 0 ? FrameDuration * 0.4 : 0;

    private static unsafe ColorInfo Describe(VideoFrame frame) => ColorInfo.Of(frame.Ptr);

    /// <summary>Çözücünün hedefini belirler; hemen döner.</summary>
    public void Request(double time)
    {
        if (IsImage) return;
        lock (_gate)
        {
            _want = Math.Max(0, time);
            Monitor.PulseAll(_gate);
        }
    }

    /// <summary>
    /// Verilen anda ekranda olması gereken kare. Ready yanlışsa Frame yalnızca eldeki en yakın karedir.
    /// Dönen karenin başvurusu çağırana aittir (Release edilmelidir).
    /// </summary>
    public FrameLookup Get(double time)
    {
        lock (_gate)
        {
            if (_cache.Count == 0) return default;
            var index = IndexAt(time);
            if (IsImage) return new FrameLookup(_cache[0].AddRef(), true, false);
            if (index < 0)
            {
                // İlk kareden önce: dosyanın başıysa ilk kare gösterilir.
                var atStart = _cache[0].Time <= FrameDuration * 0.5;
                return new FrameLookup(_cache[0].AddRef(), atStart, false);
            }

            var last = index == _cache.Count - 1;
            var ready = !last || _endReached || time + Tolerance < _cache[index].Time + _cache[index].Duration * 0.9;
            var past = last && _endReached && time > _cache[index].Time + Math.Max(_cache[index].Duration, FrameDuration) * 1.5;
            return new FrameLookup(_cache[index].AddRef(), ready, past);
        }
    }

    /// <summary>Komşu karenin zamanı; bellekte yoksa ortalama kare süresiyle tahmin edilir.</summary>
    public double Neighbor(double time, int step)
    {
        lock (_gate)
        {
            var index = IndexAt(time);
            var target = index + step;
            if (index >= 0 && target >= 0 && target < _cache.Count) return _cache[target].Time;
            if (index >= 0 && _endReached && target >= _cache.Count) return _cache[^1].Time;
            var start = index >= 0 ? _cache[index].Time : time;
            return Math.Max(0, start + step * FrameDuration);
        }
    }

    private int IndexAt(double time)
    {
        var limit = time + Tolerance;
        int lo = 0, hi = _cache.Count - 1, found = -1;
        while (lo <= hi)
        {
            var mid = (lo + hi) / 2;
            if (_cache[mid].Time <= limit) { found = mid; lo = mid + 1; }
            else hi = mid - 1;
        }

        return found;
    }

    private void Append(VideoFrame frame)
    {
        _cache.Add(frame);
        _cacheBytes += frame.Bytes;
    }

    private void ClearCache()
    {
        foreach (var frame in _cache) frame.Release();
        _cache.Clear();
        _cacheBytes = 0;
    }

    private void Work()
    {
        try
        {
            while (true)
            {
                double want;
                bool seek;
                lock (_gate)
                {
                    while (!_stop && !NeedsWork()) Monitor.Wait(_gate);
                    if (_stop) return;
                    want = _want;
                    seek = _reposition || NeedsSeek(want);
                    _reposition = false;
                    if (seek) _soughtFor = want;
                }

                var clock = System.Diagnostics.Stopwatch.GetTimestamp();
                var frame = seek ? _decoder.SeekAndRead(want) : _decoder.Next();
                var spent = System.Diagnostics.Stopwatch.GetElapsedTime(clock).TotalSeconds;

                lock (_gate)
                {
                    if (_stop) { frame?.Release(); return; }
                    if (seek)
                    {
                        ClearCache();
                        _endReached = false;
                    }

                    if (frame == null)
                    {
                        _endReached = true;
                        if (_cache.Count > 0)
                            _knownEnd = _cache[^1].Time + Math.Max(_cache[^1].Duration, 1e-3);
                    }
                    else
                    {
                        if (!seek)
                        {
                            _busy = _busy * 0.98 + spent;
                            _decodedSpan = _decodedSpan * 0.98 + FrameDuration;
                        }

                        Append(frame);
                        Trim();
                    }
                }

                FrameReady?.Invoke();
            }
        }
        catch (Exception e) when (e is MediaException or AccessViolationException or InvalidOperationException)
        {
            Failure = e.Message;
            lock (_gate) _endReached = true;
            FrameReady?.Invoke();
        }
    }

    /// <summary>İleri doğru hazır tutulan bölüm, belleğin yarısı kadar.</summary>
    private bool NeedsWork()
    {
        if (_cache.Count == 0) return !_endReached;
        if (NeedsSeek(_want)) return true;
        if (_endReached) return false;
        var index = IndexAt(_want);
        if (index < 0 || index >= _cache.Count - 2) return true;
        long ahead = 0;
        for (var i = index + 1; i < _cache.Count; i++) ahead += _cache[i].Bytes;
        return ahead < MemoryLimit / 2;
    }

    private bool NeedsSeek(double want)
    {
        if (_cache.Count == 0) return true;
        if (want + Tolerance < _cache[0].Time) return _cache[0].Time > FrameDuration * 0.5;
        // İki saniyeden uzağa atlarken aradaki kareleri çözmek yerine anahtar kareye git.
        // Aynı hedef için ikinci kez gidilmez: anahtar kare hedeften çok önceyse oradan ileri çözülür.
        return !_endReached && want > Math.Max(_cache[^1].Time, _soughtFor) + 2;
    }

    private void Trim()
    {
        while (_cacheBytes > MemoryLimit && _cache.Count > 3)
        {
            var index = IndexAt(_want);
            // Hedefe henüz varılmadıysa en yeni kareler, varıldıysa hedefin çevresi korunur.
            if (index >= 0 && index <= 1) break;
            _cacheBytes -= _cache[0].Bytes;
            _cache[0].Release();
            _cache.RemoveAt(0);
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_stop) return;
            _stop = true;
            Monitor.PulseAll(_gate);
        }

        _worker?.Join();
        ClearCache();
        _decoder.Dispose();
    }
}
