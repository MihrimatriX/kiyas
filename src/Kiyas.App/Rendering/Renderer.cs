using Avalonia.OpenGL;
using FFmpeg.AutoGen;
using Kiyas.Core;

namespace Kiyas.App.Rendering;

/// <summary>Bir sahneyi ekran kartında çizer. Yalnız Avalonia'nın çizim iş parçacığında kullanılır.</summary>
internal sealed unsafe class Renderer
{
    private sealed class Slot
    {
        public readonly uint[] Planes = new uint[3];
        public readonly (int W, int H, int Format)[] PlaneSizes = new (int, int, int)[3];
        public Target? Image;
        public VideoFrame? Uploaded;
        public object? Look;
        public int Revision;
    }

    private sealed class Target
    {
        public uint Texture, Framebuffer;
        public int Width, Height, Internal;
        public bool Mipmaps;
    }

    private readonly Gl _gl;
    private readonly uint _vertexArray;
    private readonly Shader _source, _difference, _compose;
    private readonly Slot[] _slots = [new(), new(), new(), new()];
    private readonly Target?[] _differences = new Target?[4];
    private readonly object?[] _differenceKeys = new object?[4];
    private readonly int _imageFormat;
    private Target? _output;

    public Renderer(GlInterface gl, GlVersion version)
    {
        _gl = new Gl(gl, version.Type == GlProfileType.OpenGLES);
        _vertexArray = _gl.GenVertexArray();
        _source = new Shader(_gl, Shaders.Vertex, Shaders.Source);
        _difference = new Shader(_gl, Shaders.Vertex, Shaders.Difference);
        _compose = new Shader(_gl, Shaders.Vertex, Shaders.Compose);
        MaxTexture = _gl.GetInteger(Gl.MaxTextureSize);
        Description = $"{gl.Renderer} · {gl.Version}";

        // 16 bit kayan noktalı doku çizilebiliyorsa 10/12 bit kayıpsız taşınır; yoksa 10 bitlik dokuya düş.
        _imageFormat = Gl.Rgba16F;
        var probe = Create(8, 8, Gl.Rgba16F);
        if (_gl.FramebufferStatus() != Gl.FramebufferComplete) _imageFormat = Gl.Rgb10A2;
        Free(probe);
        while (_gl.Error() != 0) { }
    }

    public string Description { get; }
    public int MaxTexture { get; }

    public uint Render(Scene scene, int width, int height)
    {
        _gl.BindVertexArray(_vertexArray);
        foreach (var cap in (ReadOnlySpan<int>)[Gl.Blend, Gl.DepthTest, Gl.StencilTest, Gl.CullFace, Gl.ScissorTest]) _gl.Disable(cap);
        _gl.ColorMaskAll();
        _gl.BindUnpackBuffer(0);
        for (var i = 0; i < 3; i++) _gl.BindSampler(i, 0);

        for (var i = 0; i < 4; i++)
            if (i < scene.Sources.Length && scene.Sources[i] is { } source && Needed(scene, i))
                Prepare(_slots[i], source, scene);

        foreach (var layer in scene.Layers)
            if (layer.Kind != LayerKind.Image)
                PrepareDifference(scene, layer.Source);

        _output = Ensure(_output, width, height, Gl.Rgba8);
        _gl.BindFramebuffer(_output.Framebuffer);
        _gl.Viewport(0, 0, width, height);
        _gl.Clear(Backdrop.R, Backdrop.G, Backdrop.B, 1);
        _gl.Enable(Gl.ScissorTest);
        foreach (var layer in scene.Layers) Draw(scene, layer);
        _gl.Disable(Gl.ScissorTest);

        foreach (var capture in scene.Captures) Read(capture, width, height);
        scene.Captures.Clear();
        _gl.BindTexture(0);
        _gl.UseProgram(0);
        _gl.BindVertexArray(0);
        return _output.Texture;
    }

