# ONNX Modellər

Face Control **YÜKSƏK DƏQİQLİK** rejimində işləmək üçün aşağıdakı ONNX modellərini
bu qovluğa qoyun. `.exe`-nin publish çıxışında bu fayllar avtomatik daxil edilir.

## Tələb olunan fayllar

| Fayl | Ölçü | Vəzifə | Mənbə |
|------|------|--------|-------|
| `retinaface_r50.onnx` | ~110 MB | Üz-aşkarlama + 5-nöqtəli landmark alignment | InsightFace release |
| `arcface_r100.onnx` | ~250 MB | 512-ölçülü embedding (LFW 99.86%) | InsightFace release |
| `anti_spoofing_v2.onnx` | ~15 MB | Liveness detection (CNN, tək kadr) | MiniFASNet |

Bütün 3 fayl mövcud olduqda `FaceEncoder.IsReady` = **true** olur və
`FaceControlService` real yoxlamalar edir. Ən azı biri yoxdursa
`FaceGateOutcome.NotApplicable` qaytarılır (kamera-olmayan mühitdə də eyni,
möhtəşəm deqradasiya — SPEC Faza 3 FAZA 5 test tələbi).

## Yükləmə skripti

Layihə köklü qovluğunda `scripts/download-models.ps1` (əlavə ediləcək) və ya
əl ilə:

```powershell
$out = "src/KompasOS.UI/Assets/models"
Invoke-WebRequest "https://github.com/deepinsight/insightface/releases/download/v0.7/retinaface_r50.onnx" -OutFile "$out/retinaface_r50.onnx"
Invoke-WebRequest "https://github.com/deepinsight/insightface/releases/download/v0.7/arcface_r100.onnx" -OutFile "$out/arcface_r100.onnx"
# Anti-spoofing MiniFASNet — Silent-Face-Anti-Spoofing release qovluğundan
```

## Lisenziyalar

Modellər aşağıdakı lisenziyalar altında:
- RetinaFace, ArcFace R100: **Apache 2.0** (InsightFace)
- MiniFASNet: **MIT** (Silent-Face-Anti-Spoofing)

Kommersiya istifadəsi mümkündür. İstifadəçi razılığı GDPR-uyğun toplanır
(SPEC Faza 3 anti-fraud bənd 5 və bənd 8).
