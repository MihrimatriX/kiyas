using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Kiyas.App.Services;
using Kiyas.App.Views;

namespace Kiyas.App.Controls;

/// <summary>Başlıktaki dosya düğmesi: harfi, adı, codec ve boyutu; tıklayınca dosya işlemleri.</summary>
public sealed class FileChip : UserControl
{
    public static readonly StyledProperty<MediaItem?> ItemProperty = AvaloniaProperty.Register<FileChip, MediaItem?>(nameof(Item));
    public MediaItem? Item { get => GetValue(ItemProperty); set => SetValue(ItemProperty, value); }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == ItemProperty) Build();
    }

    private void Build()
    {
        if (Item is not { } item) return;
        var letter = new TextBlock { FontWeight = FontWeight.Bold, VerticalAlignment = VerticalAlignment.Center };
        void Mark()
        {
            letter.Text = item.Letter;
            letter.Foreground = FileColors.Brush(item.Index);
        }

        Mark();
        item.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(MediaItem.Letter)) Mark(); };
        var name = new TextBlock { Text = item.Name, MaxWidth = 190, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        var facts = new TextBlock { Text = $"{item.Info.Codec} · {Format.Size(item.Info.FileSize)}", Classes = { "dim", "small" }, VerticalAlignment = VerticalAlignment.Center };
        var button = new Button
        {
            Classes = { "tool" }, Height = 30,
            Background = (IBrush)Application.Current!.FindResource("Card")!,
            Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { letter, name, facts } },
        };
        ToolTip.SetTip(button, item.Path);
        var menu = new MenuFlyout { Placement = PlacementMode.BottomEdgeAlignedLeft };
        menu.Opening += (_, _) =>
        {
            menu.Items.Clear();
            var window = (MainWindow)TopLevel.GetTopLevel(this)!;
            var model = (MainModel)window.DataContext!;
            void Add(string text, Action act, bool enabled = true)
            {
                var entry = new MenuItem { Header = text, IsEnabled = enabled };
                entry.Click += (_, _) => act();
                menu.Items.Add(entry);
            }

            Add("Başka dosyayla değiştir…", () => window.Replace(item.Index));
            Add("A (referans) yap", () => model.MakeReferenceCommand.Execute(item), item.Index > 0);
            Add("Klasörde göster", () => Shell.Reveal(item.Path));
            Add("Kapat", () => model.RemoveCommand.Execute(item));
        };
        button.Flyout = menu;
        Content = button;
    }
}
