using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Kiyas.App.Controls;
using Kiyas.App.Services;
using Kiyas.Core;
using Orientation = Avalonia.Layout.Orientation;

namespace Kiyas.App.Views;

/// <summary>Zaman kaydırması (elle ya da kendiliğinden) ve farklı en boy oranlarının üst üste oturtulması.</summary>
public sealed class AlignPanel : UserControl
{
    /// <summary>Bunun altındaki güvende bulunan kayma uygulanmaz.</summary>
    private const double Trusted = 0.12;

    private readonly MainModel _model;
    private readonly StackPanel _body = new() { Margin = new Thickness(16, 14, 16, 20), Spacing = 14 };
    private readonly Dictionary<MediaItem, (string Text, bool Bad)> _notes = [];
    private CancellationTokenSource? _search;
    private MediaItem? _searching;

    public AlignPanel(MainModel model)
    {
        _model = model;
        Content = new ScrollViewer { Content = _body };
        model.Session.ItemsChanged += () =>
        {
            _search?.Cancel();
            foreach (var gone in _notes.Keys.Except(model.Session.Items).ToList()) _notes.Remove(gone);
            Build();
        };
        Build();
    }

    public void Shift(MediaItem item, int frames)
    {
        if (item.IsImage || item.Index == 0) return;
        var step = item.Source.FrameDuration;
        Set(item, (Math.Round(item.Offset / step) + frames) * step);
        _notes.Remove(item);
        Build();
    }

    private void Set(MediaItem item, double offset)
    {
        item.Offset = Math.Abs(offset) < 1e-6 ? 0 : Math.Clamp(offset, -item.Source.Duration, item.Source.Duration);
        _model.Session.Refresh();
    }

