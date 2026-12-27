using System.Diagnostics;
using System.Runtime.InteropServices;
using Kiyas.Core;

namespace Kiyas.App.Services;

/// <summary>
/// Seçilen dosyanın sesini görüntü saatine uyarak çalar (Windows waveOut). Saat görüntünündür: ses 40 ms'den çok
/// kayarsa akış durmadan, örnek atlayarak ya da araya sessizlik koyarak yaklaştırılır; saat sıçrarsa ses yeniden
/// konumlanır. Aygıtın başlama gecikmesi ilk düzeltmede öğrenilir. Ayrı iş parçacığında çalışır.
/// </summary>
public sealed class AudioPlayer : IDisposable
{
    private const int Block = AudioReader.Rate / 50, Blocks = 6; // 20 ms'lik 6 parça
    private sealed record State(string? Path, double Origin, double Time, bool Playing, double Volume, long Stamp);

    private readonly Thread _thread;
    private readonly AutoResetEvent _wake = new(false);
    private volatile State _state = new(null, 0, 0, false, 0, 0);
    private volatile bool _stop;

    public AudioPlayer()
    {
        _thread = new Thread(Loop) { IsBackground = true, Name = "Ses", Priority = ThreadPriority.AboveNormal };
        _thread.Start();
    }

    public static bool Available => OperatingSystem.IsWindows();
    /// <summary>Son hata; çalıyorsa null. İş parçacığından okunur.</summary>
    public string? Error { get; private set; }
    /// <summary>Ses ile görüntü arasındaki son ölçülen fark (sn); çalmıyorsa NaN.</summary>
    public double Drift { get; private set; } = double.NaN;
    public int Resyncs { get; private set; }
    /// <summary>Görüntü gerçek zamana yetişemiyor: kesik kesik çalmaktansa ses bir süre susar, sonra yeniden dener.</summary>
    public bool Behind { get; private set; }

    public void Sync(string? path, double origin, double time, bool playing, double volume)
    {
        _state = new State(path, origin, time, playing, volume, Stopwatch.GetTimestamp());
        _wake.Set();
    }

    private static double Now(State s) => s.Time + (s.Playing ? Math.Min(0.25, Stopwatch.GetElapsedTime(s.Stamp).TotalSeconds) : 0);

    private void Loop()
    {
        AudioReader? reader = null;
        WaveOut? output = null;
        string? open = null, failed = null;
        var samples = new short[Block * 2];
        var drifts = new List<double>();
        double startTime = 0, clockTime = 0, lead = 0.03;
        long clockStamp = 0, settled = 0;
        bool running = false, first = false;
        var slips = new Queue<long>();
        long silentFrom = 0;
        try
        {
            while (!_stop)
            {
                _wake.WaitOne(running ? 5 : 500);
                var s = _state;
                if (s.Path != open)
                {
                    output?.Reset();
                    reader?.Dispose();
                    reader = null;
                    running = false;
                    open = s.Path;
                    failed = null;
                    Error = null;
                }

                if (!s.Playing) failed = null; // yeniden oynatınca bir daha dene
                if (!s.Playing || s.Path == null || failed == s.Path)
                {
                    if (running) { output?.Reset(); running = false; }
                    Drift = double.NaN;
                    if (!s.Playing) { slips.Clear(); Behind = false; }
                    continue;
                }

                if (Behind)
                {
                    if (Stopwatch.GetElapsedTime(silentFrom).TotalSeconds < 3) continue;
                    Behind = false;
                    slips.Clear();
                }

                try
                {
                    reader ??= new AudioReader(s.Path, s.Origin);
                    output ??= new WaveOut(Block, Blocks);
                    if (running)
                    {
                        var now = Now(s);
                        var jump = now - clockTime - Stopwatch.GetElapsedTime(clockStamp).TotalSeconds;
                        (clockTime, clockStamp) = (now, Stopwatch.GetTimestamp());
                        if (Math.Abs(jump) > 0.15)
                        {
                            output.Reset();
                            running = false;
                            Resyncs++;
                            if (Slipped()) continue;
                        }
                        else if (Stopwatch.GetElapsedTime(settled).TotalSeconds > 0.3)
                        {
                            drifts.Add(startTime + output.Played / (double)AudioReader.Rate - now);
                            if (drifts.Count >= 9)
                            {
                                drifts.Sort();
                                var drift = Drift = drifts[drifts.Count / 2];
                                drifts.Clear();
                                if (Math.Abs(drift) > 0.04)
                                {
                                    if (first) lead = Math.Clamp(lead - drift, 0.01, 0.6);
                                    else if (Slipped()) { output.Reset(); running = false; continue; }
                                    Shift(-drift);
                                    settled = Stopwatch.GetTimestamp();
                                }

                                first = false;
                            }
                        }
                    }

                    if (!running)
                    {
                        reader.Seek(Now(_state) + lead);
                        // Arama uzun sürdüyse saat ilerledi; açığı atlayarak kapat.
                        startTime = Now(_state) + lead;
                        reader.SkipTo(startTime);
                        output.Pause();
                        output.Silence = (int)Math.Clamp((reader.Time - startTime) * AudioReader.Rate, 0, AudioReader.Rate * 3600.0);
                        while (output.Free) Feed();
                        output.Resume();
                        running = first = true;
                        drifts.Clear();
                        (clockTime, clockStamp) = (Now(_state), Stopwatch.GetTimestamp());
                        settled = clockStamp;
                    }

                    while (output.Free) Feed();
                    Error = null;
                }
                catch (MediaException e)
                {
                    Error = e.Message;
                    failed = s.Path;
                    running = false;
                    output?.Dispose();
                    output = null;
                    continue;
                }

                bool Slipped()
                {
                    slips.Enqueue(Stopwatch.GetTimestamp());
                    while (Stopwatch.GetElapsedTime(slips.Peek()).TotalSeconds > 3) slips.Dequeue();
                    if (slips.Count < 5) return false;
                    Behind = true;
                    silentFrom = Stopwatch.GetTimestamp();
                    Drift = double.NaN;
                    return true;
                }

                // Artı: sesin o kadarını atla; eksi: araya o kadar sessizlik koy.
                void Shift(double seconds)
                {
                    startTime += seconds;
                    var samplesToSkip = (int)(seconds * AudioReader.Rate);
                    if (samplesToSkip <= 0) { output!.Silence -= samplesToSkip; return; }
                    var quiet = Math.Min(samplesToSkip, output!.Silence);
                    output.Silence -= quiet;
                    if (samplesToSkip > quiet) reader!.SkipTo(reader.Time + (samplesToSkip - quiet) / (double)AudioReader.Rate);
                }

                void Feed()
                {
                    Array.Clear(samples);
                    var silent = Math.Min(Block, output!.Silence);
                    output.Silence -= silent;
                    if (silent < Block) reader!.Read(samples.AsSpan(silent * 2));
                    var gain = (float)(_state.Volume * _state.Volume);
                    for (var i = 0; i < samples.Length; i++) samples[i] = (short)(samples[i] * gain);
                    output.Write(samples);
                }
            }
        }
        finally
        {
            output?.Dispose();
            reader?.Dispose();
        }
    }

