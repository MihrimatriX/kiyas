using System.Text.Json;

namespace Kiyas.App.Services;

/// <summary>Ayarların durduğu yer: uygulamanın yanı (taşınabilir), yazılamıyorsa kullanıcı klasörü.</summary>
public static class AppFiles
{
    private static string? _folder;

    public static string Folder
    {
        get
        {
            if (_folder != null) return _folder;
            if (Environment.GetEnvironmentVariable("KIYAS_AYAR") is { Length: > 0 } custom) return _folder = Directory.CreateDirectory(custom).FullName;
            var beside = Path.Combine(AppContext.BaseDirectory, "ayarlar");
            try
            {
                Directory.CreateDirectory(beside);
                var probe = Path.Combine(beside, ".deneme");
                File.WriteAllText(probe, "");
                File.Delete(probe);
                return _folder = beside;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return _folder = Directory.CreateDirectory(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Kiyas")).FullName;
            }
        }
    }
}

public static class CrashLog
{
    public static void Write(Exception e)
    {
        try { File.AppendAllText(Path.Combine(AppFiles.Folder, "hata.txt"), $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}\n{e}\n\n"); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}

public sealed class AppSettings
{
    public List<string[]> Recent { get; set; } = [];
    public bool Hardware { get; set; }
    public bool PanelOpen { get; set; } = true;
    public double Volume { get; set; } = 0.8;
    public bool Vmaf { get; set; } = true;
    public int VmafStep { get; set; } = 1;
    public string VmafModel { get; set; } = "auto";
    public double Width { get; set; } = 1500;
    public double Height { get; set; } = 900;
    public bool Maximized { get; set; }
    /// <summary>Fareyle neler yapıldığı bir kez söylendi.</summary>
    public bool MouseHint { get; set; }

    private static string File => Path.Combine(AppFiles.Folder, "ayarlar.json");

    public static AppSettings Load()
    {
        try { return JsonSerializer.Deserialize<AppSettings>(System.IO.File.ReadAllText(File)) ?? new(); }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { return new(); }
    }

    public void Save()
    {
        try { System.IO.File.WriteAllText(File, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true })); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    public void Remember(string[] files)
    {
        Recent.RemoveAll(r => r.SequenceEqual(files));
        Recent.Insert(0, files);
        if (Recent.Count > 8) Recent.RemoveRange(8, Recent.Count - 8);
    }
}
