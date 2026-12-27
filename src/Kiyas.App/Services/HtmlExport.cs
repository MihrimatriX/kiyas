using System.Globalization;
using System.Net;
using System.Text;
using Avalonia.Platform;
using Kiyas.App.Rendering;
using Kiyas.Core;
using SkiaSharp;

namespace Kiyas.App.Services;

/// <summary>Karşılaştırmayı tek bir HTML dosyasına yazar: tarayıcıda açılır, internet ve kurulum istemez.</summary>
public static class HtmlExport
{
    public sealed record Entry(string Letter, string Name, string Detail, CapturedImage Image, Placement Place, string Score);

    public static Task Save(string path, string title, ImageShape frame, IReadOnlyList<Entry> entries, string? moment) => Task.Run(() =>
    {
        using var stream = AssetLoader.Open(new Uri("avares://Kiyas/Assets/karsilastirma.html"));
        var page = new StringBuilder(new StreamReader(stream).ReadToEnd());
        string Text(string s) => WebUtility.HtmlEncode(s);
        string N(double v) => v.ToString("0.#####", CultureInfo.InvariantCulture);

        var images = new StringBuilder();
        var rows = new StringBuilder();
        for (var i = 0; i < entries.Count; i++)
        {
            var e = entries[i];
            double left = e.Place.X / frame.DisplayWidth * 100, top = e.Place.Y / frame.DisplayHeight * 100;
            double width = e.Place.Width / frame.DisplayWidth * 100, height = e.Place.Height / frame.DisplayHeight * 100;
            images.Append($"<div class=\"kat\" data-i=\"{i}\"><img alt=\"{Text(e.Letter + ", " + e.Name)}\" draggable=\"false\" style=\"left:{N(left)}%;top:{N(top)}%;width:{N(width)}%;height:{N(height)}%\" src=\"{DataUrl(e.Image)}\"></div>\n");
            rows.Append($"<tr class=\"f{i}\"><th>{Text(e.Letter)}</th><td class=\"ad\">{Text(e.Name)}</td><td>{Text(e.Detail)}</td><td>{Text(e.Score)}</td></tr>\n");
        }

        page.Replace("{{BASLIK}}", Text(title)).Replace("{{AN}}", Text(moment ?? "")).Replace("{{EN}}", N(frame.DisplayWidth)).Replace("{{BOY}}", N(frame.DisplayHeight))
            .Replace("{{SATIRLAR}}", rows.ToString()).Replace("{{RESIMLER}}", images.ToString());
        File.WriteAllText(path, page.ToString());
    });

    /// <summary>Kayıpsız WebP; PNG'den belirgin küçük. Kodlanamazsa (16383 pikselden büyük) PNG.</summary>
    private static string DataUrl(CapturedImage image)
    {
        using var bitmap = new SKBitmap(new SKImageInfo(image.Width, image.Height, SKColorType.Rgba8888, SKAlphaType.Opaque));
        System.Runtime.InteropServices.Marshal.Copy(image.Rgba, 0, bitmap.GetPixels(), image.Rgba.Length);
        using var pixels = bitmap.PeekPixels();
        using var webp = image.Width <= 16383 && image.Height <= 16383 ? pixels.Encode(new SKWebpEncoderOptions(SKWebpEncoderCompression.Lossless, 40)) : null;
        if (webp != null) return "data:image/webp;base64," + Convert.ToBase64String(webp.AsSpan());
        using var png = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        return "data:image/png;base64," + Convert.ToBase64String(png.AsSpan());
    }
}
