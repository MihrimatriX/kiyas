using System.Runtime.InteropServices;
using System.Text;
using Avalonia.OpenGL;

namespace Kiyas.App.Rendering;

/// <summary>Kullandığımız OpenGL / OpenGL ES 3.0 işlevleri. Windows'ta ANGLE üzerinden Direct3D 11'e gider.</summary>
internal sealed unsafe class Gl
{
    public const int Texture2D = 0x0DE1, Framebuffer = 0x8D40, ReadFramebuffer = 0x8CA8, ColorAttachment0 = 0x8CE0, FramebufferComplete = 0x8CD5;
    public const int R8Ui = 0x8232, R16Ui = 0x8234, Rg8Ui = 0x8238, Rg16Ui = 0x823A, Rgba8Ui = 0x8D7C, Rgba16Ui = 0x8D76;
    public const int RedInteger = 0x8D94, RgInteger = 0x8228, RgbaInteger = 0x8D99;
    public const int Rgba16F = 0x881A, Rgb10A2 = 0x8059, Rgba8 = 0x8058, Rgba = 0x1908;
    public const int UnsignedByte = 0x1401, UnsignedShort = 0x1403, HalfFloat = 0x140B, UInt2101010Rev = 0x8368;
    public const int MinFilter = 0x2801, MagFilter = 0x2800, WrapS = 0x2802, WrapT = 0x2803, MaxLevel = 0x813D;
    public const int Nearest = 0x2600, Linear = 0x2601, LinearMipmapLinear = 0x2703, ClampToEdge = 0x812F;
    public const int UnpackAlignment = 0x0CF5, UnpackRowLength = 0x0CF2, PackAlignment = 0x0D05;
    public const int Texture0 = 0x84C0, Triangles = 4, ScissorTest = 0x0C11, Blend = 0x0BE2, DepthTest = 0x0B71, StencilTest = 0x0B90, CullFace = 0x0B44;
    public const int VertexShader = 0x8B31, FragmentShader = 0x8B30, CompileStatus = 0x8B81, LinkStatus = 0x8B82;
    public const int ColorBufferBit = 0x4000, MaxTextureSize = 0x0D33, PixelUnpackBuffer = 0x88EC, UnpackSkipRows = 0x0CF3, UnpackSkipPixels = 0x0CF4;
    public const int Renderer = 0x1F01, Version = 0x1F02;

    private readonly delegate* unmanaged<int, uint*, void> _genTextures, _deleteTextures, _genFramebuffers, _deleteFramebuffers, _genVertexArrays;
    private readonly delegate* unmanaged<int, uint, void> _bindTexture, _bindFramebuffer, _bindBuffer, _bindSampler;
    private readonly delegate* unmanaged<int, int, int, void> _texParameteri;
    private readonly delegate* unmanaged<int, int, int, int, int, int, int, int, void*, void> _texImage2D;
    private readonly delegate* unmanaged<int, int, int, int, int, int, int, int, void*, void> _texSubImage2D;
    private readonly delegate* unmanaged<int, int, void> _pixelStorei;
    private readonly delegate* unmanaged<int, void> _generateMipmap, _activeTexture, _enable, _disable, _clear;
    private readonly delegate* unmanaged<int, int, int, uint, int, void> _framebufferTexture2D;
    private readonly delegate* unmanaged<int, int> _checkFramebufferStatus;
    private readonly delegate* unmanaged<int, int, int, int, void> _viewport, _scissor;
    private readonly delegate* unmanaged<float, float, float, float, void> _clearColor;
    private readonly delegate* unmanaged<byte, byte, byte, byte, void> _colorMask;
    private readonly delegate* unmanaged<int, int, int, void> _drawArrays;
    private readonly delegate* unmanaged<uint, void> _bindVertexArray, _useProgram, _compileShader, _linkProgram, _deleteShader;
    private readonly delegate* unmanaged<int, uint> _createShader;
    private readonly delegate* unmanaged<uint> _createProgram;
    private readonly delegate* unmanaged<uint, int, byte**, int*, void> _shaderSource;
    private readonly delegate* unmanaged<uint, uint, void> _attachShader;
    private readonly delegate* unmanaged<uint, int, int*, void> _getShaderiv, _getProgramiv;
    private readonly delegate* unmanaged<uint, int, int*, byte*, void> _getShaderInfoLog, _getProgramInfoLog;
    private readonly delegate* unmanaged<uint, byte*, int> _getUniformLocation;
    private readonly delegate* unmanaged<int, int, void> _uniform1i;
    private readonly delegate* unmanaged<int, float, void> _uniform1f;
    private readonly delegate* unmanaged<int, float, float, void> _uniform2f;
    private readonly delegate* unmanaged<int, float, float, float, void> _uniform3f;
    private readonly delegate* unmanaged<int, float, float, float, float, void> _uniform4f;
    private readonly delegate* unmanaged<int, int, int, int, int, int, void*, void> _readPixels;
    private readonly delegate* unmanaged<int> _getError;
    private readonly delegate* unmanaged<int, int*, void> _getIntegerv;

