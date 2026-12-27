using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Kiyas.App.Controls;
using Kiyas.App.Services;

namespace Kiyas.App.Views;

/// <summary>Dosya açılmamışken görünen ekran: bırakma alanı ve son karşılaştırmalar.</summary>
public sealed class StartView : UserControl
{
    private readonly StackPanel _recent = new() { Spacing = 2 };
    public event Action? OpenRequested;
    public event Action<string[]>? RecentRequested;

    public StartView()
    {
        var open = new Button { Classes = { "accent" }, Content = "Dosyaları seç…", HorizontalAlignment = HorizontalAlignment.Center };
        open.Click += (_, _) => OpenRequested?.Invoke();
        var drop = new Border
        {
            Classes = { "card" }, Padding = new Thickness(32, 34), CornerRadius = new CornerRadius(14),
            Child = new StackPanel
            {
                Spacing = 14,
                Children =
                {
                    new Logo { Width = 40, Height = 40, HorizontalAlignment = HorizontalAlignment.Center },
                    new TextBlock { Text = "Karşılaştırılacak dosyaları buraya bırak", FontSize = 20, FontWeight = FontWeight.SemiBold, HorizontalAlignment = HorizontalAlignment.Center },
                    new TextBlock
                    {
                        Text = "Önce özgün dosya (A), sonra yeniden kodlanmış sürümler. En çok dört resim ya da video.",
                        Classes = { "dim" }, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, MaxWidth = 420, HorizontalAlignment = HorizontalAlignment.Center,
                    },
                    open,
                },
            },
        };
        Content = new ScrollViewer
        {
            Content = new StackPanel { Width = 620, Spacing = 22, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 40), Children = { drop, _recent } },
        };
    }

    public void ShowRecent(AppSettings settings)
    {
        _recent.Children.Clear();
        var known = settings.Recent.Where(r => r.All(File.Exists)).Take(5).ToList();
        if (known.Count == 0) return;
        _recent.Children.Add(new TextBlock { Text = "Son karşılaştırmalar", Classes = { "dim", "small" }, Margin = new Thickness(10, 0, 0, 6) });
        foreach (var files in known)
        {
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions(string.Join(",", files.Select(_ => "*"))) };
            for (var i = 0; i < files.Length; i++)
            {
                var part = new StackPanel
                {
                    Orientation = Orientation.Horizontal, Spacing = 8,
                    Children =
                    {
                        new TextBlock { Text = "ABCD"[i].ToString(), FontWeight = FontWeight.Bold, Foreground = FileColors.Brush(i) },
                        new TextBlock { Text = Path.GetFileName(files[i]), TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 560.0 / files.Length - 34 },
                    },
                };
                Grid.SetColumn(part, i);
                row.Children.Add(part);
            }

            var button = new Button { Classes = { "tool" }, Height = 38, Padding = new Thickness(10, 0), Content = row, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch };
            button.Click += (_, _) => RecentRequested?.Invoke(files);
            _recent.Children.Add(button);
        }
    }
}