    public void Dispose()
    {
        _stop = true;
        _wake.Set();
        _thread.Join(1000);
    }

    /// <summary>winmm waveOut: her Windows'ta var, ek kitaplık istemez.</summary>
    private sealed unsafe class WaveOut : IDisposable
    {
        [StructLayout(LayoutKind.Sequential, Pack = 1)]
        private struct Format { public ushort Tag, Channels; public uint Rate, BytesPerSecond; public ushort Align, Bits, Extra; }
        [StructLayout(LayoutKind.Sequential)]
        private struct Header { public byte* Data; public uint Length, Recorded; public nuint User; public uint Flags, Loops; public Header* Next; public nuint Reserved; }
        [StructLayout(LayoutKind.Sequential)]
        private struct Position { public uint Type, Value, Pad; }

        [DllImport("winmm.dll")] private static extern int waveOutOpen(out nint handle, uint device, in Format format, nint callback, nint instance, uint flags);
        [DllImport("winmm.dll")] private static extern int waveOutPrepareHeader(nint handle, Header* header, int size);
        [DllImport("winmm.dll")] private static extern int waveOutUnprepareHeader(nint handle, Header* header, int size);
        [DllImport("winmm.dll")] private static extern int waveOutWrite(nint handle, Header* header, int size);
        [DllImport("winmm.dll")] private static extern int waveOutReset(nint handle);
        [DllImport("winmm.dll")] private static extern int waveOutPause(nint handle);
        [DllImport("winmm.dll")] private static extern int waveOutRestart(nint handle);
        [DllImport("winmm.dll")] private static extern int waveOutGetPosition(nint handle, ref Position position, int size);
        [DllImport("winmm.dll")] private static extern int waveOutClose(nint handle);

        private const uint Queued = 0x10, Mapper = 0xFFFFFFFF, Bytes = 4;
        private readonly nint _handle;
        private readonly Header* _headers;
        private readonly int _count, _bytes;
        private int _next;

        public WaveOut(int block, int blocks)
        {
            var format = new Format { Tag = 1, Channels = 2, Rate = AudioReader.Rate, BytesPerSecond = AudioReader.Rate * 4, Align = 4, Bits = 16 };
            if (waveOutOpen(out _handle, Mapper, format, 0, 0, 0) != 0) throw new MediaException("Ses aygıtı açılamadı");
            _count = blocks;
            _bytes = block * 4;
            _headers = (Header*)NativeMemory.AllocZeroed((nuint)blocks, (nuint)sizeof(Header));
            for (var i = 0; i < blocks; i++)
            {
                _headers[i].Data = (byte*)NativeMemory.AllocZeroed((nuint)_bytes);
                _headers[i].Length = (uint)_bytes;
                waveOutPrepareHeader(_handle, &_headers[i], sizeof(Header));
            }
        }

        /// <summary>Sesin başlangıcından önce verilecek sessiz örnek.</summary>
        public int Silence { get; set; }
        public bool Free => (_headers[_next].Flags & Queued) == 0;

        public long Played
        {
            get
            {
                var p = new Position { Type = Bytes };
                waveOutGetPosition(_handle, ref p, sizeof(Position));
                return p.Type == Bytes ? p.Value / 4 : p.Value;
            }
        }

        public void Write(short[] samples)
        {
            var header = &_headers[_next];
            samples.AsSpan().CopyTo(new Span<short>(header->Data, _bytes / 2));
            if (waveOutWrite(_handle, header, sizeof(Header)) != 0) throw new MediaException("Ses aygıtına yazılamadı");
            _next = (_next + 1) % _count;
        }

        public void Pause() => waveOutPause(_handle);
        public void Resume() => waveOutRestart(_handle);
        public void Reset() { waveOutReset(_handle); Silence = 0; }

        public void Dispose()
        {
            waveOutReset(_handle);
            for (var i = 0; i < _count; i++)
            {
                waveOutUnprepareHeader(_handle, &_headers[i], sizeof(Header));
                NativeMemory.Free(_headers[i].Data);
            }

            waveOutClose(_handle);
            NativeMemory.Free(_headers);
        }
    }
}
