using CommunityToolkit.Mvvm.ComponentModel;
using Kiyas.Core;

namespace Kiyas.App.Services;

/// <summary>Karşılaştırmadaki bir dosya.</summary>
public sealed partial class MediaItem : ObservableObject, IDisposable
{
    private readonly CancellationTokenSource _cancel = new();

    private MediaItem(FrameSource source)
    {
        Source = source;
        var first = source.Get(0).Frame!;
        Turn = Orientation.Of(first);
        var aspect = source.Info.SampleAspect is > 0 and var s ? s : 1;
        Shape = Turn.SwapsAxes
            ? new ImageShape(first.Height, first.Width, 1 / aspect)
            : new ImageShape(first.Width, first.Height, aspect);
        first.Release();
        if (!source.IsImage) Scan = new PacketScan(source.Path, source.Origin);
    }

    /// <summary>Dosyayı arka planda açar; ilk kare hazır olunca döner.</summary>
    public static Task<MediaItem> Open(string path, HardwareMode hardware) => Task.Run(() => new MediaItem(new FrameSource(path, hardware)));

    public FrameSource Source { get; }
    public MediaInfo Info => Source.Info;
    public PacketScan? Scan { get; }
    public ImageShape Shape { get; }
    public Orientation Turn { get; }
    public string Path => Info.Path;
    public string Name => Info.Name;
    public bool IsImage => Source.IsImage;

    [ObservableProperty] private int _index;
    /// <summary>Bu dosyanın A'ya göre kaydırması (saniye): A'nın t anında bu dosyanın t + Offset anı gösterilir.</summary>
    [ObservableProperty] private double _offset;
    [ObservableProperty] private FitMode _fit;

    public string Letter => "ABCD"[Index].ToString();
    partial void OnIndexChanged(int value) => OnPropertyChanged(nameof(Letter));

    public void StartScan() => _ = Scan?.Start(_cancel.Token);

    public void Dispose()
    {
        _cancel.Cancel();
        Source.Dispose();
    }
}

/// <summary>
/// Dosyaları ve ortak saati yönetir. Yalnız arayüz iş parçacığından kullanılır.
/// Kural: ekrana hep aynı ana ait kareler birlikte çıkar; biri hazır değilse hepsi bekler.
/// </summary>
public sealed partial class Session : ObservableObject, IDisposable
{
    private VideoFrame?[] _shown = [];
    private double? _active, _pending;
    private double _stalledFor;

    public List<MediaItem> Items { get; private set; } = [];
    public MediaItem? A => Items.Count > 0 ? Items[0] : null;
    public bool HasVideo => Items.Any(i => !i.IsImage);
    public IReadOnlyList<VideoFrame?> Shown => _shown;

    [ObservableProperty] private double _position;
    [ObservableProperty] private double _shownTime;
    [ObservableProperty] private double _duration;
    [ObservableProperty] private bool _playing;
    [ObservableProperty] private double _speed = 1;
    [ObservableProperty] private bool _loop = true;
    [ObservableProperty] private double? _loopStart;
    [ObservableProperty] private double? _loopEnd;
    /// <summary>Oynatma sırasında çözüm yetişmediği için saat duruyor.</summary>
    [ObservableProperty] private bool _stalling;
    [ObservableProperty] private bool _waiting;

    public event Action? ItemsChanged;
    public event Action? FramesChanged;
    public event Action? WakeRequested;

    public bool NeedsTicks => Playing || _active != null || _pending != null;
    public double FrameDuration => Items.Where(i => !i.IsImage).Select(i => i.Source.FrameDuration).Where(d => d > 0).DefaultIfEmpty(1 / 25.0).First();

    partial void OnPlayingChanged(bool value)
    {
        _stalledFor = 0;
        Stalling = false;
        if (value && Position >= End - FrameDuration * 1.01) Seek(Start);
        WakeRequested?.Invoke();
    }

    public double Start => LoopStart ?? 0;
    public double End => LoopEnd ?? Duration;

