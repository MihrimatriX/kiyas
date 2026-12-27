using System.Diagnostics;
using System.Globalization;
using Kiyas.Core;
using Xunit;
namespace Kiyas.Tests;

public class MeasureTests(ITestOutputHelper output)
{
    private static MediaSide Side(string name)
    {
        var path = Samples.File(name);
        using var decoder = new Decoder(path);
        var frame = decoder.Next()!;
        var turn = Orientation.Of(frame);
        var info = MediaInfo.Read(path);
        var sar = info.SampleAspect is > 0 and var s ? s : 1;
        var shape = turn.SwapsAxes ? new ImageShape(frame.Height, frame.Width, 1 / sar) : new ImageShape(frame.Width, frame.Height, sar);
        frame.Release();
        return new MediaSide(path, shape, turn);
    }

    private static MeasureOptions Options(double offset = 0, double from = 0, double to = 0) => new(offset, FitMode.Auto, false, "auto", 1, from, to);

    /// <summary>Kendi zincirimiz, ffmpeg komutunun verdiği sayıların aynısını vermeli.</summary>
    [Theory]
    [InlineData("kaynak.mp4", "x264_crf34.mp4")]
    [InlineData("kaynak.mp4", "vp9.webm")]
    public async Task MatchesFfmpegCommand(string a, string b)
    {
        var result = await new Measurement(Side(a), Side(b), Options()).Start(TestContext.Current.CancellationToken);
        Assert.Equal(240, result.Frames.Length);
        var start = new ProcessStartInfo("ffmpeg", ["-hide_banner", "-i", Samples.File(b), "-i", Samples.File(a), "-lavfi", "[0:v]settb=1/24,setpts=N,split[x][y];[1:v]settb=1/24,setpts=N,split[p][q];[x][p]psnr;[y][q]ssim", "-f", "null", "-"]) { RedirectStandardError = true };
        using var process = Process.Start(start)!;
        var text = await process.StandardError.ReadToEndAsync(TestContext.Current.CancellationToken);
        double Read(string key) { var i = text.LastIndexOf(key, StringComparison.Ordinal) + key.Length; var e = text.IndexOf(' ', i); return double.Parse(text[i..e], CultureInfo.InvariantCulture); }
        output.WriteLine($"{result.Psnr.Mean} {result.Ssim.Mean} | {Read("average:")} {Read("All:")} | {result.Seconds:0.0} s");
        Assert.Equal(Read("average:"), result.Psnr.Mean, 0.02);
        Assert.Equal(Read("All:"), result.Ssim.Mean, 0.0005);
    }

    [Fact]
    public async Task SameFileIsPerfect()
    {
        var side = Side("p720.mp4");
        var result = await new Measurement(side, side, Options(0, 2, 4)).Start(TestContext.Current.CancellationToken);
        Assert.Equal(48, result.Frames.Length);
        Assert.Equal(2, result.Frames[0].Time, 0.03);
        Assert.True(double.IsPositiveInfinity(result.Psnr.Mean));
        Assert.Equal(1, result.Ssim.Mean, 1e-6);
        Assert.Empty(result.Notes);
    }

    [Fact]
    public async Task OffsetIsFoundAndUsed()
    {
        MediaSide a = Side("kaynak.mp4"), b = Side("gecikmeli.mp4");
        var found = await AutoAlign.Find(a, b, FitMode.Auto, 5, 0, 5, TestContext.Current.CancellationToken);
        output.WriteLine($"{found.Offset * 24} kare, güven {found.Confidence:0.00}");
        Assert.Equal(-13 / 24.0, found.Offset, 0.005);
        Assert.True(found.Confidence > 0.3);
        var wrong = await new Measurement(a, b, Options(0, 4, 5)).Start(TestContext.Current.CancellationToken);
        var right = await new Measurement(a, b, Options(found.Offset, 4, 5)).Start(TestContext.Current.CancellationToken);
        output.WriteLine($"{wrong.Ssim.Mean} -> {right.Ssim.Mean}");
        Assert.True(right.Ssim.Mean > wrong.Ssim.Mean + 0.05);
        // A'nın başında B'nin karşılığı yok: ölçüm ortak ilk kareden başlar.
        var whole = await new Measurement(a, b, Options(found.Offset, 0, 1)).Start(TestContext.Current.CancellationToken);
        Assert.Equal(13 / 24.0, whole.Frames[0].Time, 0.005);
    }

