# Kıyas

Yeniden kodladığın video ve resimleri özgünüyle yan yana koyup kare kare, piksel piksel karşılaştıran Windows uygulaması. Farkı gözle gösterir, sayıyla da ölçer: VMAF, PSNR, SSIM ve SSIMULACRA2.

**[Tanıtım sayfası](https://mihrimatrix.github.io/kiyas/)** · **[Son sürümü indir](https://github.com/MihrimatriX/kiyas/releases/latest)** (64 bit Windows 10/11, kurulum istemez)

![Sürgü görünümü](docs/ekranlar/1-surgu.png)

## Neler yapar

- **Dört görünüm:** sürgü, yan yana (en çok dört dosya), fark (ısı haritası) ve aynı yerde değiştirme.
- **Yakından bakma:** tekerlekle %6400'e kadar yakınlaştırma, sağ tuşla açılan ve aynı yeri her dosyada büyüten mercek, piksel ızgarası, imlecin altındaki piksel değerleri.
- **Ölçüm:** VMAF, PSNR, SSIM; resimde ve tek karede SSIMULACRA2. En kötü anlara tıklayıp gidilir, sonuç CSV olarak kaydedilir.
- **Dosya bilgisi:** codec, kodlayıcı ayarları, kare türleri, renk bilgisi, bit hızı ve kare boyutu çizelgesi. A'dan farklı olanlar parlak yazılır.
- **Hizalama:** başlangıcı kayık dosyaları kendiliğinden ya da elle eşler. Farklı çözünürlük, kırpma ve bit derinliği eşlenir.
- **Renk grafikleri:** histogram, dalga formu, vektörskop. HDR, SDR'ye çevrilerek gösterilir.
- **Dışa aktarma:** PNG, tek tek kareler ve tarayıcıda açılan tek dosyalık karşılaştırma sayfası.

| Yan yana | Fark ve grafikler |
| --- | --- |
| ![Dört dosya yan yana](docs/ekranlar/2-dort-dosya-yan-yana.png) | ![Fark ve grafikler](docs/ekranlar/3-fark-ve-grafikler.png) |
| **VMAF ölçümü** | **Resim ve puanları** |
| ![VMAF ölçümü](docs/ekranlar/4-vmaf-olcumu-windows-surumu.png) | ![Resim ve puanları](docs/ekranlar/5-resim-ve-puanlari.png) |

Kısayollar ve kullanım: [paket/BENIOKU.txt](paket/BENIOKU.txt)

## Derleme

Gereken tek şey [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0). FFmpeg DLL'leri ilk derlemede `.ffmpeg` klasörüne kendiliğinden iner (105 MB) ve SHA-256 özetiyle doğrulanır.

Geliştirirken:

```powershell
dotnet run --project src/Kiyas.App -- kaynak.mp4 yeni.mkv
```

Dağıtılacak klasör (tek exe, .NET kurulumu istemez):

```powershell
dotnet publish src/Kiyas.App -c Release -r win-x64 -o yayin/Kiyas
```

## Sürüm çıkarma

`main` dalına gelen her commit'te GitHub Actions testleri çalıştırır, Windows paketini derler ve [`son-derleme`](https://github.com/MihrimatriX/kiyas/releases/tag/son-derleme) ön sürümünü yeniler. İndirme adresi hep aynı kalır.

Kalıcı sürüm için `Directory.Build.props` içindeki `Version` değerini artırıp `main` dalına gönder; paket `v<sürüm>` etiketiyle de yayımlanır.

Paket güncellemelerini Dependabot haftalık önerir. FFmpeg'in kendisi onun dışındadır: `araclar/ffmpeg.props` içinde sürüm ve özet birlikte değişir. Güvenlik düzeltmeleri için [ffmpeg.org/security.html](https://ffmpeg.org/security.html) izlenmeli.

## Testler

```bash
araclar/ornek.sh     # örnek dosyaları üretir, Linux ya da WSL
dotnet test
```

Testler gerçek video ve resim dosyalarıyla çalışır. Örnek dosyalar büyük olduğu için depoda durmaz; yoksa o testler atlanır. Bir test, sonucu `ffmpeg` komutuyla karşılaştırdığı için `ffmpeg` PATH'te olmalı.

Linux'ta uygulama ve testler FFmpeg 9 paylaşımlı kitaplıklarını (`libavcodec.so.63`) ister; klasörü `KIYAS_FFMPEG` ile gösterilir.

## Yapı

| Klasör | İçinde |
| --- | --- |
| `src/Kiyas.Core` | Arayüzden bağımsız motor: çözme, kare önbelleği, eşleme, ölçüm, SSIMULACRA2, ses |
| `src/Kiyas.App` | Avalonia arayüzü ve ekran kartında çizim (gölgelendiriciler `Rendering/Shaders.cs`) |
| `tests/Kiyas.Tests` | xUnit testleri |
| `araclar` | Örnek dosya üreten betik, FFmpeg'i indiren MSBuild dosyaları |
| `paket` | Yayınla birlikte giden BENIOKU ve kitaplıkların lisans bildirimleri |
| `docs` | Tanıtım sayfası (GitHub Pages) ve ekran görüntüleri |

Teknoloji: .NET 10, Avalonia 12, süreç içinde FFmpeg 9.1 (FFmpeg.AutoGen), Windows'ta Direct3D 11 üzerinden çizim (ANGLE).

| Ortam değişkeni | Ne yapar |
| --- | --- |
| `KIYAS_CIZIM=wgl` | Windows'ta ANGLE yerine sürücünün kendi OpenGL'i ile çizer |
| `KIYAS_FFMPEG` | FFmpeg kitaplıklarının klasörü |
| `KIYAS_AYAR` | Ayarların tutulduğu klasör |
| `KIYAS_ORNEK` | Test örneklerinin klasörü |
| `KIYAS_DENEME` | Arayüzü bir komut dosyasıyla sürer (`Services/TestDriver.cs`) |

## Denenenler

1.1.0 (FFmpeg 9.1), gerçek ekran kartlı bir Windows 11 bilgisayarda elle denendi: yakınlaştırma, mercek, VMAF ölçümü, oynatma ve ses, sürükleyip bırakma, HEIC ve ekran kartında video çözme çalıştı.

FFmpeg 7.1 ile Linux'ta bütün otomatik testler geçti; PSNR, SSIM ve VMAF, `ffmpeg` komutunun sonucuyla aynı çıktı. Örnek dosya isteyen testler ve bu karşılaştırma FFmpeg 9.1 ile henüz yinelenmedi.

Eksikleri: HDR ekrana gerçek HDR vermez, XPSNR yok, arayüz yalnız Türkçe.

## Lisans

[GPL-3.0](LICENSE). Pakete giren FFmpeg 9.1, [gyan.dev](https://www.gyan.dev/ffmpeg/builds/)'in GPL ile derlediği sürümdür; kaynağı [ffmpeg.org](https://ffmpeg.org/releases/ffmpeg-9.1.tar.xz) adresinde, derleme ayrıntıları paketteki `ffmpeg/README.txt` dosyasındadır. SSIMULACRA2 yöntemi Cloudinary'nindir (BSD). Yazı tipi Inter (SIL OFL). Avalonia, SkiaSharp, .NET ve diğer kitaplıkların lisansları [THIRD-PARTY-NOTICES.txt](paket/THIRD-PARTY-NOTICES.txt) dosyasındadır.

Ekran görüntülerindeki fotoğraflar: Matt McNulty ve Ryan Stone (CC0), Makis Chourdakis (CC BY-SA 2.0).
