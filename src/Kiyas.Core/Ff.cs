using System.Runtime.InteropServices;
using FFmpeg.AutoGen;

namespace Kiyas.Core;

/// <summary>FFmpeg kitaplıklarını yükler ve ortak yardımcıları taşır.</summary>
public static unsafe class Ff
{
    private static readonly object Gate = new();
    private static bool _ready;

    public const string MissingMessage = "FFmpeg kitaplıkları yüklenemedi. Uygulama klasörünü zip'ten eksiksiz çıkardığından emin ol.";

    public static void Init()
    {
        lock (Gate)
        {
            if (_ready) return;
            ffmpeg.RootPath = FindLibraries();
            try
            {
                DynamicallyLoadedBindings.ThrowErrorIfFunctionNotFound = true;
                DynamicallyLoadedBindings.FunctionResolver = new WideResolver();
                DynamicallyLoadedBindings.Initialize();
                _ = ffmpeg.avcodec_version();
            }
            catch (Exception e) when (e is DllNotFoundException or NotSupportedException or EntryPointNotFoundException)
            {
                throw new MediaException(MissingMessage, e);
            }

            ffmpeg.av_log_set_level(ffmpeg.AV_LOG_QUIET);
            _ready = true;
        }
    }

    /// <summary>
    /// Kitaplığın kendi çözümleyicisi Windows'ta ANSI LoadLibrary kullanır; klasör adında sistem kod sayfasında
    /// olmayan bir harf varsa (İngilizce Windows'ta ğ, ş gibi) yükleyemez. NativeLibrary Unicode yolla açar.
    /// </summary>
    private sealed class WideResolver : FunctionResolverBase
    {
        protected override string GetNativeLibraryName(string libraryName, int version)
            => OperatingSystem.IsWindows() ? $"{libraryName}-{version}.dll"
                : OperatingSystem.IsMacOS() ? $"lib{libraryName}.{version}.dylib" : $"lib{libraryName}.so.{version}";

        protected override IntPtr LoadNativeLibrary(string libraryName)
            => NativeLibrary.TryLoad(libraryName, out var handle) ? handle : IntPtr.Zero;

        protected override IntPtr FindFunctionPointer(IntPtr nativeLibraryHandle, string functionName)
            => NativeLibrary.TryGetExport(nativeLibraryHandle, functionName, out var address) ? address : IntPtr.Zero;
    }

    private static string FindLibraries()
    {
        var fromEnv = Environment.GetEnvironmentVariable("KIYAS_FFMPEG");
        if (!string.IsNullOrEmpty(fromEnv)) return fromEnv;

        var app = AppContext.BaseDirectory;
        foreach (var candidate in new[] { Path.Combine(app, "ffmpeg"), Path.Combine(app, "runtimes", "win-x64", "native"), app })
        {
            if (Directory.Exists(candidate) && Directory.EnumerateFiles(candidate, "*avcodec*").Any())
                return candidate;
        }

        return app;
    }

    public static string Version => ffmpeg.av_version_info();

    public static bool HasFilter(string name)
    {
        Init();
        return ffmpeg.avfilter_get_by_name(name) != null;
    }

    public static string Error(int code)
    {
        var buffer = stackalloc byte[256];
        ffmpeg.av_strerror(code, buffer, 256);
        return Marshal.PtrToStringUTF8((IntPtr)buffer) ?? code.ToString();
    }

    public static int Check(int code, string what)
        => code >= 0 ? code : throw new MediaException($"{what}: {Error(code)}");

    public static string Text(byte* p) => p == null ? "" : Marshal.PtrToStringUTF8((IntPtr)p) ?? "";

    public static string? Tag(AVDictionary* dictionary, string key)
    {
        var entry = ffmpeg.av_dict_get(dictionary, key, null, 0);
        return entry == null ? null : Text(entry->value);
    }

    public static double Q(AVRational r) => r.den == 0 ? 0 : (double)r.num / r.den;
}

public sealed class MediaException(string message, Exception? inner = null) : Exception(message, inner);