    [Theory]
    [InlineData("kirpik.mp4", "ortak alan", 0.8)]
    [InlineData("p720.mp4", "ölçeklendi", 0.7)]
    [InlineData("av1_crf48.mkv", "10 bitte", 0.7)]
    public async Task DifferentShapesAreMatched(string b, string? note, double least)
    {
        var a = Side("kaynak.mp4");
        var other = Side(b);
        output.WriteLine($"{other.Shape} {other.Turn}");
        var result = await new Measurement(a, other, Options(0, 5, 6)).Start(TestContext.Current.CancellationToken);
        output.WriteLine($"{result.Ssim.Mean} {result.Psnr.Mean} {string.Join(" | ", result.Notes)}");
        if (note != null) Assert.Contains(result.Notes, n => n.Contains(note));
        Assert.True(result.Ssim.Mean > least);
    }

    /// <summary>Döndürülmüş video, ffmpeg'in çevirip PNG yazdığı kareyle aynı çıkmalı.</summary>
    [Fact]
    public void RotationMatchesFfmpeg()
    {
        MediaSide a = Side("dondurulmus_kare.png"), b = Side("dondurulmus.mp4");
        using Decoder da = new(a.Path), db = new(b.Path);
        VideoFrame fa = da.Next()!, fb = db.SeekAndRead(1)!;
        while (fb.Time < 0.999) { fb.Release(); fb = db.Next()!; }
        var score = StillScore.Of(fa, a, fb, b, FitMode.Auto, true, "B", TestContext.Current.CancellationToken);
        output.WriteLine($"{fb.Time} {score.Psnr} {score.Ssimulacra2}");
        Assert.True(score.Psnr > 40);
        fa.Release(); fb.Release();
    }

    [Fact]
    public async Task CancelReturnsQuickly()
    {
        using var stop = new CancellationTokenSource(700);
        var clock = Stopwatch.StartNew();
        try { Assert.False((await new Measurement(Side("kaynak.mp4"), Side("vp9.webm"), Options()).Start(stop.Token)).Complete); }
        catch (OperationCanceledException) { }
        Assert.True(clock.Elapsed.TotalSeconds < 6);
    }

    /// <summary>Başvuru değerleri: ssimulacra2 0.5.1 (Rust), aynı PNG çiftleri.</summary>
    [Theory]
    [MemberData(nameof(Pairs))]
    public void Ssimulacra2MatchesReference(string a, string b, double expected)
    {
        MediaSide sa = Side(a), sb = Side(b);
        using Decoder da = new(sa.Path), db = new(sb.Path);
        VideoFrame fa = da.Next()!, fb = db.Next()!;
        var clock = Stopwatch.StartNew();
        var score = StillScore.Of(fa, sa, fb, sb, FitMode.Auto, true, "B", TestContext.Current.CancellationToken);
        output.WriteLine($"{score.Ssimulacra2} beklenen {expected}; PSNR {score.Psnr} SSIM {score.Ssim} {clock.ElapsedMilliseconds} ms");
        // Başvuru programı da tek duyarlıkla hesaplıyor; çift duyarlıklı sonuç ikisinin arasında 0,1 dolayında.
        Assert.Equal(expected, score.Ssimulacra2, 0.15);
        fa.Release(); fb.Release();
    }

    public static TheoryData<string, string, double> Pairs => new() { { "baharat.png", "baharat.png", 100 }, { "baharat.png", "s2_jpg.png", 46.601231 }, { "baharat.png", "s2_webp.png", 64.215391 } };
}
