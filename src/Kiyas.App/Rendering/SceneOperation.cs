using Avalonia;
using Avalonia.Media;
using Avalonia.OpenGL;
using Avalonia.Rendering.SceneGraph;
using Avalonia.Skia;
using SkiaSharp;

namespace Kiyas.App.Rendering;

/// <summary>Çizim iş parçacığında yaşayan durum: ekran kartı kaynakları ve son çizilen sahne.</summary>
internal sealed class RenderSurface
{
    public Renderer? Renderer;
    public IGlContext? Context;
    public Scene? Drawn;
    public PixelSize DrawnSize;
    public uint Texture;
    public string? Failure;
    public event Action? StatusChanged;
    public void Changed() => StatusChanged?.Invoke();
}

/// <summary>
/// Sahneyi Avalonia'nın kendi ekran kartı bağlamında çizer. Ayrı bir pencere ya da paylaşılan doku gerekmediği için
/// arayüz öğeleri görüntünün üstüne sorunsuz biner.
/// </summary>
internal sealed class SceneOperation(RenderSurface surface, Scene scene, Rect bounds, PixelSize size) : ICustomDrawOperation
{
    public Rect Bounds => bounds;
    public bool HitTest(Point p) => bounds.Contains(p);
    public bool Equals(ICustomDrawOperation? other) => ReferenceEquals(this, other);
    public void Dispose() => scene.Dispose();

    public void Render(ImmediateDrawingContext context)
    {
        if (context.TryGetFeature<ISkiaSharpApiLeaseFeature>() is not { } feature) return;
        using var lease = feature.Lease();
        if (surface.Failure != null || size.Width < 1 || size.Height < 1) return;
        try
        {
            if (!ReferenceEquals(surface.Drawn, scene) || surface.DrawnSize != size)
            {
                using var api = lease.TryLeasePlatformGraphicsApi();
                if (api?.Context is not IGlContext gl)
                {
                    Fail("Ekran kartı sürücüsü kullanılamıyor. Sürücüyü güncelleyip yeniden dene.");
                    return;
                }

                if (surface.Renderer == null || !ReferenceEquals(surface.Context, gl))
                {
                    surface.Renderer = new Renderer(gl.GlInterface, gl.Version);
                    surface.Context = gl;
                    surface.Changed();
                }

                surface.Texture = surface.Renderer.Render(scene, size.Width, size.Height);
                surface.Drawn = scene;
                surface.DrawnSize = size;
            }

            lease.GrContext!.ResetContext();
            using var backend = new GRBackendTexture(size.Width, size.Height, false, new GRGlTextureInfo(Gl.Texture2D, surface.Texture, Gl.Rgba8));
            using var image = SKImage.FromTexture(lease.GrContext, backend, GRSurfaceOrigin.TopLeft, SKColorType.Rgba8888, SKAlphaType.Opaque);
            if (image == null) return;
            lease.SkCanvas.DrawImage(image, new SKRect(0, 0, size.Width, size.Height),
                new SKRect((float)bounds.X, (float)bounds.Y, (float)bounds.Right, (float)bounds.Bottom), new SKSamplingOptions(SKFilterMode.Nearest));
        }
        catch (Exception e) when (e is NotSupportedException or InvalidOperationException)
        {
            Fail(e.Message);
        }
    }

    private void Fail(string message)
    {
        surface.Failure = message;
        foreach (var capture in scene.Captures) capture.Fail(new InvalidOperationException(message));
        surface.Changed();
    }
}
