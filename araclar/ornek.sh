#!/usr/bin/env bash
# Testlerin kullandığı örnek dosyaları üretir (yaklaşık 900 MB, birkaç dakika). Linux ya da WSL'de çalışır.
# Gerekenler: ffmpeg (libx264, libx265, libsvtav1, libvpx, libaom ile) ve ImageMagick.
#
#   araclar/ornek.sh [klasör]                                varsayılan: deponun kökündeki "ornek"
#   FOTO1=a.jpg FOTO2=b.jpg FOTO3=c.jpg FOTO4=d.jpg araclar/ornek.sh
#
# Fotoğraf verilmezse Ubuntu'nun duvar kâğıtları kullanılır (paketler: ubuntu-wallpapers-*). Videolar için en az
# 2700 piksel genişlik iyi olur. SSIMULACRA2 başvuru değerleri yalnız varsayılan FOTO4 için geçerlidir; başka bir
# fotoğrafla o iki test atlanır.
set -e
O=${1:-$(cd "$(dirname "$0")/.." && pwd)/ornek}
B=/usr/share/backgrounds
FOTO1=$(realpath "${FOTO1:-$B/matt-mcnulty-nyc-2nd-ave.jpg}")
FOTO2=$(realpath "${FOTO2:-$B/ryan-stone-skykomish-river.jpg}")
FOTO3=$(realpath "${FOTO3:-$B/Bee_on_lavender_by_Martin.jpg}")
VARSAYILAN=$B/Spices_in_Athens_by_Makis_Chourdakis.jpg
FOTO4=$(realpath "${FOTO4:-$VARSAYILAN}")
F="ffmpeg -nostdin -hide_banner -loglevel error -y"
mkdir -p "$O"; cd "$O"
if [ ! -f kaynak.mp4 ]; then
# Üç plan: yavaş kaydırma ve gren, 24 fps, 10 saniye
pan(){ $F -loop 1 -framerate 24 -t $3 -i "$1" -vf "scale=2688:-2,crop=1920:1080:x='$4':y='$5',noise=alls=7:allf=t,format=yuv420p" -c:v libx264 -preset veryfast -crf 6 $2; }
pan "$FOTO1" p1.mkv 4 'n*6' '300+n*2' & pan "$FOTO2" p2.mkv 3 '768-n*7' '500' & pan "$FOTO3" p3.mkv 3 '200+n*3' '200+n*3' & wait
printf "file p1.mkv\nfile p2.mkv\nfile p3.mkv\n" > l.txt
$F -f concat -i l.txt -f lavfi -i "aevalsrc=0.12*sin(2*PI*(220+110*floor(t))*t)|0.12*sin(2*PI*(330+110*floor(t))*t):s=48000:d=10" -c:v libx264 -preset medium -crf 12 -g 48 -c:a aac -b:a 192k -shortest kaynak.mp4
fi
$F -i kaynak.mp4 -c:v libx264 -preset medium -crf 34 -c:a aac -b:a 64k x264_crf34.mp4 &
$F -i kaynak.mp4 -c:v libx265 -preset fast -crf 33 -x265-params log-level=error -c:a libopus -b:a 64k hevc_crf33.mkv &
$F -i kaynak.mp4 -c:v libsvtav1 -preset 8 -crf 48 -pix_fmt yuv420p10le -c:a libopus -b:a 64k av1_crf48.mkv &
$F -i kaynak.mp4 -c:v libvpx-vp9 -crf 42 -b:v 0 -deadline realtime -cpu-used 6 -row-mt 1 -an vp9.webm &
wait
$F -i kaynak.mp4 -vf crop=1920:800 -c:v libx264 -preset fast -crf 26 -an kirpik.mp4 &
$F -i kaynak.mp4 -vf scale=1280:720 -c:v libx264 -preset fast -crf 24 -an p720.mp4 &
$F -i kaynak.mp4 -vf "trim=start_frame=13,setpts=PTS-STARTPTS" -c:v libx264 -preset fast -crf 30 -an gecikmeli.mp4 &
$F -t 3 -i kaynak.mp4 -vf "scale=1920:1080,format=yuv420p10le,setparams=color_primaries=bt2020:color_trc=smpte2084:colorspace=bt2020nc" -c:v libx265 -preset fast -crf 14 -x265-params "log-level=error:hdr10=1:repeat-headers=1:master-display=G(13250,34500)B(7500,3000)R(34000,16000)WP(15635,16450)L(10000000,1):max-cll=1000,400" -color_primaries bt2020 -color_trc smpte2084 -colorspace bt2020nc -an hdr10.mkv &
wait
$F -t 2 -i kaynak.mp4 -c:v prores_ks -profile:v 3 -an prores.mov &
$F -t 3 -display_rotation 90 -i kaynak.mp4 -c copy -an dondurulmus.mp4 &
$F -t 3 -i kaynak.mp4 -c:v mpeg2video -q:v 6 -an -f mpegts mpeg2.ts &
$F -t 4 -i kaynak.mp4 -vf "select='not(mod(n,5)*lt(n,50))',scale=960:540" -fps_mode vfr -c:v libx264 -crf 24 -an degisken.mkv &
$F -i "$FOTO4" -vf scale=2400:-2 -pix_fmt rgb24 baharat.png &
wait
convert baharat.png -quality 28 baharat_q28.jpg; convert baharat.png -quality 40 baharat_q40.webp; convert baharat.png -resize 50% -quality 80 baharat_yari.jpg
$F -i baharat.png -vf "scale=out_color_matrix=bt709,format=yuv420p10le" -colorspace bt709 -c:v libaom-av1 -still-picture 1 -crf 40 -cpu-used 6 baharat.avif || true
if [ "$FOTO4" = "$VARSAYILAN" ]; then
$F -i baharat_q28.jpg -pix_fmt rgb24 s2_jpg.png; $F -i baharat_q40.webp -pix_fmt rgb24 s2_webp.png
fi
$F -ss 1 -i dondurulmus.mp4 -frames:v 1 -pix_fmt rgb24 dondurulmus_kare.png
cp kaynak.mp4 "İğne ğüşöç.mp4"
$F -f lavfi -i "color=black:s=640x360,drawbox=x=320:y=0:w=320:h=360:c=white:t=fill,format=rgb24" -frames:v 1 yarim.png
$F -f lavfi -i "color=black:s=480x270:r=24:d=12,drawbox=c=white:t=fill:enable='lt(mod(n,24),2)'" -f lavfi -i "aevalsrc='0.8*sin(2*PI*1000*t)*lt(mod(t,1),0.08)':s=48000:d=12" -c:v libx264 -crf 18 -c:a aac -shortest bip.mp4
rm -f p1.mkv p2.mkv p3.mkv l.txt
echo "Hazır: $O"