    private static readonly (float R, float G, float B) Backdrop = (0x0E / 255f, 0x0E / 255f, 0x10 / 255f);

    private static bool Needed(Scene scene, int index)
    {
        foreach (var layer in scene.Layers)
            if (layer.Source == index || layer.Kind != LayerKind.Image && index == 0) return true;
        foreach (var capture in scene.Captures)
            if (capture.Source == index) return true;
        return false;
    }

    private void Prepare(Slot slot, SceneSource source, Scene scene)
    {
        var frame = source.Frame;
        var look = (scene.Channel, scene.ToneMap);
        if (ReferenceEquals(slot.Uploaded, frame) && look.Equals(slot.Look)) return;

        var layout = PixelLayout.Of(frame.Format) ?? throw new NotSupportedException("Bu piksel düzeni çizilemiyor");
        if (!ReferenceEquals(slot.Uploaded, frame)) Upload(slot, frame, layout);
        slot.Uploaded = frame;
        slot.Look = look;
        slot.Revision++;

        var turned = source.Orientation.SwapsAxes;
        int w = turned ? frame.Height : frame.Width, h = turned ? frame.Width : frame.Height;
        slot.Image = Ensure(slot.Image, w, h, _imageFormat);
        _gl.BindFramebuffer(slot.Image.Framebuffer);
        _gl.Viewport(0, 0, w, h);
        _source.Use();
        var color = source.Color;
        var (y0, ys, c0, cs) = layout.Kind is PixelKind.PackedRgba or PixelKind.PlanarGbr
            ? (0, 1 / (Math.Pow(2, layout.Depth) - 1), 0, 0) : color.Scale(layout.Depth);
        _gl.Uniform(_source["uP0"], 0);
        _gl.Uniform(_source["uP1"], 1);
        _gl.Uniform(_source["uP2"], 2);
        _gl.Uniform(_source["uKind"], layout.Kind switch { PixelKind.PlanarYuv => 0, PixelKind.SemiPlanarYuv => 1, PixelKind.Gray => 2, PixelKind.PackedRgba => 3, _ => 4 });
        _gl.Uniform(_source["uDivide"], (float)(1 << layout.Shift));
        _gl.Uniform(_source["uRange"], (float)y0, (float)ys, (float)c0, (float)cs);
        _gl.Uniform(_source["uKrKb"], (float)color.Kr, (float)color.Kb);
        var o = source.Orientation;
        _gl.Uniform(_source["uRotation"], o.A, o.B, o.C, o.D);
        _gl.Uniform(_source["uInSize"], (float)frame.Width, frame.Height);
        _gl.Uniform(_source["uOutSize"], (float)w, h);
        _gl.Uniform(_source["uChromaStep"], 1f / (1 << layout.ChromaShiftX), 1f / (1 << layout.ChromaShiftY));
        var (sx, sy) = ChromaSite(frame, layout);
        _gl.Uniform(_source["uChromaSite"], sx, sy);
        _gl.Uniform(_source["uTransfer"], !scene.ToneMap ? 0
            : color.Transfer == AVColorTransferCharacteristic.AVCOL_TRC_SMPTE2084 ? 1
            : color.Transfer == AVColorTransferCharacteristic.AVCOL_TRC_ARIB_STD_B67 ? 2 : 0);
        _gl.Uniform(_source["uWide"], color.Wide && scene.ToneMap ? 1 : 0);
        _gl.Uniform(_source["uPeak"], (float)color.PeakNits);
        _gl.Uniform(_source["uChannel"], (int)scene.Channel);
        for (var i = layout.Planes - 1; i >= 0; i--)
        {
            _gl.ActiveTexture(i);
            _gl.BindTexture(slot.Planes[i]);
        }

        for (var i = layout.Planes; i < 3; i++)
        {
            // Kullanılmayan örnekleyicilerin de geçerli bir tam sayı dokusuna bağlı olması gerekir.
            _gl.ActiveTexture(i);
            _gl.BindTexture(slot.Planes[0]);
        }

        _gl.DrawFullscreen();
        slot.Image.Mipmaps = false;
        for (var i = 2; i >= 0; i--)
        {
            _gl.ActiveTexture(i);
            _gl.BindTexture(0);
        }
    }

