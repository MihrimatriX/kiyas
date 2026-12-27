using System.Runtime.InteropServices;
using Avalonia;
using Kiyas.App.Services;
using Kiyas.Core;

namespace Kiyas.App;

internal static class Program
{
    /// <summary>Komut satırından gelen dosyalar (tam yol).</summary>
    public static string[] Files { get; private set; } = [];

    [STAThread]
    public static int Main(string[] args)
    {
        Files = [.. args.Where(a => !a.StartsWith("--", StringComparison.Ordinal)).Select(Path.GetFullPath)];
        // VMAF günlüğü göreli yolla yazılır; Türkçe karakterli kullanıcı klasörleri böylece sorun çıkarmaz.
        var work = Path.Combine(Path.GetTempPath(), "Kiyas");
        Directory.CreateDirectory(work);
        Environment.CurrentDirectory = work;
        try
        {
            return BuildAvaloniaApp().StartWithClassicDesktopLifetime(args, Avalonia.Controls.ShutdownMode.OnMainWindowClose);
        }
        catch (Exception e)
        {
            CrashLog.Write(e);
            if (!OperatingSystem.IsWindows()) throw;
            MessageBoxW(0, e is MediaException ? e.Message : $"Kıyas beklenmedik bir hatayla kapandı.\n\n{e.Message}", "Kıyas", 0x10);
            return 1;
        }
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int MessageBoxW(nint owner, string text, string caption, uint type);

    public static AppBuilder BuildAvaloniaApp()
    {
        var builder = AppBuilder.Configure<App>().UsePlatformDetect().WithInterFont().LogToTrace();
        if (OperatingSystem.IsWindows())
        {
            // Sorun giderme: ANGLE (Direct3D 11) yerine sürücünün kendi OpenGL'i denenebilir.
            if (Environment.GetEnvironmentVariable("KIYAS_CIZIM") == "wgl")
                builder = builder.With(new Win32PlatformOptions
                {
                    RenderingMode = [Win32RenderingMode.Wgl],
                    CompositionMode = [Win32CompositionMode.RedirectionSurface],
                });
        }
        else
        {
            builder = builder.With(new X11PlatformOptions
            {
                GlxRendererBlacklist = [],
                RenderingMode = [X11RenderingMode.Glx, X11RenderingMode.Egl, X11RenderingMode.Software],
            });
        }

        return builder;
    }
}
