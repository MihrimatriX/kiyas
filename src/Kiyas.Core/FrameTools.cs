using FFmpeg.AutoGen;

namespace Kiyas.Core;

public static unsafe class FrameTools
{
    /// <summary>Ölçekler ve/veya biçim değiştirir. Dönen kare çağıranındır.</summary>
    public static AVFrame* Convert(AVFrame* source, AVPixelFormat format, int width, int height, SwsFlags flags = SwsFlags.SWS_BICUBIC)
    {
        var target = ffmpeg.av_frame_alloc();
        ffmpeg.av_frame_copy_props(target, source);
        target->format = (int)format;
        target->width = width;
        target->height = height;
        Ff.Check(ffmpeg.av_frame_get_buffer(target, 0), "Bellek ayrılamadı");

        var context = ffmpeg.sws_getContext(source->width, source->height, (AVPixelFormat)source->format, width, height, format, (int)flags, null, null, null);
        if (context == null)
        {
            ffmpeg.av_frame_free(&target);
            throw new MediaException("Bu piksel biçimi dönüştürülemiyor");
        }

        try
        {
            var from = ColorInfo.Of(source);
            var fromRgb = IsRgb((AVPixelFormat)source->format);
            var toRgb = IsRgb(format);
            var sourceTable = Table(from);
            // RGB'den YUV'ye geçerken hedef matrisi biz seçeriz: BT.709, sınırlı aralık.
            var targetTable = fromRgb && !toRgb ? Table(new ColorInfo(0.2126, 0.0722, false, false, 0, false, 0)) : sourceTable;
            var sourceFull = fromRgb || from.FullRange ? 1 : 0;
            var targetFull = toRgb ? 1 : fromRgb ? 0 : sourceFull;
            ffmpeg.sws_setColorspaceDetails(context, sourceTable, sourceFull, targetTable, targetFull, 0, 1 << 16, 1 << 16);
            if (ffmpeg.sws_scale(context, source->data, source->linesize, 0, source->height, target->data, target->linesize) < 0)
                throw new MediaException("Piksel dönüşümü başarısız");

            if (fromRgb && !toRgb)
            {
                target->colorspace = AVColorSpace.AVCOL_SPC_BT709;
                target->color_range = AVColorRange.AVCOL_RANGE_MPEG;
            }
            else if (toRgb)
            {
                target->colorspace = AVColorSpace.AVCOL_SPC_RGB;
                target->color_range = AVColorRange.AVCOL_RANGE_JPEG;
            }
            else
            {
                target->color_range = targetFull == 1 ? AVColorRange.AVCOL_RANGE_JPEG : AVColorRange.AVCOL_RANGE_MPEG;
            }

            return target;
        }
        catch
        {
            ffmpeg.av_frame_free(&target);
            throw;
        }
        finally
        {
            ffmpeg.sws_freeContext(context);
        }
    }

    public static bool IsRgb(AVPixelFormat format)
    {
        var d = ffmpeg.av_pix_fmt_desc_get(format);
        return d != null && (d->flags & (ffmpeg.AV_PIX_FMT_FLAG_RGB | ffmpeg.AV_PIX_FMT_FLAG_PAL)) != 0;
    }

    public static int Depth(AVPixelFormat format)
    {
        var d = ffmpeg.av_pix_fmt_desc_get(format);
        return d == null ? 8 : d->comp[0].depth;
    }

    private static int_array4 Table(ColorInfo c)
    {
        var id = c.Kr switch
        {
            > 0.25 and < 0.27 => ffmpeg.SWS_CS_BT2020,
            >= 0.29 => ffmpeg.SWS_CS_ITU601,
            _ => ffmpeg.SWS_CS_ITU709,
        };
        var p = ffmpeg.sws_getCoefficients(id);
        var result = new int_array4();
        for (uint i = 0; i < 4; i++) result[i] = p[i];
        return result;
    }
}

/// <summary>iPhone HEIC gibi, resmi birçok küçük kareye bölen dosyaları birleştirir.</summary>
internal static unsafe class TileGrid
{
    public static AVStreamGroup* Find(AVFormatContext* format)
    {
        for (var i = 0; i < format->nb_stream_groups; i++)
            if (format->stream_groups[i]->type == AVStreamGroupParamsType.AV_STREAM_GROUP_PARAMS_TILE_GRID)
                return format->stream_groups[i];
        return null;
    }

