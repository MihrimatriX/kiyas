using System.Globalization;
using Avalonia.Threading;
using Kiyas.App.Views;

namespace Kiyas.App.Services;

/// <summary>
/// Otomatik deneme: KIYAS_DENEME ortam değişkenindeki dosyada her satır bir komuttur. Uygulamayı arayüz iş parçacığında
/// sürer ve görünümü PNG'ye yazar; ekran görüntüsü alınamayan ortamlarda çizimi doğrulamak için.
/// </summary>
internal sealed class TestDriver(MainWindow window, MainModel model)
{
    public async Task Run(string script)
    {
        var log = Path.ChangeExtension(script, ".log");
        var clock = System.Diagnostics.Stopwatch.StartNew();
        void Log(string text) => File.AppendAllText(log, $"[{clock.Elapsed.TotalSeconds:0.0}] {text}\n");
        File.WriteAllText(log, "");
        try
        {
            foreach (var line in await File.ReadAllLinesAsync(script))
            {
                var part = line.Split(' ', 2, StringSplitOptions.TrimEntries);
                var arg = part.Length > 1 ? part[1] : "";
                double Number() => double.Parse(arg, CultureInfo.InvariantCulture);
                switch (part[0])
                {
                    case "": break;
                    case "bekle": await Task.Delay((int)(Number() * 1000)); break;
                    case "mod": model.View.Mode = Enum.Parse<ViewMode>(arg); break;
                    case "git": model.Session.Seek(Number()); await Ready(); break;
                    case "adim": model.Session.Step((int)Number()); await Ready(); break;
                    case "oynat": model.Session.Playing = true; break;
                    case "dur": model.Session.Playing = false; break;
                    case "yakin": window.Canvas.ZoomTo(Number()); break;
                    case "sekme": model.Tab = Enum.Parse<PanelTab>(arg); break;
                    case "isi": model.View.Heat = arg == "1"; break;
                    case "yaz":
                        var image = await window.Canvas.Capture(-1);
                        await ImageFile.SavePng(arg, image);
                        Log($"yazıldı {arg} {image.Width}x{image.Height}");
                        break;
                    case "olc":
                        model.Settings.Vmaf = arg != "vmafsiz";
                        await model.Measure.Run(false);
                        foreach (var (item, r) in model.Measure.Results) Log($"{item.Letter} VMAF {r.Vmaf?.Mean:0.000} ({r.Model}) PSNR {r.Psnr.Mean:0.000} SSIM {r.Ssim.Mean:0.00000} {r.Frames.Length} kare {r.Seconds:0.0} sn {string.Join(" | ", r.Notes)}");
                        if (model.Measure.Error != null) Log("ölçüm hatası: " + model.Measure.Error);
                        break;
                    case "kare":
                        await model.Measure.MeasureStill();
                        foreach (var (item, r) in model.Measure.Stills) Log($"{item.Letter} kare SSIMULACRA2 {r.Ssimulacra2:0.00} PSNR {r.Psnr:0.00} SSIM {r.Ssim:0.0000}");
                        break;
                    case "hizala": await window.Align.Find(model.Session.Items[(int)Number()]); Log($"kayma {model.Session.Items[(int)Number()].Offset:0.0000}"); break;
                    case "kaydir": window.Align.Shift(model.Session.Items[model.View.Against], (int)Number()); await Ready(); break;
                    case "gorunumyaz": await window.SaveView(arg); Log("görünüm " + arg); break;
                    case "kareyaz": Log("kareler " + await window.SaveFrames(arg)); break;
                    case "sayfayaz": await window.SaveHtml(arg); Log($"sayfa {arg} {new FileInfo(arg).Length / 1e6:0.0} MB"); break;
                    case "csvyaz": File.WriteAllText(arg, model.Measure.Csv()); Log("csv " + arg); break;
                    case "ses": window.Sound.Choose((int)Number()); break;
                    case "buyutec": model.View.Loupe = arg == "1"; break;
                    case "kanal": model.View.Channel = Enum.Parse<Rendering.ChannelView>(arg); break;
                    case "poz": model.View.ExposureStops = Number(); break;
                    case "ton": model.View.ToneMap = arg == "1"; break;
                    case "yatay": model.View.SplitHorizontal = arg == "1"; break;
                    case "bol": model.View.Split = Number(); break;
                    case "yanip": model.View.Blink = arg == "1"; break;
                    case "hiz": model.Session.Speed = Number(); break;
                    case "donanim": model.Hardware = arg == "1"; await Task.Delay(300); await Ready(); break;
                    case "karsi": model.View.Against = (int)Number(); break;
                    case "goster": model.View.Flip = (int)Number(); break;
                    case "sigdir": model.View.Fit = true; break;
                    case "merkez": var c = arg.Split(' '); model.View.CenterX = double.Parse(c[0], CultureInfo.InvariantCulture); model.View.CenterY = double.Parse(c[1], CultureInfo.InvariantCulture); break;
                    case "durum":
                        Log($"{window.Canvas.Device} | konum {model.Session.Position:0.000} gösterilen {model.Session.ShownTime:0.000} | sn'de {window.Canvas.ShownPerSecond} kare, çözüm {string.Join('/', model.Session.Items.Select(i => i.Source.DecodeSpeed.ToString("0")))} | bekleme {model.Session.Stalling} | ses sapma {window.Sound.Player?.Drift * 1000:0} ms, yeniden {window.Sound.Player?.Resyncs}{(window.Sound.Player?.Behind == true ? " SUSTU" : "")}, {window.Sound.Player?.Error} | donanım {string.Join('/', model.Session.Items.Select(i => i.Source.IsHardware ? 1 : 0))} | {window.Canvas.Failure}");
                        break;
                    case "kapat": window.Close(); return;
                    default: Log("bilinmeyen: " + line); break;
                }
            }
        }
        catch (Exception e)
        {
            Log("HATA " + e);
        }

        Log("bitti");
    }

    private async Task Ready()
    {
        for (var i = 0; i < 200 && (model.Session.NeedsTicks || model.Loading); i++) await Task.Delay(25);
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
    }
}
