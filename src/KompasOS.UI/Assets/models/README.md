# ONNX Modellər — Face Control

Bu qovluğa model faylları qoyulduqda `FaceEncoder.IsReady` **true** olur və Face Control
real yoxlamalar edir. Fayllar `.exe`-nin publish çıxışına avtomatik daxil edilir.

> **2026-09-20 — BU SƏNƏD YENİDƏN YAZILDI.** Əvvəlki versiya iki yükləmə linki verirdi
> (`retinaface_r50.onnx`, `arcface_r100.onnx`) — **hər ikisi 404-dür** və belə adlı fayl
> InsightFace tərəfindən ÜMUMİYYƏTLƏ paylanmır. Aşağıdakı linklər yoxlanılıb.

---

## Ən qısa yol (kopyala-yapışdır)

```powershell
$out = "src\KompasOS.UI\Assets\models"
$tmp = "$env:TEMP\buffalo_l.zip"

Invoke-WebRequest "https://github.com/deepinsight/insightface/releases/download/v0.7/buffalo_l.zip" -OutFile $tmp
Expand-Archive $tmp "$env:TEMP\buffalo_l" -Force

# Faylları OLDUĞU ADLA kopyala — adlandırmaq LAZIM DEYİL.
Get-ChildItem "$env:TEMP\buffalo_l" -Recurse -Filter *.onnx |
    Where-Object { $_.Name -in @('det_10g.onnx','w600k_r50.onnx') } |
    ForEach-Object { Copy-Item $_.FullName $out }
```

Sonra proqramı yenidən başlat. Jurnalda görməlisən:

```
FaceEncoder hazırdır: det_10g.onnx + w600k_r50.onnx.
```

---

## Tələb olunan iki model

Kod **bir neçə adı** qəbul edir və ilk tapılanı işlədir — fayl adını əl ilə dəyişmək
lazım deyil (bax `FaceEncoder.DetectorFileNames` / `EmbedderFileNames`).

### 1. Üz aşkarlama

| Fayl | Paket | Ölçü |
|---|---|---|
| `det_10g.onnx` | `buffalo_l.zip` / `buffalo_m.zip` | ~17 MB |
| `det_2.5g.onnx` | `buffalo_s.zip` / `buffalo_sc.zip` | ~3 MB |
| `scrfd_10g_bnkps.onnx` | SCRFD ayrıca | ~17 MB |
| `retinaface_r50.onnx` | *(köhnə ad — geriyə uyğunluq)* | — |

### 2. Embedding (512-ölçülü)

| Fayl | Paket | Qeyd |
|---|---|---|
| `w600k_r50.onnx` | `buffalo_l.zip` | ArcFace R50 — **tövsiyə edilən** |
| `w600k_mbf.onnx` | `buffalo_s.zip` | MobileFaceNet — yüngül, zəif maşın üçün |
| `glintr100.onnx` | `antelopev2.zip` | ArcFace R100 — ən dəqiq, ən ağır |
| `arcface_r100.onnx` | *(köhnə ad)* | — |

Hər üçü **112×112 giriş / 512-ölçülü çıxış** verir, yəni mövcud preprocessing
(`(piksel−127.5)/127.5`, NCHW, BGR) dəyişmədən uyğundur.

---

## Rəsmi paketlər (yoxlanılıb)

`https://github.com/deepinsight/insightface/releases/tag/v0.7`

| Paket | Ölçü | Nə var |
|---|---|---|
| `buffalo_l.zip` | 275 MB | det_10g + w600k_r50 + əlavələr — **standart seçim** |
| `buffalo_s.zip` | 122 MB | det_2.5g + w600k_mbf — yüngül |
| `buffalo_sc.zip` | 14 MB | yalnız minimal dəst |
| `antelopev2.zip` | 344 MB | glintr100 — ən dəqiq |

> Paketlərin içində `1k3d68`, `2d106det`, `genderage` kimi əlavə modellər də var —
> onlar bu layihədə İŞLƏDİLMİR, kopyalamağa ehtiyac yoxdur.

---

## 3. Canlılıq yoxlaması (OPSİONAL)

| Fayl | Mənbə |
|---|---|
| `anti_spoofing_v2.onnx` | bu layihənin gözlədiyi ad |
| `AntiSpoofing_bin_1.5_128.onnx` | MiniFASNet buraxılışı |
| `2.7_80x80_MiniFASNetV2.onnx` | Silent-Face-Anti-Spoofing |
| `4_0_0_80x80_MiniFASNetV1SE.onnx` | Silent-Face-Anti-Spoofing (V1SE) |

**Olmasa da olar.** Bu model InsightFace paketində YOXDUR və ayrıca tapılmalıdır.
Onsuz üz tanıma tam işləyir, yalnız canlılıq yoxlaması `NotApplicable` qaytarır —
yəni şəkillə aldatma müdafiəsi söndürülü qalır.

---

## Nə olur, fayllar olmasa

Proqram **sınmır**. `FaceEncoder.IsReady = false` olur, use-case-lər
`FaceGateOutcome.NotApplicable`-a keçir (SPEC Faza 3 FAZA 5 tələbi — möhtəşəm
deqradasiya). Jurnalda hansı faylın çatmadığı və hansı adların qəbul edildiyi AÇIQ
yazılır.

---

## Lisenziyalar

- InsightFace modelləri (det_10g, w600k_r50, glintr100): **MIT** — kommersiya istifadəsi mümkündür
- MiniFASNet: **Apache 2.0**

⚠️ InsightFace-in bəzi modelləri (məsələn `inswapper_128.onnx`) **yalnız qeyri-kommersiya**
üçündür — onlar bu layihədə işlədilmir və qovluğa qoyulmamalıdır.

İstifadəçi razılığı GDPR-uyğun toplanır (SPEC Faza 3, anti-fraud bənd 5 və 8).