    public static AVFrame* Compose(AVFormatContext* format, AVStreamGroup* group)
    {
        var grid = group->@params.tile_grid;
        AVFrame* canvas = null;
        var tiles = new Dictionary<int, IntPtr>();
        var packet = ffmpeg.av_packet_alloc();
        try
        {
            while (tiles.Count < group->nb_streams && ffmpeg.av_read_frame(format, packet) >= 0)
            {
                if (!tiles.ContainsKey(packet->stream_index) && Belongs(group, packet->stream_index))
                    tiles[packet->stream_index] = (IntPtr)Decode(format->streams[packet->stream_index], packet);
                ffmpeg.av_packet_unref(packet);
            }

            for (var i = 0; i < grid->nb_tiles; i++)
            {
                var offset = grid->offsets[i];
                if (!tiles.TryGetValue(group->streams[offset.idx]->index, out var pointer) || pointer == 0) continue;
                var tile = (AVFrame*)pointer;
                if (canvas == null)
                {
                    canvas = ffmpeg.av_frame_alloc();
                    ffmpeg.av_frame_copy_props(canvas, tile);
                    canvas->format = tile->format;
                    canvas->width = grid->coded_width;
                    canvas->height = grid->coded_height;
                    Ff.Check(ffmpeg.av_frame_get_buffer(canvas, 0), "Bellek ayrılamadı");
                }

                Blit(canvas, tile, offset.horizontal, offset.vertical);
            }

            if (canvas == null) throw new MediaException("Resmin parçaları çözülemedi");
            canvas->width = Math.Min(grid->width, grid->coded_width);
            canvas->height = Math.Min(grid->height, grid->coded_height);
            return Decoder.Drawable(canvas);
        }
        finally
        {
            foreach (var p in tiles.Values)
            {
                var frame = (AVFrame*)p;
                if (frame != null) ffmpeg.av_frame_free(&frame);
            }

            ffmpeg.av_packet_free(&packet);
        }
    }

    private static bool Belongs(AVStreamGroup* group, int index)
    {
        for (var i = 0; i < group->nb_streams; i++)
            if (group->streams[i]->index == index) return true;
        return false;
    }

    private static AVFrame* Decode(AVStream* stream, AVPacket* packet)
    {
        var codec = ffmpeg.avcodec_find_decoder(stream->codecpar->codec_id);
        if (codec == null) return null;
        var context = ffmpeg.avcodec_alloc_context3(codec);
        try
        {
            ffmpeg.avcodec_parameters_to_context(context, stream->codecpar);
            if (ffmpeg.avcodec_open2(context, codec, null) < 0) return null;
            ffmpeg.avcodec_send_packet(context, packet);
            ffmpeg.avcodec_send_packet(context, null);
            var frame = ffmpeg.av_frame_alloc();
            if (ffmpeg.avcodec_receive_frame(context, frame) >= 0) return frame;
            ffmpeg.av_frame_free(&frame);
            return null;
        }
        finally
        {
            ffmpeg.avcodec_free_context(&context);
        }
    }

    private static void Blit(AVFrame* canvas, AVFrame* tile, int x, int y)
    {
        if (tile->format != canvas->format || PixelLayout.Of((AVPixelFormat)tile->format) is not { } layout) return;
        for (var plane = 0; plane < layout.Planes; plane++)
        {
            var sx = plane > 0 ? layout.ChromaShiftX : 0;
            var sy = plane > 0 ? layout.ChromaShiftY : 0;
            var samples = plane > 0 && layout.Kind == PixelKind.SemiPlanarYuv ? 2 : 1;
            // Konumlar dosyadan gelir; eksi ya da tuvalin dışında olabilir. Yalnız ortak alan kopyalanır.
            long px = x >> sx, py = y >> sy;
            long left = Math.Max(0, px), right = Math.Min(-(-canvas->width >> sx), px - (-tile->width >> sx));
            long top = Math.Max(0, py), bottom = Math.Min(-(-canvas->height >> sy), py - (-tile->height >> sy));
            if (right <= left) continue;
            var p = (uint)plane;
            long pixel = samples * layout.BytesPerSample, bytes = (right - left) * pixel;
            for (var row = top; row < bottom; row++)
            {
                var from = tile->data[p] + (row - py) * tile->linesize[p] + (left - px) * pixel;
                var to = canvas->data[p] + row * canvas->linesize[p] + left * pixel;
                Buffer.MemoryCopy(from, to, bytes, bytes);
            }
        }
    }
}
