# REAL-SCENARIO-QA — sübutlar (2026-09-22)

Bu qovluq `docs/QA_REAL_SCENARIO_FINDINGS.md`-dəki iddiaların ÖLÇÜLMÜŞ çıxışlarıdır.

**Niyə repoda saxlanılır:** hesabatda «8 sətir sızdı», «6 saniyəyə bitmədi», «0 ölü düymə»
kimi konkret rəqəmlər var. Çıxış faylları silinsəydi, həmin rəqəmləri yalnız yenidən
qaçırmaqla yoxlamaq olardı — və ssenari təkrar qaçışda eyni nəticəni vermir (vaxt
saxtalaşdırılmır, soyuma müddətləri real keçir, `qa.*` hesabları artıq mövcuddur).

**Niyə yalnız mətn:** `--capture-screens` hər qaçışda ~4.3 MB PNG yazır. Onlar repoya
YIĞILMIR — sənədləşdirmə dəyəri yoxdur, ölçüsü isə var. Lazım olsa yenidən çəkilir.

| Fayl | Mənbə | Nə göstərir |
|---|---|---|
| `workday-final.txt` | `--scenario` YEKUN qaçışı | 342 addım, 243 keçdi, 1 TAPINTI (miqrasiya 024 gözləyir) |
| `button-presses.txt` | `--capture-screens --press-buttons` | 347 düymə basıldı, 0 istisna, 0 düymə 6 saniyəni keçmədi |
| `dead-controls.txt` | eyni qaçış | ölü düymə YOXDUR |
| `binding-errors.txt` | eyni qaçış | 1 bağlantı izi — MaterialDesign şablonundandır, bizim kod deyil |

## Yenidən qaçırmaq

```powershell
$env:KOMPASOS_SCENARIO_TENANT="<TENANT>"; $env:KOMPASOS_SCENARIO_STORE="<STORE>"
$env:KOMPASOS_SCENARIO_CEO="<CEO>";       $env:KOMPASOS_SCENARIO_ROOT="<ROOT>"
KompasOS.UI.exe --scenario qa-out
KompasOS.UI.exe --capture-screens qa-shots --capture-tenant <TENANT> --press-buttons
```

Çıxış qovluqları (`qa-out*`, `qa-shots*`, `qa-final*`, `qa-fix*`) `.gitignore`-dadır —
repoya yalnız bu yüngül nüsxələr düşür.
