using FFmpeg.AutoGen;
using Kiyas.Core;
using Xunit;
namespace Kiyas.Tests;

public class ShapeTests
{
    /// <summary>Aynı görüntü her piksel biçiminde aynı rengi vermeli.</summary>
    [Theory]
    [InlineData("kaynak.mp4")]
    [InlineData("av1_crf48.mkv")]
    [InlineData("prores.mov")]
    [InlineData("baharat.png")]
    [InlineData("hdr10.mkv")]
    public unsafe void ProbeReadsTheSameCodesAsSwscale(string name)
    {
        using var decoder = new Decoder(Samples.File(name));
        var frame = decoder.Next()!;
        try
        {
            var color = ColorInfo.Of(frame.Ptr);
            var format = (AVPixelFormat)frame.Ptr->format;
            var rgb = FrameTools.IsRgb(format);
            var depth = FrameTools.Depth(format);
            var other = FrameTools.Convert(frame.Ptr, rgb ? AVPixelFormat.AV_PIX_FMT_GBRP16LE : AVPixelFormat.AV_PIX_FMT_YUV444P16LE, frame.Width, frame.Height);
            for (var k = 0; k < 20; k++)
            {
                int x = 13 + k * 31, y = 7 + k * 17;
                var sample = PixelProbe.Read(frame, color, Orientation.None, x, y)!.Value;
                var code = ((ushort*)(other->data[0] + y * other->linesize[0]))[x] / (double)(1 << (16 - depth));
                Assert.Equal(code, rgb ? sample.G : sample.Y, 1.01);
            }

            ffmpeg.av_frame_free(&other);
        }
        finally { frame.Release(); }
    }

    [Fact]
    public void SameAspectFillsTheWholePicture()
    {
        var place = Fitting.Fit(new ImageShape(1920, 1080, 1), new ImageShape(1280, 720, 1));
        Assert.Equal(new Placement(0, 0, 1920, 1080), place);
    }

    [Fact]
    public void CroppedPictureIsCentredWithItsOwnScale()
    {
        var place = Fitting.Fit(new ImageShape(1920, 1080, 1), new ImageShape(1920, 800, 1));
        Assert.Equal(1920, place.Width, 1e-6);
        Assert.Equal(800, place.Height, 1e-6);
        Assert.Equal(140, place.Y, 1e-6);
    }

    [Theory]
    [InlineData("kaynak.mp4", false)]
    [InlineData("dondurulmus.mp4", true)]
    public void RotationIsRead(string name, bool swaps)
    {
        using var decoder = new Decoder(Samples.File(name));
        var frame = decoder.Next()!;
        Assert.Equal(swaps, Orientation.Of(frame).SwapsAxes);
        frame.Release();
    }

    [Fact]
    public unsafe void FrameThatChangesSizeMidFileIsFittedToTheGraph()
    {
        Ff.Init();
        static unsafe VideoFrame Blank(int width, int height)
        {
            var frame = ffmpeg.av_frame_alloc();
            frame->format = (int)AVPixelFormat.AV_PIX_FMT_YUV420P;
            frame->width = width;
            frame->height = height;
            Ff.Check(ffmpeg.av_frame_get_buffer(frame, 0), "kare");
            return new VideoFrame(frame, 0, 0);
        }

        VideoFrame first = Blank(640, 360), smaller = Blank(320, 180);
        using var graph = new FilterGraph("[in]crop=600:300:20:20:exact=1[out]", [("in", first)], ["out"]);
        graph.Push("in", first, 0);
        graph.Push("in", smaller, 1);
        graph.End();
        for (var i = 0; i < 2; i++)
        {
            var output = graph.Pull("out");
            Assert.NotNull(output);
            Assert.Equal((600, 300), (output.Width, output.Height));
            output.Release();
        }

        first.Release();
        smaller.Release();
    }
}
