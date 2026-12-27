using System.Globalization;

namespace Kiyas.App.Services;

public static class Format
{
    public static readonly CultureInfo Culture = CultureInfo.GetCultureInfo("tr-TR");

    public static string Size(long bytes) => bytes switch
    {
        <= 0 => "",
        < 1000 => $"{bytes}\u00A0B",
        < 1_000_000 => string.Format(Culture, "{0:0.#}\u00A0KB", bytes / 1e3),
        < 1_000_000_000 => string.Format(Culture, bytes < 10_000_000 ? "{0:0.00}\u00A0MB" : "{0:0.0}\u00A0MB", bytes / 1e6),
        _ => string.Format(Culture, "{0:0.00}\u00A0GB", bytes / 1e9),
    };

    public static string Rate(double bits) => bits switch
    {
        <= 0 => "",
        < 1e6 => string.Format(Culture, "{0:0}\u00A0kb/sn", bits / 1e3),
        < 1e7 => string.Format(Culture, "{0:0.00}\u00A0Mb/sn", bits / 1e6),
        _ => string.Format(Culture, "{0:0.0}\u00A0Mb/sn", bits / 1e6),
    };

    public static string Time(double seconds, bool millis = true)
    {
        var sign = seconds < 0 ? "-" : "";
        var total = (long)Math.Round(Math.Abs(seconds) * 1000);
        long h = total / 3600000, m = total / 60000 % 60, s = total / 1000 % 60;
        var text = h > 0 ? $"{sign}{h}:{m:00}:{s:00}" : $"{sign}{m}:{s:00}";
        return millis ? $"{text},{total % 1000:000}" : text;
    }

    public static string Number(double value, string pattern = "0.##") => value.ToString(pattern, Culture);
}
