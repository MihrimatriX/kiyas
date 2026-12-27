using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Kiyas.App.Views;

namespace Kiyas.App.Controls;

/// <summary>İkiye bölünmüş kare: solda A, sağda B rengi.</summary>
public sealed class Logo : Control
{
    public override void Render(DrawingContext context)
    {
        double w = Bounds.Width, h = Bounds.Height, r = w * 0.22;
        using (context.PushClip(new Rect(0, 0, w * 0.46, h))) context.DrawRectangle(FileColors.Brush(0), null, new RoundedRect(new Rect(0, 0, w, h), r));
        using (context.PushClip(new Rect(w * 0.54, 0, w * 0.46, h))) context.DrawRectangle(FileColors.Brush(1), null, new RoundedRect(new Rect(0, 0, w, h), r));
    }
}
