# Kıyas

Yeniden kodladığın video ve resimleri özgünüyle yan yana koyup kare kare, piksel piksel karşılaştıran Windows uygulaması. Farkı gözle gösterir, sayıyla da ölçer: VMAF, PSNR, SSIM ve SSIMULACRA2.

![Sürgü görünümü](ekranlar/1-surgu.png)

## Neler yapar

- **Dört görünüm:** sürgü, yan yana (en çok dört dosya), fark (ısı haritası) ve aynı yerde değiştirme.
- **Yakından bakma:** %3200'e kadar yakınlaştırma, piksel ızgarası, büyüteç, imlecin altındaki piksel değerleri.
- **Ölçüm:** VMAF, PSNR, SSIM; resimde ve tek karede SSIMULACRA2. En kötü anlara tıklayıp gidilir, sonuç CSV olarak kaydedilir.
- **Dosya bilgisi:** codec, kodlayıcı ayarları, kare türleri, renk bilgisi, bit hızı ve kare boyutu çizelgesi. A'dan farklı olanlar parlak yazılır.
- **Hizalama:** başlangıcı kayık dosyaları kendiliğinden ya da elle eşler. Farklı çözünürlük, kırpma ve bit derinliği eşlenir.
- **Renk grafikleri:** histogram, dalga formu, vektörskop. HDR, SDR'ye çevrilerek gösterilir.
- **Dışa aktarma:** PNG, tek tek kareler ve tarayıcıda açılan tek dosyalık karşılaştırma sayfası.

| Yan yana | Fark ve grafikler |
| --- | --- |
| ![Dört dosya yan yana](ekranlar/2-dort-dosya-yan-yana.png) | ![Fark ve grafikler](ekranlar/3-fark-ve-grafikler.png) |
| **VMAF ölçümü** | **Resim ve puanları** |
| ![VMAF ölçümü](ekranlar/4-vmaf-olcumu-windows-surumu.png) | ![Resim ve puanları](ekranlar/5-resim-ve-puanlari.png) |

Kısayollar ve kullanım: [paket/BENIOKU.txt](paket/BENIOKU.txt)

## Derleme

Gereken tek şey [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0). FFmpeg DLL'leri NuGet'ten kendiliğinden iner.

Geliştirirken:

```powershell
dotnet run --project src/Kiyas.App -- kaynak.mp4 yeni.mkv
```

Dağıtılacak klasör (tek exe, .NET kurulumu istemez):

```powershell
dotnet publish src/Kiyas.App -c Release -r win-x64 -o yayin/Kiyas
```

## Testler

```bash
araclar/ornek.sh     # örnek dosyaları üretir, Linux ya da WSL
dotnet test
```

Testler gerçek video ve resim dosyalarıyla çalışır. Örnek dosyalar büyük olduğu için depoda durmaz; yoksa o testler atlanır. Bir test, sonucu `ffmpeg` komutuyla karşılaştırdığı için `ffmpeg` PATH'te olmalı.

Linux'ta uygulama ve testler FFmpeg 7.1 paylaşımlı kitaplıklarını ister; klasörü `KIYAS_FFMPEG` ile gösterilir.

## Yapı

| Klasör | İçinde |
| --- | --- |
| `src/Kiyas.Core` | Arayüzden bağımsız motor: çözme, kare önbelleği, eşleme, ölçüm, SSIMULACRA2, ses |
| `src/Kiyas.App` | Avalonia arayüzü ve ekran kartında çizim (gölgelendiriciler `Rendering/Shaders.cs`) |
| `tests/Kiyas.Tests` | xUnit testleri |
| `araclar` | Örnek dosya üreten betik |
| `paket` | Yayınla birlikte giden BENIOKU |

Teknoloji: .NET 10, Avalonia 12, süreç içinde FFmpeg 7.1 (FFmpeg.AutoGen), Windows'ta Direct3D 11 üzerinden çizim (ANGLE).

| Ortam değişkeni | Ne yapar |
| --- | --- |
| `KIYAS_CIZIM=wgl` | Windows'ta ANGLE yerine sürücünün kendi OpenGL'i ile çizer |
| `KIYAS_FFMPEG` | FFmpeg kitaplıklarının klasörü |
| `KIYAS_AYAR` | Ayarların tutulduğu klasör |
| `KIYAS_ORNEK` | Test örneklerinin klasörü |
| `KIYAS_DENEME` | Arayüzü bir komut dosyasıyla sürer (`Services/TestDriver.cs`) |

## Denenenler

Linux'ta bütün testler ve görünümler, Wine altında Windows paketi denendi. PSNR, SSIM ve VMAF, `ffmpeg` komutunun sonucuyla aynı çıktı.

Henüz denenmeyenler: gerçek Windows, gerçek ekran kartı, oynatmanın akıcılığı, ekran kartında video çözme (menüde "deneysel"), sürükleyip bırakma ve HEIC.

Eksikleri: HDR ekrana gerçek HDR vermez, XPSNR yok, arayüz yalnız Türkçe.

## Lisans

NuGet'ten gelen FFmpeg 7.1, GPL ile derlenmiş bir sürümdür. Uygulamayı FFmpeg'le birlikte başkalarına dağıtmak, onu da GPL ile ve kaynak koduyla vermeyi gerektirir. SSIMULACRA2 yöntemi Cloudinary'nindir (BSD). Yazı tipi Inter (SIL OFL).

Ekran görüntülerindeki fotoğraflar: Matt McNulty ve Ryan Stone (CC0), Makis Chourdakis (CC BY-SA 2.0).
