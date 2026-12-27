using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Kiyas.App.Controls;
using Kiyas.App.Services;
using Kiyas.Core;
using Orientation = Avalonia.Layout.Orientation;

namespace Kiyas.App.Views;

/// <summary>Kalite ölçümü: ayarlar, ilerleme, özet tablo, en kötü anlar ve tek kare puanları.</summary>
public sealed class MeasurePanel : UserControl
{
    private readonly MainModel _model;
    private readonly StackPanel _options = new() { Spacing = 10 }, _results = new() { Spacing = 14 };
    private readonly ProgressBar _bar = new() { Minimum = 0, Maximum = 1, Height = 4, MinHeight = 4 };
    private readonly TextBlock _status = Ui.Text("", "dim", "small");
    private readonly StackPanel _progress;
    private readonly Button _run, _cancel;
    private readonly CheckBox _loop = new() { Content = "Yalnız işaretli aralığı ölç", IsChecked = true };
    private readonly Border _videoCard, _stillCard;
    private readonly TextBlock _hint = Ui.Text("Ölçmek için ikinci bir dosya aç. A özgün dosya sayılır; ötekiler ona göre puanlanır.", "dim");
    private MediaItem? _worstOf;
    private GraphKind _worstBy = GraphKind.Vmaf;

    public MeasurePanel(MainModel model)
    {
        _model = model;
        var settings = model.Settings;
        var hasVmaf = Measurement.HasVmaf;
        _run = Ui.Button("Ölç", () => _ = model.Measure.Run(_loop.IsVisible && _loop.IsChecked == true), "accent");
        _run.HorizontalAlignment = HorizontalAlignment.Stretch;
        _cancel = Ui.Button("Durdur", model.Measure.Cancel);
        _cancel.HorizontalAlignment = HorizontalAlignment.Stretch;
        _progress = new StackPanel { Spacing = 8, Children = { _status, _bar } };

        var modelBox = Ui.Choice(178, settings.VmafModel, v => settings.VmafModel = v,
            ("Boyuta göre", "auto"), ("1080p, televizyon", "vmaf_v0.6.1"), ("1080p, NEG", "vmaf_v0.6.1neg"), ("4K", "vmaf_4k_v0.6.1"), ("4K, NEG", "vmaf_4k_v0.6.1neg"));
        ToolTip.SetTip(modelBox, "NEG, keskinleştirmeyle puan şişirmeyi saymaz: kodlayıcıları birbiriyle kıyaslarken bunu seç.");
        var stepBox = Ui.Choice(178, settings.VmafStep, v => settings.VmafStep = v, ("Her kare", 1), ("2 karede bir", 2), ("5 karede bir", 5), ("10 karede bir", 10));
        var vmafRows = new StackPanel { Spacing = 8, Children = { Ui.Row("Model", modelBox), Ui.Row("Sıklık", stepBox) }, IsVisible = settings.Vmaf && hasVmaf };
        var vmaf = new CheckBox { Content = "VMAF hesapla (en yavaşı)", IsChecked = settings.Vmaf && hasVmaf, IsEnabled = hasVmaf };
        vmaf.IsCheckedChanged += (_, _) => vmafRows.IsVisible = settings.Vmaf = vmaf.IsChecked == true;
        _options.Children.AddRange([vmaf, vmafRows]);
        if (!hasVmaf) _options.Children.Add(Ui.Text("Bu FFmpeg derlemesinde VMAF yok; PSNR ve SSIM ölçülür.", "dim", "small"));

        _videoCard = Ui.Card(Ui.Text("Bütün video", "head"), _options, _loop, _run, _progress, _cancel);
        _stillCard = Ui.Card();
        Content = new ScrollViewer { Content = new StackPanel { Margin = new Thickness(16, 14, 16, 20), Spacing = 14, Children = { _hint, _videoCard, _results, _stillCard } } };

        model.Measure.Changed += Update;
        model.Session.ItemsChanged += Update;
        model.Session.PropertyChanged += (_, e) => { if (e.PropertyName is nameof(Session.LoopStart) or nameof(Session.LoopEnd)) UpdateLoop(); };
        UpdateLoop();
        Update();
    }

