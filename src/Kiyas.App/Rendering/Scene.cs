using Avalonia;
using Kiyas.Core;

namespace Kiyas.App.Rendering;

public enum ChannelView { Rgb, Luma, Cb, Cr }
public enum LayerKind { Image, Difference, Heat }

/// <summary>Çizilecek bir katman: hangi doku, ekranın neresine, hangi ölçekle.</summary>
/// <param name="Source">Dosya sırası (0 = A). Fark katmanında A ile karşılaştırılan dosya.</param>
/// <param name="Clip">Ekran pikseli olarak görünür bölge.</param>
/// <param name="X">Dokunun sol üst köşesinin ekrandaki yeri.</param>
public readonly record struct Layer(LayerKind Kind, int Source, PixelRect Clip, double X, double Y, double ScaleX, double ScaleY, bool Grid);

public sealed class SceneSource(VideoFrame frame, ColorInfo color, Orientation orientation, Placement placement)
{
    public VideoFrame Frame { get; } = frame;
    public ColorInfo Color { get; } = color;
    public Orientation Orientation { get; } = orientation;
    /// <summary>A'nın görüntü alanındaki yeri; fark hesabında kullanılır.</summary>
    public Placement Placement { get; } = placement;
}

/// <summary>Arayüz iş parçacığında kurulan, çizim iş parçacığında kullanılan değişmez görüntü tarifi.</summary>
public sealed class Scene : IDisposable
{
    private int _disposed;
    public required SceneSource?[] Sources { get; init; }
    public required Layer[] Layers { get; init; }
    public ChannelView Channel { get; init; }
    public bool ToneMap { get; init; } = true;
    public bool LumaOnly { get; init; }
    public double Gain { get; init; } = 1;
    public double Exposure { get; init; } = 1;
    public double Gamma { get; init; } = 1;
    /// <summary>Bu ölçekten itibaren pikseller yumuşatılmaz.</summary>
    public double NearestFrom { get; init; } = 2;
    public List<Capture> Captures { get; } = [];

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        foreach (var s in Sources) s?.Frame.Release();
    }
}

/// <summary>Ekran kartından geri okunacak bir görüntü. Source -1 ise görünümün kendisi.</summary>
public sealed class Capture(int source)
{
    private readonly TaskCompletionSource<CapturedImage> _done = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public int Source { get; } = source;
    public Task<CapturedImage> Result => _done.Task;
    internal void Complete(CapturedImage image) => _done.TrySetResult(image);
    internal void Fail(Exception e) => _done.TrySetException(e);
}

public sealed record CapturedImage(byte[] Rgba, int Width, int Height);
