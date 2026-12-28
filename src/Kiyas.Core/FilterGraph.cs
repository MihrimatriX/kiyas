using FFmpeg.AutoGen;

namespace Kiyas.Core;

/// <summary>Metinle tarif edilen libavfilter zinciri. Girişler ve çıkışlar adlarıyla bağlanır.</summary>
public sealed unsafe class FilterGraph : IDisposable
{
    private AVFilterGraph* _graph;
    private readonly Dictionary<string, IntPtr> _inputs = [];
    private readonly Dictionary<string, IntPtr> _outputs = [];
    private readonly Dictionary<string, (int Width, int Height, AVPixelFormat Format)> _shapes = [];

    public FilterGraph(string description, IReadOnlyList<(string Name, VideoFrame Like)> inputs, IReadOnlyList<string> outputs, int threads = 0)
    {
        Ff.Init();
        _graph = ffmpeg.avfilter_graph_alloc();
        _graph->nb_threads = threads;
        AVFilterInOut* sources = null, sinks = null;
        try
        {
            foreach (var (name, like) in inputs)
            {
                var f = like.Ptr;
                var args = $"video_size={f->width}x{f->height}:pix_fmt={f->format}:time_base=1/1000:pixel_aspect=1/1:colorspace={(int)f->colorspace}:range={(int)f->color_range}";
                AVFilterContext* context = null;
                Ff.Check(ffmpeg.avfilter_graph_create_filter(&context, ffmpeg.avfilter_get_by_name("buffer"), name, args, null, _graph), "Ölçüm girişi kurulamadı");
                _inputs[name] = (IntPtr)context;
                _shapes[name] = (like.Width, like.Height, like.Format);
                var link = ffmpeg.avfilter_inout_alloc();
                link->name = ffmpeg.av_strdup(name);
                link->filter_ctx = context;
                link->pad_idx = 0;
                link->next = sources;
                sources = link;
            }

            foreach (var name in outputs)
            {
                AVFilterContext* context = null;
                Ff.Check(ffmpeg.avfilter_graph_create_filter(&context, ffmpeg.avfilter_get_by_name("buffersink"), name, null, null, _graph), "Ölçüm çıkışı kurulamadı");
                _outputs[name] = (IntPtr)context;
                var link = ffmpeg.avfilter_inout_alloc();
                link->name = ffmpeg.av_strdup(name);
                link->filter_ctx = context;
                link->pad_idx = 0;
                link->next = sinks;
                sinks = link;
            }

            // Zincirin girişleri bizim çıkışlarımıza bağlanır; adlar bu yüzden terstir.
            Ff.Check(ffmpeg.avfilter_graph_parse_ptr(_graph, description, &sinks, &sources, null), "Ölçüm zinciri kurulamadı");
            Ff.Check(ffmpeg.avfilter_graph_config(_graph, null), "Ölçüm zinciri başlatılamadı");
        }
        catch
        {
            Dispose();
            throw;
        }
        finally
        {
            ffmpeg.avfilter_inout_free(&sources);
            ffmpeg.avfilter_inout_free(&sinks);
        }
    }

    /// <summary>
    /// Kareyi kopyalamadan verir; zaman damgası sıra numarasıdır. Boyutu ya da biçimi dosyanın ortasında değişen kare
    /// zincirin kurulduğu düzene çevrilir: crop ve transpose bunu denetlemez, karenin dışını okur.
    /// </summary>
    public void Push(string input, VideoFrame frame, long index)
    {
        var shape = _shapes[input];
        var copy = (frame.Width, frame.Height, frame.Format) == shape
            ? ffmpeg.av_frame_clone(frame.Ptr) : FrameTools.Convert(frame.Ptr, shape.Format, shape.Width, shape.Height);
        try
        {
            copy->pts = index;
            copy->duration = 1;
            copy->sample_aspect_ratio = new AVRational { num = 1, den = 1 };
            ffmpeg.av_frame_remove_side_data(copy, AVFrameSideDataType.AV_FRAME_DATA_DISPLAYMATRIX);
            Ff.Check(ffmpeg.av_buffersrc_add_frame_flags((AVFilterContext*)_inputs[input], copy, 0), "Kare ölçüme verilemedi");
        }
        finally
        {
            ffmpeg.av_frame_free(&copy);
        }
    }

    public void End()
    {
        foreach (var input in _inputs.Values) ffmpeg.av_buffersrc_add_frame_flags((AVFilterContext*)input, null, 0);
    }

    /// <summary>Hazır kare yoksa null.</summary>
    public VideoFrame? Pull(string output)
    {
        var frame = ffmpeg.av_frame_alloc();
        var code = ffmpeg.av_buffersink_get_frame((AVFilterContext*)_outputs[output], frame);
        if (code >= 0) return new VideoFrame(frame, frame->pts, 0);
        ffmpeg.av_frame_free(&frame);
        if (code == ffmpeg.AVERROR(ffmpeg.EAGAIN) || code == ffmpeg.AVERROR_EOF) return null;
        throw new MediaException($"Ölçüm sırasında hata: {Ff.Error(code)}");
    }

    public void Dispose()
    {
        fixed (AVFilterGraph** g = &_graph) if (*g != null) ffmpeg.avfilter_graph_free(g);
        GC.SuppressFinalize(this);
    }
}