    private static (float X, float Y) ChromaSite(VideoFrame frame, PixelLayout layout)
    {
        var jpeg = frame.Format is AVPixelFormat.AV_PIX_FMT_YUVJ420P or AVPixelFormat.AV_PIX_FMT_YUVJ422P;
        var (x, y) = frame.Ptr->chroma_location switch
        {
            AVChromaLocation.AVCHROMA_LOC_LEFT => (0f, 0.5f),
            AVChromaLocation.AVCHROMA_LOC_CENTER => (0.5f, 0.5f),
            AVChromaLocation.AVCHROMA_LOC_TOPLEFT => (0f, 0f),
            AVChromaLocation.AVCHROMA_LOC_TOP => (0.5f, 0f),
            AVChromaLocation.AVCHROMA_LOC_BOTTOMLEFT => (0f, 1f),
            AVChromaLocation.AVCHROMA_LOC_BOTTOM => (0.5f, 1f),
            _ => jpeg ? (0.5f, 0.5f) : (0f, 0.5f),
        };
        return (layout.ChromaShiftX > 0 ? x : 0, layout.ChromaShiftY > 0 ? y : 0);
    }

    private void Upload(Slot slot, VideoFrame frame, PixelLayout layout)
    {
        var f = frame.Ptr;
        var wide = layout.BytesPerSample == 2;
        for (var i = 0; i < layout.Planes; i++)
        {
            var chroma = i > 0 && layout.Kind is PixelKind.PlanarYuv or PixelKind.SemiPlanarYuv && i > 0;
            var w = chroma ? -(-frame.Width >> layout.ChromaShiftX) : frame.Width;
            var h = chroma ? -(-frame.Height >> layout.ChromaShiftY) : frame.Height;
            var channels = layout.Kind == PixelKind.PackedRgba ? 4 : layout.Kind == PixelKind.SemiPlanarYuv && i == 1 ? 2 : 1;
            var (inner, format) = (channels, wide) switch
            {
                (1, false) => (Gl.R8Ui, Gl.RedInteger), (1, true) => (Gl.R16Ui, Gl.RedInteger),
                (2, false) => (Gl.Rg8Ui, Gl.RgInteger), (2, true) => (Gl.Rg16Ui, Gl.RgInteger),
                (_, false) => (Gl.Rgba8Ui, Gl.RgbaInteger), _ => (Gl.Rgba16Ui, Gl.RgbaInteger),
            };
            var type = wide ? Gl.UnsignedShort : Gl.UnsignedByte;
            _gl.ActiveTexture(0);
            if (slot.Planes[i] == 0 || slot.PlaneSizes[i] != (w, h, inner))
            {
                _gl.DeleteTexture(slot.Planes[i]);
                slot.Planes[i] = _gl.GenTexture();
                _gl.BindTexture(slot.Planes[i]);
                Filter(Gl.Nearest, Gl.Nearest);
                _gl.TexImage(inner, w, h, format, type);
                slot.PlaneSizes[i] = (w, h, inner);
            }
            else
            {
                _gl.BindTexture(slot.Planes[i]);
            }

            var p = (uint)i;
            var pixel = channels * layout.BytesPerSample;
            _gl.PixelStore(Gl.UnpackAlignment, 1);
            _gl.PixelStore(Gl.UnpackSkipRows, 0);
            _gl.PixelStore(Gl.UnpackSkipPixels, 0);
            if (f->linesize[p] % pixel == 0)
            {
                _gl.PixelStore(Gl.UnpackRowLength, f->linesize[p] / pixel);
                _gl.TexSubImage(w, h, format, type, f->data[p]);
            }
            else
            {
                var packed = new byte[w * h * pixel];
                for (var row = 0; row < h; row++)
                    new ReadOnlySpan<byte>(f->data[p] + row * f->linesize[p], w * pixel).CopyTo(packed.AsSpan(row * w * pixel));
                _gl.PixelStore(Gl.UnpackRowLength, 0);
                fixed (byte* data = packed) _gl.TexSubImage(w, h, format, type, data);
            }

            _gl.PixelStore(Gl.UnpackRowLength, 0);
        }
    }

