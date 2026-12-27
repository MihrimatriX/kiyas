using FFmpeg.AutoGen;

namespace Kiyas.Core;

/// <summary>
/// Çözülmüş tek kare. Sayaçlı: önbellek, ekran ve ölçüm aynı kareyi kopyalamadan paylaşır.
/// </summary>
public sealed unsafe class VideoFrame
{
    private AVFrame* _frame;
    private int _references = 1;

    /// <param name="frame">Sahipliği bu nesneye geçer.</param>
    public VideoFrame(AVFrame* frame, double time, double duration)
    {
        _frame = frame;
        Time = time;
        Duration = duration;
        long bytes = 0;
        for (uint i = 0; i < 8; i++)
            if (frame->buf[i] != null)
                bytes += (long)frame->buf[i]->size;
        Bytes = bytes;
    }

    public AVFrame* Ptr => _frame;
    /// <summary>Dosyanın ilk karesine göre saniye.</summary>
    public double Time { get; }
    public double Duration { get; }
    public long Bytes { get; }
    public int Width => _frame->width;
    public int Height => _frame->height;
    public AVPixelFormat Format => (AVPixelFormat)_frame->format;
    public bool IsKey => (_frame->flags & ffmpeg.AV_FRAME_FLAG_KEY) != 0;

    public char Type => _frame->pict_type switch
    {
        AVPictureType.AV_PICTURE_TYPE_I => 'I',
        AVPictureType.AV_PICTURE_TYPE_P => 'P',
        AVPictureType.AV_PICTURE_TYPE_B or AVPictureType.AV_PICTURE_TYPE_BI => 'B',
        _ => ' ',
    };

    public VideoFrame AddRef()
    {
        if (Interlocked.Increment(ref _references) <= 1)
            throw new ObjectDisposedException(nameof(VideoFrame));
        return this;
    }

    public void Release()
    {
        if (Interlocked.Decrement(ref _references) == 0) Free();
    }

    private void Free()
    {
        fixed (AVFrame** p = &_frame)
            if (*p != null)
                ffmpeg.av_frame_free(p);
        GC.SuppressFinalize(this);
    }

    ~VideoFrame() => Free();
}