    private void UpdateLoop() => _loop.IsVisible = (_model.Session.LoopStart != null || _model.Session.LoopEnd != null) && !_model.Measure.Running;

    private int _shownResults = -1;

    private void Update()
    {
        var measure = _model.Measure;
        var items = _model.Session.Items;
        var video = items.Count > 1 && !items[0].IsImage && items.Skip(1).Any(i => !i.IsImage);
        _hint.IsVisible = items.Count < 2;
        _videoCard.IsVisible = video;
        var running = measure.Running;
        _run.IsVisible = _options.IsVisible = !running;
        _progress.IsVisible = running || measure.Error != null;
        _bar.IsVisible = _cancel.IsVisible = running;
        UpdateLoop();
        if (running && measure.RunningItem is { } item)
        {
            _bar.Value = measure.Progress;
            _status.Text = $"{item.Letter} ölçülüyor: %{measure.Progress * 100:0}" + (measure.Speed > 0 ? $", saniyede {Format.Number(measure.Speed, measure.Speed < 10 ? "0.0" : "0")} kare" : "");
            _status.Foreground = Ui.Brush("Text3");
        }
        else if (measure.Error != null)
        {
            _status.Text = measure.Error;
            _status.Foreground = Ui.Brush("Warning");
        }

        _run.Content = measure.Results.Count > 0 ? "Yeniden ölç" : "Ölç";
        var stamp = measure.Results.Aggregate(17, (h, r) => HashCode.Combine(h, r.Key, r.Value)) + (running ? 1 : 0);
        if (stamp != _shownResults) { _shownResults = stamp; BuildResults(); }
        BuildStill();
    }

    private void BuildResults()
    {
        _results.Children.Clear();
        var results = _model.Measure.Results.OrderBy(r => r.Key.Index).ToList();
        _results.IsVisible = results.Count > 0;
        if (results.Count == 0) return;

        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*," + string.Join(",", results.Select(_ => "Auto"))) };
        var row = 0;
        void Cell(Control control, int column)
        {
            Grid.SetRow(control, row);
            Grid.SetColumn(control, column);
            grid.Children.Add(control);
        }

        void Row(string label, Func<MeasureResult, double> value, string pattern, bool strong = false, bool higher = true)
        {
            grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            var name = Ui.Text(label, strong ? [] : ["dim", "small"]);
            name.Margin = new Thickness(strong ? 0 : 10, strong ? 7 : 3, 0, 3);
            Cell(name, 0);
            var values = results.Select(r => value(r.Value)).ToArray();
            var best = values.Where(v => !double.IsNaN(v)).DefaultIfEmpty(double.NaN).Max();
            for (var i = 0; i < values.Length; i++)
                Cell(new TextBlock
                {
                    Text = double.IsNaN(values[i]) ? "" : double.IsInfinity(values[i]) ? "∞ aynı" : Format.Number(values[i], pattern), FontSize = strong ? 13 : 12,
                    FontWeight = results.Count > 1 && values[i] == best && strong ? FontWeight.Bold : strong ? FontWeight.SemiBold : FontWeight.Normal,
                    Foreground = Ui.Brush(strong ? "Text" : "Text2"), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(18, 3, 0, 3),
                }, i + 1);
            row++;
        }

        grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
        for (var i = 0; i < results.Count; i++)
            Cell(new TextBlock { Text = results[i].Key.Letter, Foreground = FileColors.Brush(results[i].Key.Index), FontWeight = FontWeight.Bold, HorizontalAlignment = HorizontalAlignment.Right }, i + 1);
        row++;
        if (results.Any(r => r.Value.Vmaf is { Count: > 0 }))
        {
            Row("VMAF ortalama", r => r.Vmaf?.Mean ?? double.NaN, "0.00", true);
            Row("Harmonik ortalama", r => r.Vmaf?.Harmonic ?? double.NaN, "0.00");
            Row("En kötü %1", r => r.Vmaf?.Low1 ?? double.NaN, "0.00");
            Row("En kötü kare", r => r.Vmaf?.Min ?? double.NaN, "0.00");
        }

        Row("PSNR (dB)", r => r.Psnr.Mean, "0.00", true);
        Row("En kötü kare", r => r.Psnr.Min, "0.00");
        Row("SSIM", r => r.Ssim.Mean, "0.0000", true);
        Row("En kötü kare", r => r.Ssim.Min, "0.0000");

        var card = Ui.Card(Ui.Text("Sonuç", "head"));
        var stack = (StackPanel)card.Child!;
        foreach (var (item, result) in results)
            if (result.Vmaf is { Count: > 0 } vmaf)
                stack.Children.Add(Ui.Lettered(item.Index, item.Letter, $"VMAF {Format.Number(vmaf.Mean, "0.0")}, {MeasureModel.Word(vmaf.Mean)}" + SizeShare(item)));
        stack.Children.Add(grid);
        var lines = results.SelectMany(r => r.Value.Notes).ToList();
        if (results[0].Value.Model is { } used) lines.Insert(0, $"Model: {used}. {results[0].Value.Frames.Length} kare, {Format.Number(results.Sum(r => r.Value.Seconds), "0")} saniyede ölçüldü.");
        stack.Children.Add(Ui.Notes(lines));
        var csv = Ui.Button("Kare kare CSV olarak kaydet…", SaveCsv);
        stack.Children.Add(csv);
        _results.Children.Add(card);
        _results.Children.Add(Worst(results));
    }

