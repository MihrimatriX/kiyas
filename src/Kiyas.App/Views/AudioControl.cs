using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Kiyas.App.Controls;
using Kiyas.App.Services;
using Orientation = Avalonia.Layout.Orientation;

namespace Kiyas.App.Views;

/// <summary>Hangi dosyanın sesi çalsın ve ses düzeyi. Oynatırken dosya değiştirmek kodlanmış sesleri kıyaslamaya da yarar.</summary>
public sealed class AudioControl : UserControl
{
    private readonly Button _button = new() { Classes = { "tool" } };
    private readonly StackPanel _choices = new() { Spacing = 4 };
    private readonly TextBlock _note = Ui.Text("", "dim", "small");
    private readonly Slider _volume = new() { Minimum = 0, Maximum = 1, Width = 180 };
    private MainModel? _model;
    private MediaItem? _item;
    private bool _muted;

    public AudioPlayer? Player { get; private set; }

    public void Attach(MainModel model)
    {
        _model = model;
        IsVisible = false;
        if (!AudioPlayer.Available) return;
        Player = new AudioPlayer();
        _volume.Value = model.Settings.Volume;
        _volume.PropertyChanged += (_, e) => { if (e.Property == Avalonia.Controls.Primitives.RangeBase.ValueProperty) { model.Settings.Volume = _volume.Value; Sync(); } };
        Avalonia.Automation.AutomationProperties.SetName(_volume, "Ses düzeyi");
        _button.Flyout = new Flyout
        {
            Placement = PlacementMode.Top,
            Content = new StackPanel { Width = 250, Spacing = 12, Margin = new Thickness(4), Children = { Ui.Text("Çalan ses", "head"), _choices, Ui.Row("Ses düzeyi", _volume), _note } },
        };
        _button.Flyout.Opened += (_, _) => Update();
        ToolTip.SetTip(_button, "Ses (M: aç, kapat)");
        Content = _button;
        model.Session.ItemsChanged += () =>
        {
            if (_item == null || !model.Session.Items.Contains(_item)) _item = model.Session.Items.FirstOrDefault(i => i.Info.HasAudio && !i.IsImage);
            Update();
        };
        model.Session.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(Session.Position) or nameof(Session.Playing) or nameof(Session.Stalling) or nameof(Session.Waiting) or nameof(Session.Speed)) Sync();
            if (e.PropertyName is nameof(Session.Speed)) Update();
        };
        Update();
    }

    public void ToggleMute()
    {
        _muted = !_muted;
        Update();
    }

    public void Choose(int index)
    {
        _item = _model!.Session.Items[index];
        _muted = false;
        Update();
    }

    private void Sync()
    {
        if (_model == null || Player == null) return;
        var s = _model.Session;
        var item = _muted ? null : _item;
        var playing = item != null && s is { Playing: true, Stalling: false, Waiting: false } && Math.Abs(s.Speed - 1) < 1e-6;
        Player.Sync(item?.Path, item?.Source.Origin ?? 0, s.Position + (item?.Offset ?? 0), playing, _model.Settings.Volume);
    }

    private void Update()
    {
        if (_model == null) return;
        var items = _model.Session.Items.Where(i => i.Info.HasAudio && !i.IsImage).ToList();
        IsVisible = items.Count > 0;
        if (items.Count == 0) { Sync(); return; }
        _choices.Children.Clear();
        void Add(Control content, bool on, Action choose)
        {
            var b = new RadioButton { Classes = { "segment" }, GroupName = "ses", Content = content, IsChecked = on, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left };
            b.Click += (_, _) => choose();
            _choices.Children.Add(b);
        }

        Add(Ui.Text("Kapalı"), _muted, () => { _muted = true; Update(); });
        foreach (var item in items) Add(Ui.Lettered(item.Index, item.Letter, item.Name), !_muted && item == _item, () => Choose(item.Index));
        _note.Text = Player?.Error ?? (Player?.Behind == true ? "Görüntü gerçek zamana yetişemiyor, ses o yüzden sustu." : Math.Abs(_model.Session.Speed - 1) > 1e-6 ? "Ses yalnız 1× hızda çalar." : "Oynatırken dosya değiştirerek sesleri de kıyaslayabilirsin.");
        var icon = new Icon { Data = Ui.Shape(_muted ? "IconMute" : "IconVolume") };
        _button.Content = _muted || _item == null ? icon : new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 5,
            Children = { icon, new TextBlock { Text = _item.Letter, Foreground = FileColors.Brush(_item.Index), FontWeight = FontWeight.Bold, VerticalAlignment = VerticalAlignment.Center } },
        };
        Sync();
    }

    public void Close() => Player?.Dispose();
}
