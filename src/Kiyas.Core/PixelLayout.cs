using FFmpeg.AutoGen;

namespace Kiyas.Core;

public enum PixelKind { PlanarYuv, SemiPlanarYuv, Gray, PackedRgba, PlanarGbr }

/// <summary>Bir karenin düzlemlerinin belleğe nasıl dizildiği; ekran kartı ve piksel okuyucu aynı tarifi kullanır.</summary>
public readonly record struct PixelLayout(
    PixelKind Kind, int BytesPerSample, int Depth, int Shift, int ChromaShiftX, int ChromaShiftY, bool HasAlpha)
{
    public int Planes => Kind switch
    {
        PixelKind.PlanarYuv or PixelKind.PlanarGbr => 3,
        PixelKind.SemiPlanarYuv => 2,
        _ => 1,
    };

    /// <summary>Bilinen düzenlerden biri değilse null döner; kare önce dönüştürülmelidir.</summary>
    public static unsafe PixelLayout? Of(AVPixelFormat format)
    {
        var d = ffmpeg.av_pix_fmt_desc_get(format);
        if (d == null) return null;
        var flags = d->flags;
        if ((flags & (ffmpeg.AV_PIX_FMT_FLAG_HWACCEL | ffmpeg.AV_PIX_FMT_FLAG_BITSTREAM | ffmpeg.AV_PIX_FMT_FLAG_PAL |
                      ffmpeg.AV_PIX_FMT_FLAG_FLOAT | ffmpeg.AV_PIX_FMT_FLAG_BE | ffmpeg.AV_PIX_FMT_FLAG_BAYER)) != 0)
            return null;

        var c0 = d->comp[0];
        var bytes = c0.depth > 8 ? 2 : 1;
        var planar = (flags & ffmpeg.AV_PIX_FMT_FLAG_PLANAR) != 0;
        var rgb = (flags & ffmpeg.AV_PIX_FMT_FLAG_RGB) != 0;
        var alpha = (flags & ffmpeg.AV_PIX_FMT_FLAG_ALPHA) != 0;

        if (format is AVPixelFormat.AV_PIX_FMT_RGBA)
            return new PixelLayout(PixelKind.PackedRgba, 1, 8, 0, 0, 0, true);
        if (format is AVPixelFormat.AV_PIX_FMT_RGBA64LE)
            return new PixelLayout(PixelKind.PackedRgba, 2, 16, 0, 0, 0, true);
        if (alpha) return null;
        if (d->nb_components == 1 && c0.step == bytes)
            return new PixelLayout(PixelKind.Gray, bytes, c0.depth, c0.shift, 0, 0, false);
        if (!planar || d->nb_components != 3) return null;

        var c1 = d->comp[1];
        var c2 = d->comp[2];
        if (rgb)
            return c0.step == bytes && c0.plane == 2 && c1.plane == 0 && c2.plane == 1
                ? new PixelLayout(PixelKind.PlanarGbr, bytes, c0.depth, c0.shift, 0, 0, false) : null;
        if (c1.plane == 1 && c2.plane == 2 && c1.step == bytes)
            return new PixelLayout(PixelKind.PlanarYuv, bytes, c0.depth, c0.shift, d->log2_chroma_w, d->log2_chroma_h, false);
        if (c1.plane == 1 && c2.plane == 1 && c1.step == 2 * bytes && c1.offset == 0)
            return new PixelLayout(PixelKind.SemiPlanarYuv, bytes, c0.depth, c0.shift, d->log2_chroma_w, d->log2_chroma_h, false);
        return null;
    }

    /// <summary>Doğrudan çizilemeyen bir biçim için bilgi kaybetmeyen en yakın düzen.</summary>
    public static unsafe AVPixelFormat Fallback(AVPixelFormat format)
    {
        var d = ffmpeg.av_pix_fmt_desc_get(format);
        if (d == null) return AVPixelFormat.AV_PIX_FMT_RGBA;
        var rgb = (d->flags & (ffmpeg.AV_PIX_FMT_FLAG_RGB | ffmpeg.AV_PIX_FMT_FLAG_PAL)) != 0;
        var alpha = (d->flags & ffmpeg.AV_PIX_FMT_FLAG_ALPHA) != 0;
        var deep = d->comp[0].depth > 8;
        if (rgb || alpha || d->nb_components < 3) return deep ? AVPixelFormat.AV_PIX_FMT_RGBA64LE : AVPixelFormat.AV_PIX_FMT_RGBA;
        return (deep, (int)d->log2_chroma_w, (int)d->log2_chroma_h) switch
        {
            (false, 1, 1) => AVPixelFormat.AV_PIX_FMT_YUV420P,
            (false, 1, 0) => AVPixelFormat.AV_PIX_FMT_YUV422P,
            (false, _, _) => AVPixelFormat.AV_PIX_FMT_YUV444P,
            (true, 1, 1) => AVPixelFormat.AV_PIX_FMT_YUV420P16LE,
            (true, 1, 0) => AVPixelFormat.AV_PIX_FMT_YUV422P16LE,
            _ => AVPixelFormat.AV_PIX_FMT_YUV444P16LE,
        };
    }
}