    public void SetItems(IEnumerable<MediaItem> items)
    {
        var next = items.Take(4).ToList();
        foreach (var old in Items.Except(next).ToList()) old.Dispose();
        Items = next;
        for (var i = 0; i < next.Count; i++) next[i].Index = i;
        if (next.Count > 0) next[0].Offset = 0;
        var videos = Math.Max(1, next.Count(i => !i.IsImage));
        var share = Math.Clamp(GC.GetGCMemoryInfo().TotalAvailableMemoryBytes / 5, 600L << 20, 3L << 30) / videos;
        foreach (var item in next) item.Source.MemoryLimit = share;
        ClearShown();
        _shown = new VideoFrame?[next.Count];
        if (!HasVideo) Playing = false;
        Measure();
        LoopStart = LoopEnd = null;
        Position = Math.Clamp(Position, 0, Duration);
        ItemsChanged?.Invoke();
        Refresh();
    }

    /// <summary>Kaydırma değişince ya da dosyalar yenilenince aynı anı yeniden göster.</summary>
    public void Refresh()
    {
        Measure();
        _pending = Position;
        WakeRequested?.Invoke();
    }

    private void Measure() => Duration = Items.Where(i => !i.IsImage).Select(i => i.Source.Duration - i.Offset).DefaultIfEmpty(0).Max();

    public void Seek(double time)
    {
        if (Items.Count == 0) return;
        time = Math.Clamp(time, 0, Math.Max(0, Duration - FrameDuration * 0.5));
        Position = time;
        _pending = time;
        WakeRequested?.Invoke();
    }

    public void Step(int frames)
    {
        if (!HasVideo) return;
        Playing = false;
        var lead = Items.First(i => !i.IsImage);
        Seek(lead.Source.Neighbor(Position + lead.Offset, frames) - lead.Offset);
    }

    public void JumpKeyframe(int direction)
    {
        var lead = Items.FirstOrDefault(i => !i.IsImage);
        if (lead?.Scan?.Keyframe(Position + lead.Offset, direction) is { } time) Seek(time - lead.Offset);
    }

    /// <summary>Her ekran karesinde çağrılır.</summary>
    public void Tick(double elapsed)
    {
        if (_active is { } active && Show(active)) _active = null;
        if (_active == null && _pending is { } pending)
        {
            _pending = null;
            if (!Show(pending)) _active = pending;
        }

        Waiting = _active != null;
        if (_active != null || !Playing || Items.Count == 0) return;

        var next = Position + Math.Min(elapsed, 0.25) * Speed;
        if (next >= End)
        {
            Measure();
            if (next >= End)
            {
                if (Loop) Seek(Start);
                else { Playing = false; Seek(End); }
                return;
            }
        }

        if (Show(next))
        {
            Position = next;
            _stalledFor = Math.Max(0, _stalledFor - elapsed * 0.25);
        }
        else
        {
            _stalledFor += elapsed;
        }

        Stalling = _stalledFor > 0.25;
    }

    /// <summary>Bütün dosyalar bu an için hazırsa kareleri değiştirir.</summary>
    private bool Show(double time)
    {
        var found = new VideoFrame?[Items.Count];
        var ready = true;
        for (var i = 0; i < Items.Count; i++)
        {
            var at = time + Items[i].Offset;
            Items[i].Source.Request(at);
            var lookup = Items[i].Source.Get(at);
            found[i] = lookup.Frame;
            ready &= lookup.Ready;
        }

        // Hiç kare gösterilmemişse elde olanı göster, boş ekran bırakma.
        var first = _shown.Any(f => f == null);
        if (!ready && !first)
        {
            foreach (var frame in found) frame?.Release();
            return false;
        }

        var changed = found.Length != _shown.Length;
        for (var i = 0; i < found.Length && !changed; i++) changed = !ReferenceEquals(found[i], _shown[i]);
        if (ready) ShownTime = time;
        if (!changed)
        {
            foreach (var frame in found) frame?.Release();
            return ready;
        }

        ClearShown();
        _shown = found;
        FramesChanged?.Invoke();
        return ready;
    }

    private void ClearShown()
    {
        foreach (var frame in _shown) frame?.Release();
        _shown = new VideoFrame?[_shown.Length];
    }

    public void Dispose()
    {
        ClearShown();
        foreach (var item in Items) item.Dispose();
        Items = [];
    }
}