    private string SizeShare(MediaItem item)
    {
        var a = _model.Session.A!.Info.FileSize;
        return a > 0 ? $", boyutu %{Format.Number(item.Info.FileSize * 100.0 / a, item.Info.FileSize < a / 100 ? "0.0" : "0")}" : "";
    }

    private Control Worst(List<KeyValuePair<MediaItem, MeasureResult>> results)
    {
        if (_worstOf == null || results.All(r => r.Key != _worstOf)) _worstOf = results[0].Key;
        var result = results.First(r => r.Key == _worstOf).Value;
        var by = _worstBy == GraphKind.Vmaf && result.Vmaf is not { Count: > 0 } ? GraphKind.Ssim : _worstBy;
        Func<FrameScore, double> value = by switch { GraphKind.Vmaf => f => f.Vmaf, GraphKind.Psnr => f => f.Psnr, _ => f => f.Ssim };
        var pattern = by == GraphKind.Ssim ? "0.0000" : "0.0";

        var tabs = new StackPanel { Orientation = Orientation.Horizontal };
        void Tab(string name, bool on, IBrush? color, Action click)
        {
            var b = new RadioButton { Classes = { "segment" }, Content = name, IsChecked = on, GroupName = Guid.NewGuid().ToString("N"), Height = 26, Padding = new Thickness(9, 0) };
            if (color != null) b.Foreground = color;
            b.Click += (_, _) => { click(); BuildResults(); };
            tabs.Children.Add(b);
        }

        if (results.Count > 1) foreach (var (item, _) in results) Tab(item.Letter, item == _worstOf, FileColors.Brush(item.Index), () => _worstOf = item);
        else
        {
            if (result.Vmaf is { Count: > 0 }) Tab("VMAF", by == GraphKind.Vmaf, null, () => _worstBy = GraphKind.Vmaf);
            Tab("SSIM", by == GraphKind.Ssim, null, () => _worstBy = GraphKind.Ssim);
            Tab("PSNR", by == GraphKind.Psnr, null, () => _worstBy = GraphKind.Psnr);
        }

        var list = new UniformGrid { Columns = 2, ColumnSpacing = 6, RowSpacing = 6 };
        foreach (var frame in Measurement.Worst(result.Frames, value, 12))
        {
            var line = new Grid
            {
                ColumnDefinitions = new ColumnDefinitions("*,Auto"),
                Children = { new TextBlock { Text = Format.Time(frame.Time) }, new TextBlock { Text = Format.Number(value(frame), pattern), FontWeight = FontWeight.SemiBold, [Grid.ColumnProperty] = 1 } },
            };
            var button = new Button { Classes = { "tool" }, Background = Ui.Brush("Surface"), Content = line, Padding = new Thickness(8, 0), HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch };
            button.Click += (_, _) =>
            {
                _model.Session.Playing = false;
                if (_worstOf is { } item && item.Index > 0) _model.View.Against = item.Index;
                _model.Session.Seek(frame.Time);
            };
            list.Children.Add(button);
        }

        return Ui.Card(new Grid { Children = { new TextBlock { Text = "En kötü anlar", Classes = { "head" }, VerticalAlignment = VerticalAlignment.Center }, new Border { Child = tabs, HorizontalAlignment = HorizontalAlignment.Right } } }, list,
            Ui.Text("Bir ana basınca bütün dosyalar oraya gider.", "dim", "small"));
    }