    private void PrepareDifference(Scene scene, int index)
    {
        if (scene.Sources[0] is not { } a || scene.Sources[index] is not { } b) return;
        Slot sa = _slots[0], sb = _slots[index];
        if (sa.Image == null || sb.Image == null) return;
        var key = (sa.Revision, sb.Revision, scene.LumaOnly, b.Placement);
        if (_differences[index] != null && key.Equals(_differenceKeys[index])) return;
        _differenceKeys[index] = key;

        var target = _differences[index] = Ensure(_differences[index], sa.Image.Width, sa.Image.Height, _imageFormat);
        _gl.BindFramebuffer(target.Framebuffer);
        _gl.Viewport(0, 0, target.Width, target.Height);
        _difference.Use();
        _gl.Uniform(_difference["uA"], 0);
        _gl.Uniform(_difference["uB"], 1);
        _gl.Uniform(_difference["uLumaOnly"], scene.LumaOnly ? 1 : 0);
        double perX = a.Placement.Width / target.Width, perY = a.Placement.Height / target.Height;
        _gl.Uniform(_difference["uMap"], (float)(perX / b.Placement.Width), (float)(perY / b.Placement.Height),
            (float)(-b.Placement.X / b.Placement.Width), (float)(-b.Placement.Y / b.Placement.Height));
        _gl.ActiveTexture(1);
        _gl.BindTexture(sb.Image.Texture);
        Filter(sb.Image.Mipmaps ? Gl.LinearMipmapLinear : Gl.Linear, Gl.Linear);
        _gl.ActiveTexture(0);
        _gl.BindTexture(sa.Image.Texture);
        _gl.DrawFullscreen();
        target.Mipmaps = false;
        _gl.ActiveTexture(1);
        _gl.BindTexture(0);
        _gl.ActiveTexture(0);
    }

    private void Draw(Scene scene, Layer layer)
    {
        var image = layer.Kind == LayerKind.Image ? _slots[layer.Source].Image : _differences[layer.Source];
        _gl.Scissor(layer.Clip.X, layer.Clip.Y, layer.Clip.Width, layer.Clip.Height);
        if (image == null || scene.Sources[layer.Source] == null)
        {
            _gl.Clear(Backdrop.R, Backdrop.G, Backdrop.B, 1);
            return;
        }

        var scale = Math.Min(layer.ScaleX, layer.ScaleY);
        var nearest = scale >= scene.NearestFrom;
        _gl.ActiveTexture(0);
        _gl.BindTexture(image.Texture);
        if (scale < 1 && !image.Mipmaps)
        {
            Filter(Gl.LinearMipmapLinear, Gl.Linear);
            _gl.GenerateMipmap();
            image.Mipmaps = true;
        }
        else
        {
            Filter(image.Mipmaps ? Gl.LinearMipmapLinear : Gl.Linear, Gl.Linear);
        }

        _compose.Use();
        _gl.Uniform(_compose["uTexture"], 0);
        double w = image.Width * layer.ScaleX, h = image.Height * layer.ScaleY;
        _gl.Uniform(_compose["uMap"], (float)(1 / w), (float)(1 / h), (float)(-layer.X / w), (float)(-layer.Y / h));
        _gl.Uniform(_compose["uSize"], (float)image.Width, image.Height);
        _gl.Uniform(_compose["uScale"], (float)scale);
        _gl.Uniform(_compose["uLod"], (float)Math.Max(0, -Math.Log2(scale) - 0.25));
        _gl.Uniform(_compose["uNearest"], nearest ? 1 : 0);
        _gl.Uniform(_compose["uGrid"], layer.Grid && scale >= 12 ? 1 : 0);
        _gl.Uniform(_compose["uMode"], (int)layer.Kind);
        _gl.Uniform(_compose["uGain"], (float)scene.Gain);
        _gl.Uniform(_compose["uExposure"], (float)scene.Exposure);
        _gl.Uniform(_compose["uGamma"], (float)scene.Gamma);
        _gl.Uniform(_compose["uBackdrop"], Backdrop.R, Backdrop.G, Backdrop.B);
        _gl.DrawFullscreen();
    }