    public async Task Find(MediaItem item)
    {
        if (_searching != null || _model.Session.A is not { IsImage: false } a || item.IsImage) return;
        using var stop = _search = new CancellationTokenSource();
        _searching = item;
        _notes.Remove(item);
        Build();
        MediaSide sideA = new(a.Path, a.Shape, a.Turn), sideB = new(item.Path, item.Shape, item.Turn);
        var around = _model.Session.Position;
        try
        {
            var found = await AutoAlign.Find(sideA, sideB, item.Fit, around, item.Offset, 5, stop.Token);
            // Yakında yoksa daha geniş ara: başına tanıtım eklenmiş ya da kesilmiş kopyalar.
            if (found.Confidence < Trusted) found = await AutoAlign.Find(sideA, sideB, item.Fit, around, item.Offset, 30, stop.Token);
            if (stop.IsCancellationRequested || !_model.Session.Items.Contains(item)) return;
            if (found.Confidence < Trusted) _notes[item] = ("Emin olunacak bir eşleşme bulunamadı, bir şey değiştirilmedi. Hareketli bir sahneye gidip yeniden dene.", true);
            else
            {
                Set(item, found.Offset);
                _notes[item] = (Math.Abs(found.Offset) < 1e-6 ? "Zaten hizalı." : "Hizalandı. İçerik eşleşmesi: %" + Format.Number(found.Confidence * 100, "0"), false);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception e) when (e is MediaException or IOException or UnauthorizedAccessException) { _notes[item] = (e.Message, true); }
        finally
        {
            _searching = null;
            _search = null;
            Build();
        }
    }

    private void Build()
    {
        _body.Children.Clear();
        var items = _model.Session.Items;
        if (items.Count < 2)
        {
            _body.Children.Add(Ui.Text("Hizalamak için ikinci bir dosya aç.", "dim"));
            return;
        }

        var a = items[0];
        foreach (var item in items.Skip(1))
        {
            var card = Ui.Card(Ui.Lettered(item.Index, item.Letter, item.Name));
            var stack = (StackPanel)card.Child!;
            if (!a.IsImage && !item.IsImage) Time(stack, item);
            Placement(stack, a, item);
            _body.Children.Add(card);
        }

        if (items.Skip(1).Any(i => !i.IsImage) && !a.IsImage)
            _body.Children.Add(Ui.Text("Artı değer, aynı anda dosyanın daha ileri bir karesini gösterir. Klavyeden: Alt+Sol, Alt+Sağ. Ölçümler bu hizalamayı kullanır.", "dim", "small"));
    }

    private void Time(StackPanel stack, MediaItem item)
    {
        var step = item.Source.FrameDuration;
        var frames = (int)Math.Round(item.Offset / step);
        var sign = item.Offset > 0 ? "+" : "";
        var busy = _searching != null;
        var value = new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center, Children =
            {
                new TextBlock { Text = $"{(frames > 0 ? "+" : "")}{frames} kare", FontWeight = FontWeight.SemiBold, FontSize = 14, HorizontalAlignment = HorizontalAlignment.Center },
                new TextBlock { Text = $"{sign}{Format.Number(item.Offset, "0.000")} sn", Classes = { "dim", "small" }, HorizontalAlignment = HorizontalAlignment.Center },
            },
        };
        Button Move(string text, int by, string tip)
        {
            var b = Ui.Button(text, () => Shift(item, by), "plain", tip);
            b.Padding = new Thickness(0);
            b.Width = 44;
            b.IsEnabled = !busy;
            return b;
        }

        var left = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, Children = { Move("−10", -10, "10 kare geri"), Move("−1", -1, "1 kare geri") } };
        var right = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, Children = { Move("+1", 1, "1 kare ileri"), Move("+10", 10, "10 kare ileri") } };
        Grid.SetColumn(value, 1);
        Grid.SetColumn(right, 2);
        stack.Children.Add(new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), Children = { left, value, right } });

        var searching = _searching == item;
        var find = Ui.Button(searching ? "Aranıyor, durdur" : "Kendiliğinden hizala", () => { if (searching) _search?.Cancel(); else _ = Find(item); }, "plain", "Bulunduğun andaki 4 saniyeyi bu dosyada arar");
        find.HorizontalAlignment = HorizontalAlignment.Stretch;
        find.IsEnabled = searching || !busy;
        var reset = Ui.Button("Sıfırla", () => { Set(item, 0); _notes.Remove(item); Build(); });
        reset.IsEnabled = item.Offset != 0 && !busy;
        Grid.SetColumn(reset, 1);
        stack.Children.Add(new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 6, Children = { find, reset } });
        if (searching) stack.Children.Add(new ProgressBar { IsIndeterminate = true, Height = 3, MinHeight = 3 });
        if (_notes.TryGetValue(item, out var note))
        {
            var text = Ui.Text(note.Text, "small");
            text.Foreground = Ui.Brush(note.Bad ? "Warning" : "Success");
            stack.Children.Add(text);
        }
    }

    private void Placement(StackPanel stack, MediaItem a, MediaItem item)
    {
        if (Math.Abs(a.Shape.Aspect / item.Shape.Aspect - 1) < 0.006)
        {
            var same = a.Shape.Width == item.Shape.Width && a.Shape.Height == item.Shape.Height;
            stack.Children.Add(Ui.Text(same ? "Görüntü alanı A ile birebir aynı." : $"{item.Shape.Width} × {item.Shape.Height}, A'nın boyutunda gösteriliyor.", "dim", "small"));
            return;
        }

        var place = Fitting.Fit(a.Shape, item.Shape, item.Fit);
        stack.Children.Add(Ui.Row("Yerleşim", Ui.Choice(190, item.Fit, v => { item.Fit = v; _model.Session.Refresh(); _model.View.Touch(); Build(); },
            ("Kendiliğinden", FitMode.Auto), ("Genişlikler eşit", FitMode.Width), ("Yükseklikler eşit", FitMode.Height))));
        double cutX = 1 - place.Width / a.Shape.DisplayWidth, cutY = 1 - place.Height / a.Shape.DisplayHeight;
        var what = cutY > 0.004 && cutX < 0.004 ? $"A'nın üstünden ve altından toplam %{Format.Number(cutY * 100, "0.#")} kırpılmış sayıldı."
            : cutX > 0.004 && cutY < 0.004 ? $"A'nın yanlarından toplam %{Format.Number(cutX * 100, "0.#")} kırpılmış sayıldı."
            : "Dosya A'nın alanına ortalandı.";
        stack.Children.Add(Ui.Text($"En boy oranı farklı ({item.Shape.Width} × {item.Shape.Height}). {what}", "dim", "small"));
    }
}
