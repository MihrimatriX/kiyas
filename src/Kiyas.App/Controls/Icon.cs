using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media;

namespace Kiyas.App.Controls;

/// <summary>Bulunduğu yazının rengini alan çizgi simge.</summary>
public sealed class Icon : Control
{
    public static readonly StyledProperty<Geometry?> DataProperty = AvaloniaProperty.Register<Icon, Geometry?>(nameof(Data));
    public static readonly StyledProperty<bool> FilledProperty = AvaloniaProperty.Register<Icon, bool>(nameof(Filled));

    static Icon() => AffectsRender<Icon>(DataProperty, FilledProperty, TextElement.ForegroundProperty);

    public Geometry? Data { get => GetValue(DataProperty); set => SetValue(DataProperty, value); }
    public bool Filled { get => GetValue(FilledProperty); set => SetValue(FilledProperty, value); }

    public override void Render(DrawingContext context)
    {
        if (Data == null) return;
        var brush = GetValue(TextElement.ForegroundProperty);
        var scale = Bounds.Width / 16;
        using (context.PushTransform(Matrix.CreateScale(scale, scale)))
            context.DrawGeometry(Filled ? brush : null, new Pen(brush, 1.4, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round), Data);
    }
}
