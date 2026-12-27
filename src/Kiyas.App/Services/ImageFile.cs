using Kiyas.App.Rendering;
using SkiaSharp;

namespace Kiyas.App.Services;

public static class ImageFile
{
    public static byte[] Encode(CapturedImage image, SKEncodedImageFormat format, int quality)
    {
        using var bitmap = new SKBitmap(new SKImageInfo(image.Width, image.Height, SKColorType.Rgba8888, SKAlphaType.Unpremul));
        System.Runtime.InteropServices.Marshal.Copy(image.Rgba, 0, bitmap.GetPixels(), image.Rgba.Length);
        using var data = bitmap.Encode(format, quality);
        return data.ToArray();
    }

    /// <summary>Çizim iş parçacığından gelen görüntünün üstüne Avalonia katmanını koyar.</summary>
    public static CapturedImage Merge(CapturedImage image, Avalonia.Media.Imaging.Bitmap layer)
    {
        using var stream = new MemoryStream();
        layer.Save(stream, new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
        stream.Position = 0;
        using var over = SKBitmap.Decode(stream);
        using var target = new SKBitmap(new SKImageInfo(image.Width, image.Height, SKColorType.Rgba8888, SKAlphaType.Premul));
        System.Runtime.InteropServices.Marshal.Copy(image.Rgba, 0, target.GetPixels(), image.Rgba.Length);
        using (var canvas = new SKCanvas(target)) canvas.DrawBitmap(over, 0, 0);
        var data = new byte[image.Rgba.Length];
        System.Runtime.InteropServices.Marshal.Copy(target.GetPixels(), data, 0, data.Length);
        return new CapturedImage(data, image.Width, image.Height);
    }

    public static Task SavePng(string path, CapturedImage image) => Task.Run(() => File.WriteAllBytes(path, Encode(image, SKEncodedImageFormat.Png, 100)));
}
