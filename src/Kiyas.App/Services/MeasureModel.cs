using System.Globalization;
using System.Text;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using Kiyas.App.Views;
using Kiyas.Core;

namespace Kiyas.App.Services;

/// <summary>Ölçümleri başlatır ve sonuçları dosya bazında saklar. A, kaydırma ya da yerleşim değişince eski sonuç atılır.</summary>
public sealed partial class MeasureModel : ObservableObject
{
    private readonly Session _session;
    private readonly AppSettings _settings;
    private readonly DispatcherTimer _timer;
    private CancellationTokenSource? _stop, _stillStop;
    private MediaItem? _reference;
    private Measurement? _running;

    public MeasureModel(Session session, AppSettings settings)
    {
        _session = session;
        _settings = settings;
        _timer = new DispatcherTimer(TimeSpan.FromMilliseconds(400), DispatcherPriority.Background, (_, _) => { if (Running) Changed?.Invoke(); }) { IsEnabled = false };
        session.ItemsChanged += ItemsChanged;
        session.FramesChanged += () => { if (Stills.Count > 0 && session.HasVideo) { Stills.Clear(); Changed?.Invoke(); } };
    }

    public Dictionary<MediaItem, MeasureResult> Results { get; } = [];
    public Dictionary<MediaItem, StillScore> Stills { get; } = [];
    public MediaItem? RunningItem { get; private set; }
    public double Progress => _running?.Progress ?? 0;
    public double Speed => _running?.Speed ?? 0;
    public string? Error { get; private set; }

    [ObservableProperty, NotifyPropertyChangedFor(nameof(Running))] private bool _active;
    public bool Running => Active;
    [ObservableProperty] private bool _measuringStill;

    /// <summary>Sonuç, ilerleme ya da dosya değişti.</summary>
    public event Action? Changed;

    private void ItemsChanged()
    {
        var items = _session.Items;
        if (items.FirstOrDefault() != _reference)
        {
            _reference = items.FirstOrDefault();
            Cancel();
            Results.Clear();
            Stills.Clear();
        }

        foreach (var gone in Results.Keys.Except(items).ToList()) Results.Remove(gone);
        foreach (var gone in Stills.Keys.Except(items).ToList()) Stills.Remove(gone);
        if (RunningItem != null && !items.Contains(RunningItem)) Cancel();
        foreach (var item in items)
        {
            item.PropertyChanged -= Shifted;
            item.PropertyChanged += Shifted;
        }

        Error = null;
        Changed?.Invoke();
        if (items.Count > 1 && !_session.HasVideo) _ = MeasureStill();
    }

    private void Shifted(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (sender is not MediaItem item || e.PropertyName is not (nameof(MediaItem.Offset) or nameof(MediaItem.Fit))) return;
        Results.Remove(item);
        Stills.Remove(item);
        if (RunningItem == item) Cancel();
        Changed?.Invoke();
        if (e.PropertyName == nameof(MediaItem.Fit) && !_session.HasVideo) _ = MeasureStill();
    }

    public void Cancel()
    {
        _stop?.Cancel();
        _stillStop?.Cancel();
    }

    private static MediaSide Side(MediaItem item) => new(item.Path, item.Shape, item.Turn);

