using Xunit;
namespace Kiyas.Tests;

/// <summary>Testler gerçek dosyalarla çalışır; araclar/ornek.sh üretir. Klasör: KIYAS_ORNEK ya da deponun kökündeki "ornek".</summary>
public static class Samples
{
    public static string Folder { get; } = Environment.GetEnvironmentVariable("KIYAS_ORNEK") is { Length: > 0 } custom ? custom : Path.Combine(Root(), "ornek");

    private static string Root()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent)
            if (System.IO.File.Exists(Path.Combine(d.FullName, "Kiyas.slnx"))) return d.FullName;
        return AppContext.BaseDirectory;
    }

    public static string File(string name)
    {
        var path = Path.Combine(Folder, name);
        Assert.SkipUnless(System.IO.File.Exists(path), $"Örnek dosya yok: {name}");
        return path;
    }
}