    private void Read(Capture capture, int width, int height)
    {
        try
        {
            if (capture.Source < 0)
            {
                capture.Complete(ReadCurrent(_output!, width, height));
                return;
            }

            var image = _slots[capture.Source].Image ?? throw new InvalidOperationException("Kare hazır değil");
            var target = Create(image.Width, image.Height, Gl.Rgba8);
            _gl.Viewport(0, 0, image.Width, image.Height);
            _compose.Use();
            _gl.ActiveTexture(0);
            _gl.BindTexture(image.Texture);
            _gl.Uniform(_compose["uTexture"], 0);
            _gl.Uniform(_compose["uMap"], 1f / image.Width, 1f / image.Height, 0, 0);
            _gl.Uniform(_compose["uSize"], (float)image.Width, image.Height);
            _gl.Uniform(_compose["uNearest"], 1);
            _gl.Uniform(_compose["uGrid"], 0);
            _gl.Uniform(_compose["uMode"], 0);
            _gl.Uniform(_compose["uExposure"], 1f);
            _gl.Uniform(_compose["uGamma"], 1f);
            _gl.DrawFullscreen();
            capture.Complete(ReadCurrent(target, image.Width, image.Height));
            Free(target);
        }
        catch (Exception e) when (e is InvalidOperationException or OutOfMemoryException)
        {
            capture.Fail(e);
        }
    }

    private CapturedImage ReadCurrent(Target target, int width, int height)
    {
        _gl.BindFramebuffer(target.Framebuffer);
        var data = new byte[width * height * 4];
        fixed (byte* p = data) _gl.ReadPixels(0, 0, width, height, p);
        return new CapturedImage(data, width, height);
    }

    private Target Ensure(Target? target, int width, int height, int format)
    {
        if (target != null && target.Width == width && target.Height == height && target.Internal == format) return target;
        if (width > MaxTexture || height > MaxTexture) throw new NotSupportedException($"Görüntü ekran kartının sınırını aşıyor ({MaxTexture} piksel)");
        if (target != null) Free(target);
        return Create(width, height, format);
    }

    private Target Create(int width, int height, int format)
    {
        var target = new Target { Width = width, Height = height, Internal = format, Texture = _gl.GenTexture(), Framebuffer = _gl.GenFramebuffer() };
        _gl.ActiveTexture(0);
        _gl.BindTexture(target.Texture);
        Filter(Gl.Linear, Gl.Linear);
        _gl.TexImage(format, width, height, Gl.Rgba, format switch { Gl.Rgba16F => Gl.HalfFloat, Gl.Rgb10A2 => Gl.UInt2101010Rev, _ => Gl.UnsignedByte });
        _gl.BindFramebuffer(target.Framebuffer);
        _gl.AttachTexture(target.Texture);
        return target;
    }

    private void Free(Target target)
    {
        _gl.DeleteFramebuffer(target.Framebuffer);
        _gl.DeleteTexture(target.Texture);
    }

    private void Filter(int min, int mag)
    {
        _gl.TexParameter(Gl.MinFilter, min);
        _gl.TexParameter(Gl.MagFilter, mag);
        _gl.TexParameter(Gl.WrapS, Gl.ClampToEdge);
        _gl.TexParameter(Gl.WrapT, Gl.ClampToEdge);
    }
}