    private void BuildStill()
    {
        var items = _model.Session.Items;
        var measure = _model.Measure;
        _stillCard.IsVisible = items.Count > 1;
        if (items.Count < 2) return;
        var image = !_model.Session.HasVideo;
        var stack = (StackPanel)_stillCard.Child!;
        stack.Children.Clear();
        stack.Children.Add(Ui.Text(image ? "Resim kalitesi" : "Ekrandaki kare", "head"));
        foreach (var item in items.Skip(1))
        {
            if (!measure.Stills.TryGetValue(item, out var score)) continue;
            var numbers = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*,*") };
            void Number(int column, string name, string value)
            {
                var box = new StackPanel { Spacing = 1, Children = { Ui.Text(value), Ui.Text(name, "dim", "small") } };
                ((TextBlock)box.Children[0]).FontSize = 17;
                ((TextBlock)box.Children[0]).FontWeight = FontWeight.SemiBold;
                Grid.SetColumn(box, column);
                numbers.Children.Add(box);
            }

            Number(0, "SSIMULACRA2", Format.Number(score.Ssimulacra2, "0.0"));
            Number(1, "SSIM", Format.Number(score.Ssim, "0.0000"));
            Number(2, "PSNR", double.IsInfinity(score.Psnr) ? "∞" : Format.Number(score.Psnr, "0.0") + " dB");
            stack.Children.Add(new StackPanel { Spacing = 6, Children = { Ui.Lettered(item.Index, item.Letter, double.IsInfinity(score.Psnr) ? "A ile birebir aynı" : MeasureModel.StillWord(score.Ssimulacra2) + (image ? SizeShare(item) : "")), numbers } });
            if (score.Notes.Count > 0) stack.Children.Add(Ui.Notes(score.Notes));
        }

        if (measure.MeasuringStill) stack.Children.Add(Ui.Text("Hesaplanıyor…", "dim", "small"));
        else if (!image && measure.Stills.Count == 0)
        {
            stack.Children.Add(Ui.Button("Bu kareyi ölç", () => _ = measure.MeasureStill()));
            stack.Children.Add(Ui.Text("SSIMULACRA2, tek karede gözün gördüğüne PSNR ve SSIM'den daha yakındır.", "dim", "small"));
        }
        else if (image) stack.Children.Add(Ui.Text("SSIMULACRA2: 90 üstü fark görülmez, 70 yüksek, 50 orta kalite.", "dim", "small"));
    }

    private async void SaveCsv()
    {
        if (TopLevel.GetTopLevel(this) is not { } top) return;
        var name = Path.GetFileNameWithoutExtension(_model.Session.Items[^1].Name) + "_olcum.csv";
        var file = await top.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions { Title = "Ölçümü kaydet", SuggestedFileName = name, DefaultExtension = "csv", FileTypeChoices = [new FilePickerFileType("CSV") { Patterns = ["*.csv"] }] });
        if (file?.TryGetLocalPath() is not { } path) return;
        try
        {
            await File.WriteAllTextAsync(path, _model.Measure.Csv());
            _model.Say($"Kaydedildi: {Path.GetFileName(path)}");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { _model.Say($"Kaydedilemedi: {e.Message}", true); }
    }
}
