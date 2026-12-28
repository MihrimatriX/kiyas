using System.Collections.ObjectModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Kiyas.App.Services;
using Kiyas.Core;

namespace Kiyas.App;

public enum PanelTab { Info, Measure, Align, Scopes }

public sealed partial class MainModel : ObservableObject, IDisposable
{
    private int _loads;

    public MainModel()
    {
        Settings = AppSettings.Load();
        PanelOpen = Settings.PanelOpen;
        Measure = new MeasureModel(Session, Settings);
        Session.ItemsChanged += () =>
        {
            Items.Clear();
            foreach (var item in Session.Items) Items.Add(item);
            foreach (var name in (string[])[nameof(HasFiles), nameof(HasVideo), nameof(CanCompare), nameof(CanAdd), nameof(HasMany), nameof(HasC), nameof(HasD), nameof(HasHdr)]) OnPropertyChanged(name);
            if (View.Against >= Items.Count) View.Against = Math.Max(1, Items.Count - 1);
            if (View.Flip >= Items.Count) View.Flip = 0;
        };
    }

    public AppSettings Settings { get; }
    public Session Session { get; } = new();
    public ViewState View { get; } = new();
    public MeasureModel Measure { get; }
    public ObservableCollection<MediaItem> Items { get; } = [];

    [ObservableProperty] private bool _panelOpen = true;
    [ObservableProperty] private PanelTab _tab = PanelTab.Info;
    [ObservableProperty] private string _message = "";
    [ObservableProperty] private bool _messageIsError;
    [ObservableProperty] private bool _loading;

    public bool HasFiles => Items.Count > 0;
    public bool HasVideo => Session.HasVideo;
    public bool CanCompare => Items.Count > 1;
    public bool CanAdd => Items.Count < 4;
    public bool HasMany => Items.Count > 2;
    public bool HasC => Items.Count > 2;
    public bool HasD => Items.Count > 3;
    public bool HasHdr => Items.Any(i => i.Source.Color.IsHdr);

    public bool Hardware
    {
        get => Settings.Hardware;
        set
        {
            if (Settings.Hardware == value) return;
            Settings.Hardware = value;
            OnPropertyChanged();
            _ = Reopen();
        }
    }

    /// <summary>Çözme yöntemi değişince aynı dosyaları aynı yerde ve hizada yeniden açar.</summary>
    private async Task Reopen()
    {
        if (!HasVideo) return;
        var before = Session.Items.Select(i => (i.Path, i.Offset, i.Fit)).ToList();
        var at = Session.Position;
        await Open([.. before.Select(b => b.Path)], true);
        if (Session.Items.Count != before.Count) return;
        for (var i = 0; i < before.Count; i++) (Session.Items[i].Offset, Session.Items[i].Fit) = (before[i].Offset, before[i].Fit);
        Session.Refresh();
        Session.Seek(at);
    }

    partial void OnPanelOpenChanged(bool value) => Settings.PanelOpen = value;

    private DispatcherTimer? _messageTimer;

    public void Say(string text, bool error = false, bool slow = false)
    {
        Message = text;
        MessageIsError = error;
        _messageTimer?.Stop();
        _messageTimer = new DispatcherTimer(TimeSpan.FromSeconds(error || slow ? 9 : 4), DispatcherPriority.Background, (_, _) => { Message = ""; _messageTimer?.Stop(); });
        _messageTimer.Start();
    }

    /// <summary>Dosyaları açar. replace: eldekiler kapanır; değilse sona eklenir. slot verilirse o sıradaki dosya değişir.</summary>
    public async Task Open(IReadOnlyList<string> paths, bool replace, int? slot = null)
    {
        if (paths.Count == 0) return;
        var ticket = ++_loads;
        Loading = true;
        var hardware = Settings.Hardware ? HardwareMode.D3D11 : HardwareMode.Off;
        var room = replace ? 4 : slot != null ? 1 : 4 - Items.Count;
        if (paths.Count > room) Say(room == 0 ? "En çok dört dosya karşılaştırılır. Önce birini kapat." : $"En çok dört dosya açılır; ilk {room} dosya alındı.");
        var opened = await Task.WhenAll(paths.Take(room).Select(async path =>
        {
            try { return (path, item: await MediaItem.Open(path, hardware), error: (string?)null); }
            catch (Exception e) when (e is MediaException or IOException or UnauthorizedAccessException or InvalidOperationException) { return (path, item: (MediaItem?)null, error: e.Message); }
        }));

        if (ticket != _loads && replace)
        {
            foreach (var late in opened) late.item?.Dispose();
            return;
        }

        Loading = false;
        var good = opened.Where(o => o.item != null).Select(o => o.item!).ToList();
        foreach (var bad in opened.Where(o => o.error != null)) Say($"{Path.GetFileName(bad.path)} açılamadı: {bad.error}", true);
        if (good.Count == 0) return;

        if (slot is { } at && at < Items.Count)
        {
            var list = Session.Items.ToList();
            list[at] = good[0];
            Session.SetItems(list);
        }
        else if (replace)
        {
            Session.Playing = false;
            Session.SetItems(good);
            Session.Seek(0);
            View.Fit = true;
        }
        else Session.SetItems([.. Session.Items, .. good]);

        foreach (var item in good) item.StartScan();
        if (!Settings.MouseHint && Message.Length == 0)
        {
            Settings.MouseHint = true;
            Say("Tekerlek yakınlaştırır, sürükleyince görüntü kayar. Sağ tuşu basılı tutunca mercek açılır.", slow: true);
        }

        Settings.Remember([.. Session.Items.Select(i => i.Path)]);
        Settings.Save();
    }

    [RelayCommand]
    private void Remove(MediaItem item) => Session.SetItems(Session.Items.Where(i => i != item));

    [RelayCommand]
    private void MakeReference(MediaItem item)
    {
        var shift = item.Offset;
        var list = Session.Items.OrderBy(i => i == item ? 0 : 1).ToList();
        // Hizalama korunur: yeni A'nın kaydırması sıfır olur, ötekiler ona göre yeniden yazılır.
        foreach (var i in list) i.Offset -= shift;
        Session.SetItems(list);
    }

    [RelayCommand]
    private void CloseAll()
    {
        Session.Playing = false;
        Session.SetItems([]);
    }

    [RelayCommand] private void TogglePlay() { if (HasVideo) Session.Playing = !Session.Playing; }
    [RelayCommand] private void Step(string frames) => Session.Step(int.Parse(frames));
    [RelayCommand] private void Keyframe(string direction) => Session.JumpKeyframe(int.Parse(direction));

    public void Dispose()
    {
        Measure.Cancel();
        Settings.Save();
        Session.Dispose();
    }
}
