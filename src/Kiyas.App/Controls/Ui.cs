using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Layout;
using Avalonia.Media;

namespace Kiyas.App.Controls;

/// <summary>Kodla kurulan panellerin ortak yapı taşları.</summary>
internal static class Ui
{
    public static IBrush Brush(string key) => (IBrush)Application.Current!.FindResource(key)!;
    public static Geometry Shape(string key) => (Geometry)Application.Current!.FindResource(key)!;

    public static TextBlock Text(string text, params string[] classes)
    {
        var t = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap };
        foreach (var c in classes) t.Classes.Add(c);
        return t;
    }

    public static TextBlock Lettered(int index, string letter, string text)
    {
        var t = new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        t.Inlines!.Add(new Run(letter) { Foreground = Views.FileColors.Brush(index), FontWeight = FontWeight.Bold });
        t.Inlines.Add(new Run("  " + text));
        return t;
    }

    public static Button Button(string text, Action click, string kind = "plain", string? tip = null)
    {
        var b = new Button { Content = text, Classes = { kind } };
        b.Click += (_, _) => click();
        if (tip != null) ToolTip.SetTip(b, tip);
        return b;
    }

    public static Border Card(params Control[] children)
    {
        var stack = new StackPanel { Spacing = 10 };
        stack.Children.AddRange(children);
        return new Border { Classes = { "card" }, Child = stack };
    }

    /// <summary>Solda etiket, sağda denetim olan satır.</summary>
    public static Grid Row(string label, Control control)
    {
        var name = Text(label, "dim");
        name.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(control, 1);
        return new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Children = { name, control } };
    }

    public static Control Notes(IEnumerable<string> notes)
    {
        var stack = new StackPanel { Spacing = 6 };
        foreach (var note in notes.Distinct()) stack.Children.Add(Text(note, "dim", "small"));
        return stack;
    }

    public static ComboBox Choice<T>(double width, T current, Action<T> chosen, params (string Name, T Value)[] options)
    {
        var box = new ComboBox { Width = width };
        foreach (var (name, _) in options) box.Items.Add(new ComboBoxItem { Content = name });
        box.SelectedIndex = Math.Max(0, Array.FindIndex(options, o => Equals(o.Value, current)));
        box.SelectionChanged += (_, _) => { if (box.SelectedIndex >= 0) chosen(options[box.SelectedIndex].Value); };
        return box;
    }
}