    public async Task Run(bool onlyLoop)
    {
        if (Running || _session.A is not { IsImage: false } a) return;
        using var stop = _stop = new CancellationTokenSource();
        Active = true;
        Error = null;
        _timer.Start();
        try
        {
            foreach (var item in _session.Items.Skip(1).Where(i => !i.IsImage).ToList())
            {
                Results.Remove(item);
                RunningItem = item;
                var options = new MeasureOptions(item.Offset, item.Fit, Measurement.HasVmaf && _settings.Vmaf, _settings.VmafModel, _settings.VmafStep,
                    onlyLoop ? _session.Start : 0, onlyLoop ? _session.End : 0, item.Letter);
                _running = new Measurement(Side(a), Side(item), options);
                Changed?.Invoke();
                var result = await _running.Start(stop.Token);
                if (_session.Items.Contains(item) && _session.A == a && result.Complete) Results[item] = result;
                if (stop.IsCancellationRequested) break;
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception e) when (e is MediaException or IOException or UnauthorizedAccessException) { Error = e.Message; }
        finally
        {
            _running = null;
            RunningItem = null;
            _stop = null;
            Active = false;
            _timer.Stop();
            Changed?.Invoke();
        }
    }

    /// <summary>Ekrandaki kareyi (ya da resmi) ölçer.</summary>
    public async Task MeasureStill()
    {
        _stillStop?.Cancel();
        if (_session.Items.Count < 2) return;
        var stop = _stillStop = new CancellationTokenSource();
        MeasuringStill = true;
        Error = null;
        Changed?.Invoke();
        var items = _session.Items.ToList();
        // Resmin tek karesi kaynağın kendisinden alınır: yeni açılan resim henüz ekrana gelmemiş olabilir.
        var frames = items.Select((item, i) => item.IsImage ? item.Source.Get(0).Frame : i < _session.Shown.Count ? _session.Shown[i]?.AddRef() : null).ToArray();
        try
        {
            if (frames.Any(f => f == null)) return;
            for (var i = 1; i < items.Count; i++)
            {
                VideoFrame fa = frames[0]!, fb = frames[i]!;
                MediaItem a = items[0], b = items[i];
                var score = await Task.Run(() => StillScore.Of(fa, Side(a), fb, Side(b), b.Fit, a.IsImage && b.IsImage, b.Letter, stop.Token), stop.Token);
                if (stop.IsCancellationRequested) return;
                Stills[b] = score;
                Changed?.Invoke();
            }
        }
        catch (OperationCanceledException) { }
        catch (MediaException e) { Error = e.Message; }
        finally
        {
            foreach (var frame in frames) frame?.Release();
            if (_stillStop == stop) { _stillStop = null; MeasuringStill = false; Changed?.Invoke(); }
        }
    }

    /// <summary>Zaman çizelgesinin eğrileri; ölçüm sürerken o ana kadarki kareler.</summary>
    public List<GraphLine> Lines(GraphKind kind)
    {
        var lines = new List<GraphLine>();
        foreach (var item in _session.Items.Skip(1))
        {
            var frames = Results.TryGetValue(item, out var done) ? done.Frames : item == RunningItem ? _running?.Snapshot() : null;
            if (frames == null || frames.Length < 2) continue;
            Func<FrameScore, double> value = kind switch { GraphKind.Vmaf => f => f.Vmaf, GraphKind.Psnr => f => Math.Min(100, f.Psnr), _ => f => f.Ssim };
            var scored = frames.Where(f => !double.IsNaN(value(f))).ToArray();
            if (scored.Length > 1) lines.Add(new GraphLine(item.Index, [.. scored.Select(f => f.Time)], [.. scored.Select(value)]));
        }

        return lines;
    }

    public string Csv()
    {
        var items = Results.Keys.OrderBy(i => i.Index).ToList();
        var text = new StringBuilder("\uFEFFzaman");
        foreach (var item in items) text.Append($";{item.Letter} VMAF;{item.Letter} PSNR;{item.Letter} SSIM");
        text.Append('\n');
        var times = Results.Values.SelectMany(r => r.Frames).Select(f => f.Time).Distinct().Order().ToList();
        var maps = items.Select(i => Results[i].Frames.GroupBy(f => f.Time).ToDictionary(g => g.Key, g => g.First())).ToList();
        string N(double v) => double.IsNaN(v) ? "" : double.IsInfinity(v) ? "sonsuz" : v.ToString("0.######", Format.Culture);
        foreach (var time in times)
        {
            text.Append(N(time));
            foreach (var map in maps) text.Append(map.TryGetValue(time, out var f) ? $";{N(f.Vmaf)};{N(f.Psnr)};{N(f.Ssim)}" : ";;;");
            text.Append('\n');
        }

        return text.ToString();
    }

    /// <summary>VMAF puanının gündelik karşılığı. Eşikler yaygın kullanımdır, kesin sınır değildir.</summary>
    public static string Word(double vmaf) => vmaf switch { >= 95 => "fark zor görülür", >= 90 => "çok iyi", >= 80 => "iyi", >= 70 => "orta", _ => "düşük" };
    /// <summary>SSIMULACRA2 belgesindeki kalite basamakları.</summary>
    public static string StillWord(double score) => score switch { >= 90 => "fark görülmez", >= 80 => "çok yüksek", >= 70 => "yüksek", >= 50 => "orta", >= 30 => "düşük", _ => "çok düşük" };
}