/// <summary>YUV'den RGB'ye geçiş katsayıları ve karenin renk özellikleri.</summary>
public readonly record struct ColorInfo(
    double Kr, double Kb, bool FullRange, bool IsRgb, AVColorTransferCharacteristic Transfer, bool Wide, double PeakNits)
{
    public bool IsHdr => Transfer is AVColorTransferCharacteristic.AVCOL_TRC_SMPTE2084 or AVColorTransferCharacteristic.AVCOL_TRC_ARIB_STD_B67;

    public static unsafe ColorInfo Of(AVFrame* f)
    {
        var space = f->colorspace;
        var layout = PixelLayout.Of((AVPixelFormat)f->format);
        var rgb = layout?.Kind is PixelKind.PackedRgba or PixelKind.PlanarGbr || space == AVColorSpace.AVCOL_SPC_RGB;
        var hd = f->height >= 720 || f->width >= 1280;
        var jpeg = (AVPixelFormat)f->format is AVPixelFormat.AV_PIX_FMT_YUVJ420P or AVPixelFormat.AV_PIX_FMT_YUVJ422P
            or AVPixelFormat.AV_PIX_FMT_YUVJ444P or AVPixelFormat.AV_PIX_FMT_YUVJ440P or AVPixelFormat.AV_PIX_FMT_YUVJ411P;

        // Etiketsiz videoda oynatıcıların ortak kabulü: 720p ve üstü BT.709, altı BT.601. JPEG her zaman BT.601.
        var (kr, kb) = space switch
        {
            AVColorSpace.AVCOL_SPC_BT709 => (0.2126, 0.0722),
            AVColorSpace.AVCOL_SPC_BT470BG or AVColorSpace.AVCOL_SPC_SMPTE170M => (0.299, 0.114),
            AVColorSpace.AVCOL_SPC_FCC => (0.30, 0.11),
            AVColorSpace.AVCOL_SPC_SMPTE240M => (0.212, 0.087),
            AVColorSpace.AVCOL_SPC_BT2020_NCL or AVColorSpace.AVCOL_SPC_BT2020_CL => (0.2627, 0.0593),
            _ => jpeg || !hd ? (0.299, 0.114) : (0.2126, 0.0722),
        };

        double peak = 0;
        var light = ffmpeg.av_frame_get_side_data(f, AVFrameSideDataType.AV_FRAME_DATA_CONTENT_LIGHT_LEVEL);
        if (light != null) peak = ((AVContentLightMetadata*)light->data)->MaxCLL;
        if (peak < 100)
        {
            var mastering = ffmpeg.av_frame_get_side_data(f, AVFrameSideDataType.AV_FRAME_DATA_MASTERING_DISPLAY_METADATA);
            if (mastering != null && ((AVMasteringDisplayMetadata*)mastering->data)->has_luminance != 0)
                peak = Ff.Q(((AVMasteringDisplayMetadata*)mastering->data)->max_luminance);
        }

        return new ColorInfo(kr, kb,
            jpeg || f->color_range == AVColorRange.AVCOL_RANGE_JPEG || rgb,
            rgb, f->color_trc, f->color_primaries == AVColorPrimaries.AVCOL_PRI_BT2020, peak < 100 ? 1000 : Math.Min(peak, 10000));
    }

    /// <summary>Ham örnekleri (kaydırılmış tam sayı) Y [0,1] ve Cb/Cr [-0.5,0.5] aralığına taşıyan katsayılar.</summary>
    public (double YOffset, double YScale, double COffset, double CScale) Scale(int depth)
    {
        double unit = Math.Pow(2, depth - 8), max = Math.Pow(2, depth) - 1, middle = Math.Pow(2, depth - 1);
        return FullRange ? (0, 1 / max, middle, 1 / max) : (16 * unit, 1 / (219 * unit), middle, 1 / (224 * unit));
    }

    public (double R, double G, double B) ToRgb(double y, double cb, double cr)
    {
        double kg = 1 - Kr - Kb;
        double r = y + 2 * (1 - Kr) * cr, b = y + 2 * (1 - Kb) * cb;
        return (r, (y - Kr * r - Kb * b) / kg, b);
    }
}
