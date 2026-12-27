using Kiyas.Core;
using Xunit;
namespace Kiyas.Tests;

public class DecodingTests
{
    public static TheoryData<string> Videos => ["kaynak.mp4", "x264_crf34.mp4", "hevc_crf33.mkv", "av1_crf48.mkv", "vp9.webm", "mpeg2.ts", "prores.mov", "hdr10.mkv", "degisken.mkv", "İğne ğüşöç.mp4"];

    /// <summary>Bir karenin içeriğini ayırt eden özet; atlamadan sonra gelen karenin gerçekten doğru kare olduğunu gösterir.</summary>
    private static unsafe ulong Hash(VideoFrame f)
    {
        ulong h = 14695981039346656037;
        for (var y = 0; y < f.Height; y += 7)
        {
            var row = new ReadOnlySpan<byte>(f.Ptr->data[0] + y * f.Ptr->linesize[0], f.Width);
            for (var x = 0; x < row.Length; x += 5) h = (h ^ row[x]) * 1099511628211;
        }
        return h;
    }

    private static List<(double Time, ulong Hash)> Sequential(string path)
    {
        using var d = new Decoder(path);
        var list = new List<(double, ulong)>();
        while (d.Next() is { } f) { list.Add((f.Time, Hash(f))); f.Release(); }
        return list;
    }

    private static VideoFrame Wait(FrameSource s, double t)
    {
        s.Request(t);
        for (var i = 0; i < 1600; i++)
        {
            var l = s.Get(t);
            if (l.Ready) return l.Frame!;
            l.Frame?.Release();
            Thread.Sleep(5);
        }
        throw new TimeoutException();
    }

    [Theory, MemberData(nameof(Videos))]
    public void Atlama_sirayla_cozumle_ayni_kareyi_verir(string name)
    {
        var path = Samples.File(name);
        var frames = Sequential(path);
        Assert.True(frames.Count > 40);
        using var source = new FrameSource(path, memoryLimit: 80L << 20);
        var random = new Random(7);
        for (var i = 0; i < 14; i++)
        {
            var k = random.Next(frames.Count);
            var f = Wait(source, frames[k].Time);
            Assert.Equal(frames[k].Time, f.Time, 3);
            Assert.Equal(frames[k].Hash, Hash(f));
            f.Release();
        }
    }

    [Fact]
    public void Kare_kare_ileri_ve_geri_gidis_hicbir_kareyi_atlamaz()
    {
        var path = Samples.File("hevc_crf33.mkv");
        var frames = Sequential(path);
        using var source = new FrameSource(path, memoryLimit: 60L << 20);
        double t = 0;
        for (var i = 1; i < 60; i++)
        {
            Wait(source, t).Release();
            t = source.Neighbor(t, 1);
            var f = Wait(source, t);
            Assert.Equal(frames[i].Hash, Hash(f));
            f.Release();
        }
        for (var i = 58; i >= 0; i--)
        {
            t = source.Neighbor(t, -1);
            var f = Wait(source, t);
            Assert.Equal(frames[i].Hash, Hash(f));
            f.Release();
        }
    }

    [Fact]
    public void Mkv_ve_mp4_ayni_anda_ayni_sirali_kareyi_gosterir()
    {
        var a = Sequential(Samples.File("kaynak.mp4"));
        using var b = new FrameSource(Samples.File("av1_crf48.mkv"));
        var other = Sequential(Samples.File("av1_crf48.mkv"));
        Assert.Equal(a.Count, other.Count);
        for (var i = 0; i < a.Count; i += 17)
        {
            var f = Wait(b, a[i].Time);
            Assert.Equal(other[i].Hash, Hash(f));
            f.Release();
        }
    }

    [Fact]
    public void Bellek_siniri_asilmaz_ve_kareler_serbest_kalir()
    {
        using var source = new FrameSource(Samples.File("kaynak.mp4"), memoryLimit: 50L << 20);
        for (double t = 0; t < 9; t += 0.6) Wait(source, t).Release();
        Wait(source, 1).Release();
    }

    [Theory]
    [InlineData("baharat.png", 8, "RGB")]
    [InlineData("baharat_q28.jpg", 8, "4:2:0")]
    [InlineData("baharat_q40.webp", 8, "4:2:0")]
    [InlineData("baharat.avif", 10, "4:2:0")]
    public void Resimler_acilir(string name, int depth, string chroma)
    {
        using var s = new FrameSource(Samples.File(name));
        Assert.True(s.IsImage);
        Assert.Equal(depth, s.Info.BitDepth);
        Assert.Equal(chroma, s.Info.Chroma);
        var l = s.Get(0);
        Assert.True(l.Ready);
        Assert.Equal(2400, l.Frame!.Width);
        Assert.NotNull(PixelLayout.Of(l.Frame.Format));
        l.Frame.Release();
    }

    [Fact]
    public void Dosya_bilgileri_okunur()
    {
        var i = MediaInfo.Read(Samples.File("x264_crf34.mp4"));
        Assert.Equal("H.264", i.Codec);
        Assert.Contains("crf=34", i.EncoderSettings);
        Assert.Equal(24, i.FrameRate, 3);
        Assert.Equal("AAC", i.AudioCodec);
        Assert.Contains("crf=33", MediaInfo.Read(Samples.File("hevc_crf33.mkv")).EncoderSettings);
        var h = MediaInfo.Read(Samples.File("hdr10.mkv"));
        Assert.Equal("HDR10", h.Hdr);
        Assert.Equal("BT.2020", h.Matrix);
    }

    [Theory, MemberData(nameof(Videos))]
    public async Task Paket_taramasi_cozulen_kareleri_sayar(string name)
    {
        var path = Samples.File(name);
        var frames = Sequential(path);
        double origin; using (var d = new Decoder(path)) origin = d.Origin;
        var scan = new PacketScan(path, origin);
        await scan.Start(TestContext.Current.CancellationToken);
        var e = scan.Entries;
        Assert.Equal(frames.Count, e.Length);
        for (var i = 0; i < e.Length; i++) Assert.Equal(frames[i].Time, e[i].Time, 2);
        Assert.True(e[0].Key);
    }

    [Fact]
    public void Bozuk_dosya_anlasilir_hata_verir()
    {
        var p = Path.Combine(Path.GetTempPath(), "bozuk.mp4");
        File.WriteAllText(p, "bu bir video değil");
        Assert.Throws<MediaException>(() => new FrameSource(p));
        Assert.Throws<MediaException>(() => new FrameSource("/yok/boyle.mp4"));
    }
}
