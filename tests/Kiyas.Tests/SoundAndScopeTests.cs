using Kiyas.Core;
using Xunit;
namespace Kiyas.Tests;

public class SoundAndScopeTests
{
    /// <summary>Örnekte her tam saniyede 80 ms'lik bip var: aranan yerden okunan ses doğru anda başlamalı.</summary>
    [Theory]
    [InlineData(2.5)]
    [InlineData(6.75)]
    [InlineData(1.2)]
    public void SoundStartsWhereItWasSought(double from)
    {
        using var reader = new AudioReader(Samples.File("bip.mp4"), 0);
        reader.Seek(9);
        reader.Seek(from);
        reader.SkipTo(from);
        Assert.Equal(from, reader.Time, 0.001);
        Assert.Equal(Math.Ceiling(from), from + Onset(reader), 0.003);
    }

    [Fact]
    public void SkippingForwardKeepsTheClock()
    {
        using var reader = new AudioReader(Samples.File("bip.mp4"), 0);
        reader.Seek(0.5);
        Onset(reader);
        reader.SkipTo(4.6);
        Assert.Equal(4.6, reader.Time, 0.001);
        Assert.Equal(0.4, Onset(reader), 0.003);
    }

    private static double Onset(AudioReader reader)
    {
        var block = new short[96 * 2];
        for (var n = 0; n < 1000; n++)
        {
            reader.Read(block);
            for (var i = 0; i < 96; i++) if (Math.Abs((int)block[i * 2]) > 3000) return (n * 96 + i) / (double)AudioReader.Rate;
        }

        return double.NaN;
    }

    [Fact]
    public void ScopesSeeHalfBlackHalfWhite()
    {
        using var decoder = new Decoder(Samples.File("yarim.png"));
        var frame = decoder.Next()!;
        ScopeData data;
        unsafe { data = ScopeData.Of(frame, ColorInfo.Of(frame.Ptr)); }
        frame.Release();
        Assert.Equal(0.5, data.BlackShare, 0.01);
        Assert.Equal(0.5, data.WhiteShare, 0.01);

        int Bin(double level) => (int)((level - ScopeData.Low) / (ScopeData.High - ScopeData.Low) * ScopeData.Bins);
        foreach (var histogram in data.Histograms)
        {
            var filled = Enumerable.Range(0, ScopeData.Bins).Where(i => histogram[i] > 0).ToList();
            Assert.All(filled, i => Assert.True(Math.Abs(i - Bin(0)) <= 1 || Math.Abs(i - Bin(1)) <= 1, $"bölme {i}"));
            Assert.True(filled.Count >= 2);
        }

        // Renksiz görüntü vektörskopun ortasında kalır.
        for (var y = 0; y < ScopeData.VectorSize; y++)
            for (var x = 0; x < ScopeData.VectorSize; x++)
                if (data.Vector[y * ScopeData.VectorSize + x] > 0) Assert.True(Math.Abs(x - 64) <= 2 && Math.Abs(y - 64) <= 2, $"{x},{y}");
    }
}