    public Gl(GlInterface gl, bool es)
    {
        IsEs = es;
        IntPtr F(string name)
        {
            var p = gl.GetProcAddress(name);
            return p != 0 ? p : throw new NotSupportedException($"Ekran kartı sürücüsünde {name} yok");
        }

        _genTextures = (delegate* unmanaged<int, uint*, void>)F("glGenTextures");
        _deleteTextures = (delegate* unmanaged<int, uint*, void>)F("glDeleteTextures");
        _genFramebuffers = (delegate* unmanaged<int, uint*, void>)F("glGenFramebuffers");
        _deleteFramebuffers = (delegate* unmanaged<int, uint*, void>)F("glDeleteFramebuffers");
        _genVertexArrays = (delegate* unmanaged<int, uint*, void>)F("glGenVertexArrays");
        _bindTexture = (delegate* unmanaged<int, uint, void>)F("glBindTexture");
        _bindFramebuffer = (delegate* unmanaged<int, uint, void>)F("glBindFramebuffer");
        _bindBuffer = (delegate* unmanaged<int, uint, void>)F("glBindBuffer");
        _bindSampler = (delegate* unmanaged<int, uint, void>)F("glBindSampler");
        _texParameteri = (delegate* unmanaged<int, int, int, void>)F("glTexParameteri");
        _texImage2D = (delegate* unmanaged<int, int, int, int, int, int, int, int, void*, void>)F("glTexImage2D");
        _texSubImage2D = (delegate* unmanaged<int, int, int, int, int, int, int, int, void*, void>)F("glTexSubImage2D");
        _pixelStorei = (delegate* unmanaged<int, int, void>)F("glPixelStorei");
        _generateMipmap = (delegate* unmanaged<int, void>)F("glGenerateMipmap");
        _activeTexture = (delegate* unmanaged<int, void>)F("glActiveTexture");
        _enable = (delegate* unmanaged<int, void>)F("glEnable");
        _disable = (delegate* unmanaged<int, void>)F("glDisable");
        _clear = (delegate* unmanaged<int, void>)F("glClear");
        _framebufferTexture2D = (delegate* unmanaged<int, int, int, uint, int, void>)F("glFramebufferTexture2D");
        _checkFramebufferStatus = (delegate* unmanaged<int, int>)F("glCheckFramebufferStatus");
        _viewport = (delegate* unmanaged<int, int, int, int, void>)F("glViewport");
        _scissor = (delegate* unmanaged<int, int, int, int, void>)F("glScissor");
        _clearColor = (delegate* unmanaged<float, float, float, float, void>)F("glClearColor");
        _colorMask = (delegate* unmanaged<byte, byte, byte, byte, void>)F("glColorMask");
        _drawArrays = (delegate* unmanaged<int, int, int, void>)F("glDrawArrays");
        _bindVertexArray = (delegate* unmanaged<uint, void>)F("glBindVertexArray");
        _useProgram = (delegate* unmanaged<uint, void>)F("glUseProgram");
        _compileShader = (delegate* unmanaged<uint, void>)F("glCompileShader");
        _linkProgram = (delegate* unmanaged<uint, void>)F("glLinkProgram");
        _deleteShader = (delegate* unmanaged<uint, void>)F("glDeleteShader");
        _createShader = (delegate* unmanaged<int, uint>)F("glCreateShader");
        _createProgram = (delegate* unmanaged<uint>)F("glCreateProgram");
        _shaderSource = (delegate* unmanaged<uint, int, byte**, int*, void>)F("glShaderSource");
        _attachShader = (delegate* unmanaged<uint, uint, void>)F("glAttachShader");
        _getShaderiv = (delegate* unmanaged<uint, int, int*, void>)F("glGetShaderiv");
        _getProgramiv = (delegate* unmanaged<uint, int, int*, void>)F("glGetProgramiv");
        _getShaderInfoLog = (delegate* unmanaged<uint, int, int*, byte*, void>)F("glGetShaderInfoLog");
        _getProgramInfoLog = (delegate* unmanaged<uint, int, int*, byte*, void>)F("glGetProgramInfoLog");
        _getUniformLocation = (delegate* unmanaged<uint, byte*, int>)F("glGetUniformLocation");
        _uniform1i = (delegate* unmanaged<int, int, void>)F("glUniform1i");
        _uniform1f = (delegate* unmanaged<int, float, void>)F("glUniform1f");
        _uniform2f = (delegate* unmanaged<int, float, float, void>)F("glUniform2f");
        _uniform3f = (delegate* unmanaged<int, float, float, float, void>)F("glUniform3f");
        _uniform4f = (delegate* unmanaged<int, float, float, float, float, void>)F("glUniform4f");
        _readPixels = (delegate* unmanaged<int, int, int, int, int, int, void*, void>)F("glReadPixels");
        _getError = (delegate* unmanaged<int>)F("glGetError");
        _getIntegerv = (delegate* unmanaged<int, int*, void>)F("glGetIntegerv");
    }

