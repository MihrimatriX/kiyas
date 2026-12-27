using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Kiyas.App.Services;
using Kiyas.Core;

namespace Kiyas.App.Views;

/// <summary>Dosyaların teknik özellikleri yan yana; A'dan ayrılan değerler parlak, aynı olanlar sönük.</summary>
public sealed class InfoPanel : UserControl
{
    private readonly MainModel _model;
    private readonly StackPanel _body = new() { Margin = new Thickness(16, 14, 16, 20), Spacing = 14 };
    private bool _queued;

    public InfoPanel(MainModel model)
    {
        _model = model;
        Content = new ScrollViewer { Content = _body };
        model.Session.ItemsChanged += () =>
        {
            foreach (var item in model.Session.Items)
                if (item.Scan is { } scan) { scan.Updated -= FromScan; scan.Updated += FromScan; }
            Build();
        };
        Build();
    }

    // Tarama arka planda çalışır; bildirimi arayüz iş parçacığına taşı.
    private void FromScan() => Dispatcher.UIThread.Post(Queue);

    private void Queue()
    {
        if (_queued) return;
        _queued = true;
        DispatcherTimer.RunOnce(() => { _queued = false; Build(); }, TimeSpan.FromMilliseconds(400));
    }

    private void Build()
    {
        _body.Children.Clear();
        var items = _model.Session.Items;
        if (items.Count == 0) return;
        var a = items[0];

        if (items.Count > 1)
        {
            var summary = new StackPanel { Spacing = 8 };
            foreach (var other in items.Skip(1))
            {
                if (a.Info.FileSize <= 0 || other.Info.FileSize <= 0) continue;
                var ratio = 1 - other.Info.FileSize / (double)a.Info.FileSize;
                var bigger = ratio < 0;
                summary.Children.Add(new StackPanel
                {
                    Spacing = 6,
                    Children =
                    {
                        Line(FileColors.Brush(other.Index), other.Letter, bigger
                            ? $"  A'dan %{Format.Number(-ratio * 100, "0")} büyük"
                            : $"  A'dan %{Format.Number(ratio * 100, ratio > 0.99 ? "0.0" : "0")} küçük", $"{Format.Size(a.Info.FileSize)} yerine {Format.Size(other.Info.FileSize)}"),
                        new SizeBar { Share = Math.Min(1, other.Info.FileSize / (double)a.Info.FileSize), Color = FileColors.Brush(other.Index), Height = 5 },
                    },
                });
            }

            if (summary.Children.Count > 0) _body.Children.Add(new Border { Classes = { "card" }, Child = summary });
        }

        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions((items.Count < 4 ? "96," : "82,") + string.Join(",", items.Select(_ => "*"))) };
        var row = 0;
        void Header()
        {
            grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            for (var i = 0; i < items.Count; i++)
            {
                var t = new TextBlock { Text = items[i].Letter, FontWeight = FontWeight.Bold, Foreground = FileColors.Brush(i), Margin = new Thickness(8, 0, 0, 6) };
                Grid.SetColumn(t, i + 1);
                grid.Children.Add(t);
            }

            row++;
        }

        void Section(string title)
        {
            grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            var t = new TextBlock { Text = title, Classes = { "head" }, Margin = new Thickness(0, row == 1 ? 0 : 14, 0, 4) };
            Grid.SetRow(t, row++);
            Grid.SetColumnSpan(t, items.Count + 1);
            grid.Children.Add(t);
        }

        void Row(string label, Func<MediaItem, string> value, bool mark = true)
        {
            // Dört dosyada sütun dar: sayı ile birim ayrı satıra inebilsin, "Mb/sn" bölünmesin.
            var values = items.Select(i => items.Count < 4 ? value(i) : value(i).Replace('\u00A0', ' ').Replace("/sn", "\u2060/\u2060sn")).ToArray();
            if (values.All(v => v.Length == 0)) return;
            grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            var name = new TextBlock { Text = label, Classes = { "dim", "small" }, Margin = new Thickness(0, 5), TextWrapping = TextWrapping.Wrap };
            Grid.SetRow(name, row);
            grid.Children.Add(name);
            for (var i = 0; i < items.Count; i++)
            {
                var differs = mark && items.Count > 1 && values.Any(v => v != values[0]);
                var t = new SelectableTextBlock
                {
                    Text = values[i].Length == 0 ? "yok" : values[i], FontSize = items.Count < 4 ? 12 : 11.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(8, 5, 0, 5),
                    Foreground = (IBrush)Application.Current!.FindResource(values[i].Length == 0 ? "Text3" : differs || items.Count == 1 ? "Text" : "Text3")!,
                    FontWeight = differs && i > 0 && values[i] != values[0] ? FontWeight.SemiBold : FontWeight.Normal,
                };
                Grid.SetRow(t, row);
                Grid.SetColumn(t, i + 1);
                grid.Children.Add(t);
            }

            row++;
        }

