using System.Diagnostics;

namespace Kiyas.App.Services;

public static class Shell
{
    public static void Reveal(string path)
    {
        try
        {
            if (OperatingSystem.IsWindows()) Process.Start("explorer.exe", $"/select,\"{path}\"");
            else Process.Start(new ProcessStartInfo("xdg-open", [Path.GetDirectoryName(path) ?? "/"]));
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) { }
    }
}