    public bool IsEs { get; }

    public uint GenTexture() { uint id; _genTextures(1, &id); return id; }
    public void DeleteTexture(uint id) { if (id != 0) _deleteTextures(1, &id); }
    public uint GenFramebuffer() { uint id; _genFramebuffers(1, &id); return id; }
    public void DeleteFramebuffer(uint id) { if (id != 0) _deleteFramebuffers(1, &id); }
    public uint GenVertexArray() { uint id; _genVertexArrays(1, &id); return id; }
    public void BindTexture(uint id) => _bindTexture(Texture2D, id);
    public void BindFramebuffer(uint id) => _bindFramebuffer(Framebuffer, id);
    public void BindUnpackBuffer(uint id) => _bindBuffer(PixelUnpackBuffer, id);
    public void BindSampler(int unit, uint id) => _bindSampler(unit, id);
    public void TexParameter(int name, int value) => _texParameteri(Texture2D, name, value);
    public void TexImage(int internalFormat, int width, int height, int format, int type) => _texImage2D(Texture2D, 0, internalFormat, width, height, 0, format, type, null);
    public void TexSubImage(int width, int height, int format, int type, void* data) => _texSubImage2D(Texture2D, 0, 0, 0, width, height, format, type, data);
    public void PixelStore(int name, int value) => _pixelStorei(name, value);
    public void GenerateMipmap() => _generateMipmap(Texture2D);
    public void ActiveTexture(int unit) => _activeTexture(Texture0 + unit);
    public void Enable(int cap) => _enable(cap);
    public void Disable(int cap) => _disable(cap);
    public void Clear(float r, float g, float b, float a) { _clearColor(r, g, b, a); _clear(ColorBufferBit); }
    public void AttachTexture(uint texture) => _framebufferTexture2D(Framebuffer, ColorAttachment0, Texture2D, texture, 0);
    public int FramebufferStatus() => _checkFramebufferStatus(Framebuffer);
    public void Viewport(int x, int y, int w, int h) => _viewport(x, y, w, h);
    public void Scissor(int x, int y, int w, int h) => _scissor(x, y, Math.Max(w, 0), Math.Max(h, 0));
    public void ColorMaskAll() => _colorMask(1, 1, 1, 1);
    public void DrawFullscreen() => _drawArrays(Triangles, 0, 3);
    public void BindVertexArray(uint id) => _bindVertexArray(id);
    public void UseProgram(uint id) => _useProgram(id);
    public void Uniform(int at, int v) { if (at >= 0) _uniform1i(at, v); }
    public void Uniform(int at, float v) { if (at >= 0) _uniform1f(at, v); }
    public void Uniform(int at, float x, float y) { if (at >= 0) _uniform2f(at, x, y); }
    public void Uniform(int at, float x, float y, float z) { if (at >= 0) _uniform3f(at, x, y, z); }
    public void Uniform(int at, float x, float y, float z, float w) { if (at >= 0) _uniform4f(at, x, y, z, w); }
    public void ReadPixels(int x, int y, int w, int h, void* data) { _pixelStorei(PackAlignment, 4); _readPixels(x, y, w, h, Rgba, UnsignedByte, data); }
    public int Error() => _getError();
    public int GetInteger(int name) { int v; _getIntegerv(name, &v); return v; }