        if (items.Count > 1) Header(); else row = 1;
        if (items.Count == 1) grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
        Section("Görüntü");
        Row("Biçim", i => i.Info.Container);
        Row("Codec", i => i.Info.Codec);
        Row("Profil", i => string.Join(" · ", new[] { i.Info.Profile, i.Info.Level }.Where(s => s.Length > 0)));
        Row("Çözünürlük", i => $"{i.Shape.Width} × {i.Shape.Height}");
        Row("En boy", i => Math.Abs(i.Info.SampleAspect - 1) > 1e-3 && i.Info.SampleAspect > 0 ? $"piksel oranı {Format.Number(i.Info.SampleAspect, "0.###")}" : "");
        Row("Kare hızı", i => i.IsImage ? "" : $"{Format.Number(i.Info.FrameRate, "0.###")} fps");
        Row("Süre", i => i.IsImage ? "" : Format.Time(i.Source.Duration));
        Row("Bit derinliği", i => i.Info.BitDepth > 0 ? $"{i.Info.BitDepth} bit" : "");
        Row("Renk örneği", i => i.Info.Chroma);
        Row("Renk alanı", i => string.Join(" / ", new[] { i.Info.Matrix, i.Info.Transfer }.Where(s => s.Length > 0).Distinct()));
        Row("Aralık", i => i.Info.Range);
        Row("HDR", i => i.Info.Hdr);
        Row("Tarama", i => i.Info.Scan);

        if (items.Any(i => !i.IsImage))
        {
            Section("Bit hızı ve kareler");
            var scans = items.ToDictionary(i => i, i => i.Scan?.Summarize() ?? default);
            Row("Ortalama", i => i.IsImage ? "" : Format.Rate(scans[i].Bitrate > 0 && i.Scan!.Done ? scans[i].Bitrate : i.Info.VideoBitrate));
            Row("En yüksek", i => i.Scan is { Done: true } s ? Format.Rate(PacketScan.Bitrate(s.Entries).Rates.DefaultIfEmpty(0).Max()) : "");
            Row("Kare sayısı", i => i.Scan == null ? "" : i.Scan.Done ? scans[i].Frames.ToString("N0", Format.Culture) : $"sayılıyor, %{i.Scan.Progress * 100:0}");
            Row("I / P / B", i => i.Scan is { Done: true } && scans[i].I + scans[i].P + scans[i].B > 0 ? $"{scans[i].I} / {scans[i].P} / {scans[i].B}" : "");
            Row("Anahtar kare", i => i.Scan is { Done: true } && scans[i].Keys > 0 ? $"{scans[i].Keys} (ort. {Format.Number(scans[i].AverageGop, "0")} karede bir)" : "");
            Row("En büyük kare", i => i.Scan is { Done: true } ? Format.Size(scans[i].LargestFrame) : "");
            Row("Piksel başına", i => i.Scan is { Done: true } && scans[i].Bitrate > 0 && i.Info.FrameRate > 0
                ? $"{Format.Number(scans[i].Bitrate / i.Info.FrameRate / (i.Shape.Width * (double)i.Shape.Height), "0.000")} bit" : "");
        }

        if (items.Any(i => i.Info.HasAudio))
        {
            Section("Ses");
            Row("Codec", i => i.Info.AudioCodec);
            Row("Kanal", i => i.Info.AudioLayout);
            Row("Örnekleme", i => i.Info.AudioSampleRate > 0 ? $"{Format.Number(i.Info.AudioSampleRate / 1000.0, "0.#")} kHz" : "");
            Row("Bit hızı", i => Format.Rate(i.Info.AudioBitrate));
        }

        _body.Children.Add(grid);

        if (items.Any(i => i.Info.Encoder.Length > 0 || i.Info.EncoderSettings.Length > 0))
        {
            _body.Children.Add(new TextBlock { Text = "Kodlayıcı", Classes = { "head" } });
            foreach (var i in items.Where(i => i.Info.Encoder.Length > 0 || i.Info.EncoderSettings.Length > 0))
            {
                var box = new StackPanel { Spacing = 4, Children = { Line(FileColors.Brush(i.Index), i.Letter, "  " + i.Info.Encoder, "") } };
                if (i.Info.EncoderSettings.Length > 0)
                    box.Children.Add(new SelectableTextBlock { Text = i.Info.EncoderSettings.Replace(":", ": ").Replace(" / ", "  "), Classes = { "dim" }, FontSize = 11.5, TextWrapping = TextWrapping.Wrap });
                _body.Children.Add(new Border { Classes = { "card" }, Padding = new Thickness(12, 10), Child = box });
            }
        }
    }

    internal static Control Line(IBrush brush, string letter, string text, string right)
    {
        var left = new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis };
        left.Inlines!.Add(new Avalonia.Controls.Documents.Run(letter) { Foreground = brush, FontWeight = FontWeight.Bold });
        left.Inlines.Add(new Avalonia.Controls.Documents.Run(text) { FontWeight = FontWeight.SemiBold });
        var end = new TextBlock { Text = right, Classes = { "dim", "small" }, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(end, 1);
        return new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Children = { left, end } };
    }
}

public sealed class SizeBar : Control
{
    public double Share { get; init; }
    public IBrush? Color { get; init; }

    public override void Render(DrawingContext context)
    {
        var r = Bounds.Height / 2;
        context.DrawRectangle((IBrush)Application.Current!.FindResource("LineStrong")!, null, new RoundedRect(new Rect(Bounds.Size), r));
        context.DrawRectangle(Color, null, new RoundedRect(new Rect(0, 0, Math.Max(Bounds.Height, Bounds.Width * Share), Bounds.Height), r));
    }
}