    public uint BuildProgram(string vertex, string fragment)
    {
        var program = _createProgram();
        var v = Compile(VertexShader, vertex);
        var f = Compile(FragmentShader, fragment);
        _attachShader(program, v);
        _attachShader(program, f);
        _linkProgram(program);
        int ok;
        _getProgramiv(program, LinkStatus, &ok);
        if (ok == 0)
        {
            var log = stackalloc byte[4096];
            int n;
            _getProgramInfoLog(program, 4095, &n, log);
            throw new NotSupportedException("Gölgelendirici bağlanamadı: " + Encoding.UTF8.GetString(log, n));
        }

        _deleteShader(v);
        _deleteShader(f);
        return program;
    }

    private uint Compile(int kind, string source)
    {
        var header = IsEs
            ? "#version 300 es\nprecision highp float;\nprecision highp int;\nprecision highp sampler2D;\nprecision highp usampler2D;\n"
            : "#version 330 core\n";
        var bytes = Encoding.UTF8.GetBytes(header + source + "\0");
        var shader = _createShader(kind);
        fixed (byte* p = bytes)
        {
            var text = p;
            _shaderSource(shader, 1, &text, null);
        }

        _compileShader(shader);
        int ok;
        _getShaderiv(shader, CompileStatus, &ok);
        if (ok == 0)
        {
            var log = stackalloc byte[4096];
            int n;
            _getShaderInfoLog(shader, 4095, &n, log);
            throw new NotSupportedException("Gölgelendirici derlenemedi: " + Encoding.UTF8.GetString(log, n));
        }

        return shader;
    }

    public int Location(uint program, string name)
    {
        fixed (byte* p = Encoding.ASCII.GetBytes(name + "\0")) return _getUniformLocation(program, p);
    }
}

/// <summary>Program ve adıyla erişilen değişkenleri.</summary>
internal sealed class Shader(Gl gl, string vertex, string fragment)
{
    private readonly Dictionary<string, int> _locations = [];
    public uint Id { get; } = gl.BuildProgram(vertex, fragment);

    public int this[string name]
    {
        get
        {
            if (!_locations.TryGetValue(name, out var at)) _locations[name] = at = gl.Location(Id, name);
            return at;
        }
    }

    public void Use() => gl.UseProgram(Id);
}
