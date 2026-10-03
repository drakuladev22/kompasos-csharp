# KompasOS — Code Signing Bələdçisi

Bu sənəd **iki bağlı problemi** həll edir. Hər ikisinin kök səbəbi eynidir: binarlarımız
Authenticode ilə imzalanmır.

| Problem | Harada görünür | Kimə təsir edir |
|---|---|---|
| **SmartScreen** — "Windows protected your PC / Unknown publisher" | Müştəri PC-də installer işə salınanda | Hər müştəri mağazası |
| **Smart App Control / WDAC** — `0x800711C7` "An Application Control policy has blocked this file" | Vendor maşınında `dotnet test -c Release` | Yalnız developer/vendor |

İnfrastruktur **artıq hazırdır** — sertifikat gələn kimi kod dəyişikliyi tələb olunmur.
Yalnız env dəyişənləri / GitHub Secrets doldurulur.

---

## 0. Sürətli xülasə — sertifikat gələndə nə etməli

```powershell
# 1) Env dəyişənini təyin et (yalnız cari sessiya üçün — heç yerə yazılmır)
$env:KOMPASOS_SIGN_PFX_PATH = 'C:\secrets\kompasos-codesign.pfx'   # repo-dan KƏNARDA

# 2) BİR əmr: build + test + publish + imza + installer + imza + SHA256
pwsh installer\build-setup.ps1 -Sign

# 3) Yoxla
.\installer\sign-artifacts.ps1 -Path dist\KompasOS -IncludeInstaller -VerifyOnly
```

**Kodda dəyişən TƏK şey `-Sign` bayrağıdır.** İmzalama zənciri (binarlar əvvəl,
Setup.exe sonra), ISCC-yə sign-tool ötürülməsi və sertifikatın mənbədə
saxlanmaması — hamısı `build-setup.ps1`-in içindədir.

CI üçün: GitHub Secrets-ə `SIGN_CERT_PFX_BASE64` + `SIGN_CERT_PFX_PASSWORD` əlavə et,
`v1.0.1` kimi tag push et — qalanını `.github/workflows/release.yml` edir.

---

## 0.5. ARALIQ DÖVR — sertifikat hələ yoxdursa

Sertifikat almaq günlər/həftələr çəkir (EV üçün təşkilat doğrulaması).
O vaxta qədər paket **imzasız** çıxır:

```powershell
pwsh installer\build-setup.ps1        # -Sign YOXDUR → imzasız
```

Skript bu halda açıq xəbərdarlıq yazır. Nə gözləyin və müştəriyə nə deyin:

| Nə baş verir | Müştəri nə görür | Nə etməli |
|---|---|---|
| SmartScreen ekranı | «Windows protected your PC» mavi pəncərə | **More info** → **Run anyway** |
| Naşir adı | «Unknown publisher» | Normaldır — imza gələnə qədər |
| Antivirus | Nadir hallarda karantin | İstisna əlavə et və ya SHA256-nı təsdiqlə |

**Müştəriyə mütləq SHA256 verin.** `build-setup.ps1` hər artefaktın yanında
`.sha256` faylı yaradır — müştəri yüklədiyinin dəyişdirilmədiyini yalnız bununla
yoxlaya bilər:

```powershell
Get-FileHash .\KompasOS-Setup-1.1.0.exe -Algorithm SHA256
# Nəticə .sha256 faylındakı ilə eyni olmalıdır
```

> **Kommersiya baxımından:** imzasız paket sınaq/pilot quraşdırmalar üçün qəbul
> edilə bilər, geniş satış üçün isə əsas etiraz mənbəyidir. Sertifikat xərci
> ilk itirilən müştəridən ucuzdur — §1 (Azure Trusted Signing) ən sürətli yoldur.

---

## 1. Variant A — Azure Trusted Signing (TÖVSİYƏ EDİLƏN)

Microsoft-un idarə olunan imzalama xidməti (əvvəlki adı: Azure Code Signing).
Ənənəvi EV sertifikatından üstün cəhətləri:

- **USB token / HSM lazım deyil** — açar Azure-da FIPS 140-2 Level 3 HSM-də qalır.
  Tək PC-də bir neçə müştəri idarə edən vendor üçün bu, tokeni itirmək/sındırmaq
  riskini tamamilə aradan qaldırır.
- CI/CD ilə təbii işləyir (OIDC federated credential — repo-da parol saxlanmır).
- Aylıq abunə, birdəfəlik böyük ödəniş yox.

### 1.1 Qiymət və şərtlər

| | Dəyər | Status |
|---|---|---|
| Basic tier | təqribən **$10/ay** | ⚠ **yoxlanmalıdır** — rəsmi pricing səhifəsinə bax |
| Premium tier | təqribən $100/ay | ⚠ yoxlanmalıdır |
| Sertifikatın ömrü | çox qısa (saatlarla ölçülür) | → **timestamp MÜTLƏQ** |
| Təşkilat üçün şərt | hüquqi şəxsin **≥3 il** yoxlanıla bilən fəaliyyət tarixçəsi | ⚠ yoxlanmalıdır — fərdi (individual) validasiya variantı da mövcuddur |

Linklər:
- Məhsul: <https://azure.microsoft.com/products/trusted-signing/>
- Sənədlər: <https://learn.microsoft.com/azure/trusted-signing/>
- Qiymət: Azure Pricing Calculator → "Trusted Signing"

> **Vacib:** Trusted Signing sertifikatları qəsdən qısa ömürlüdür. Timestamp (`/tr`)
> olmadan imzalanmış fayl bir neçə saat sonra **etibarsız** olur. `sign-artifacts.ps1`
> timestamp-i məcburi edir və sonda timestamp-siz fayl qalıbsa xəbərdarlıq verir.

### 1.2 Qurulma addımları

1. **Azure abunəliyi** yarat (yoxdursa).
2. Portal-da **Trusted Signing Account** yarat (region seç — endpoint ondan asılıdır,
   məs. East US → `https://eus.codesigning.azure.net`).
3. **Identity Validation** tamamla — Microsoft şirkəti/şəxsi yoxlayır. Bu, prosesin
   ən uzun hissəsidir (günlər çəkə bilər), sənəd tələb olunur.
4. **Certificate Profile** yarat (`Public Trust` tipi — SmartScreen üçün lazımdır;
   `Private Trust` yalnız daxili WDAC ssenariləri üçündür).
5. İmzalayacaq şəxsə/service principal-a **`Trusted Signing Certificate Profile Signer`**
   RBAC rolunu ver.
6. Klient alətini quraşdır — `Microsoft.Trusted.Signing.Client` NuGet paketi
   (`Azure.CodeSigning.Dlib.dll` faylını verir). ⚠ Paket adı və quraşdırma əmri
   **yoxlanmalıdır** — sənədlərdəki cari adı istifadə et.

### 1.3 Lokal istifadə

```powershell
$env:KOMPASOS_SIGN_AZURE_ENDPOINT = 'https://eus.codesigning.azure.net'
$env:KOMPASOS_SIGN_AZURE_ACCOUNT  = 'kompasos-signing'
$env:KOMPASOS_SIGN_AZURE_PROFILE  = 'kompasos-public-trust'
az login                                    # DefaultAzureCredential bunu istifadə edir

.\installer\sign-artifacts.ps1 -Path dist\KompasOS -IncludeInstaller
```

`Azure.CodeSigning.Dlib.dll` avtomatik tapılmasa:
```powershell
$env:KOMPASOS_SIGN_AZURE_DLIB = 'C:\...\bin\x64\Azure.CodeSigning.Dlib.dll'
```

### 1.4 CI istifadəsi

GitHub Secrets:

| Secret | Dəyər |
|---|---|
| `AZURE_CLIENT_ID` | App registration (federated credential ilə) |
| `AZURE_TENANT_ID` | Azure AD tenant |
| `AZURE_SUBSCRIPTION_ID` | Abunəlik |
| `TRUSTED_SIGNING_ENDPOINT` | `https://<region>.codesigning.azure.net` |
| `TRUSTED_SIGNING_ACCOUNT` | Account adı |
| `TRUSTED_SIGNING_PROFILE` | Certificate profile adı |

App registration-da **federated credential** qur (GitHub OIDC, subject:
`repo:<owner>/<repo>:ref:refs/tags/*`) — belədə client secret **ümumiyyətlə yaranmır**,
yəni sızacaq bir parol yoxdur.

---

## 2. Variant B — Ənənəvi `.pfx` / EV token

Sertifikat provayderləri: DigiCert, GlobalSign, SSL.com, Sectigo.
(Provayder siyahısı `docs/DEPLOYMENT.md`-də də var.)

| Tip | SmartScreen | Saxlanma |
|---|---|---|
| **OV** (Organization Validation) | reputasiya zamanla yığılır | `.pfx` fayl |
| **EV** (Extended Validation) | tarixən daha sürətli reputasiya | **məcburi hardware token / HSM** |

> ⚠ 2023-cü ildən etibarən sənaye qaydaları (CA/B Forum) OV code-signing açarlarının da
> hardware-də saxlanmasını tələb edir — yəni "sadəcə `.pfx` faylı" verən provayder
> getdikcə azalır. Sifariş verməzdən əvvəl provayderdən **`.pfx` ixracının mümkün olub-olmadığını**
> soruşun; mümkün deyilsə Variant A daha rahatdır.

### 2.1 `.pfx` ilə lokal imzalama

```powershell
$env:KOMPASOS_SIGN_PFX_PATH = 'C:\secrets\kompasos-codesign.pfx'
# Parol verilməzsə skript interaktiv soruşur (Read-Host -AsSecureString)
.\installer\sign-artifacts.ps1 -Path dist\KompasOS -IncludeInstaller
```

`sign-artifacts.ps1` parolu **signtool-un əmr sətrinə vermir** — sertifikatı müvəqqəti
`Cert:\CurrentUser\My` store-a import edir, `/sha1` thumbprint ilə imzalayır və sonda
store-dan silir. Səbəb: əmr sətri arqumentləri sistemdəki digər proseslərdən görünür.

### 2.2 USB token / HSM ilə

Token taxılı olmalıdır; sertifikat artıq store-dadır:

```powershell
Get-ChildItem Cert:\CurrentUser\My -CodeSigningCert | Format-List Subject, Thumbprint, NotAfter
$env:KOMPASOS_SIGN_THUMBPRINT = '<yuxarıdakı thumbprint>'
.\installer\sign-artifacts.ps1 -Path dist\KompasOS -IncludeInstaller
```

### 2.3 CI üçün base64

```powershell
[Convert]::ToBase64String([IO.File]::ReadAllBytes('C:\secrets\kompasos-codesign.pfx')) | Set-Clipboard
```
→ `SIGN_CERT_PFX_BASE64` secret-inə yapışdır, `SIGN_CERT_PFX_PASSWORD` ayrıca əlavə et.
(EV token ilə bu mümkün deyil — token fiziki olaraq runner-a taxıla bilmir. O halda
release-i lokal maşında qurmalısan, ya da Variant A-ya keçməlisən.)

---

## 3. WDAC / Smart App Control — Release testlərinin bloklanması

### 3.1 Diaqnoz (bu maşında ölçülüb)

```powershell
Get-CimInstance Win32_DeviceGuard -Namespace root\Microsoft\Windows\DeviceGuard |
    Select-Object UsermodeCodeIntegrityPolicyEnforcementStatus
# → 2  (enforced)

(Get-ItemProperty 'HKLM:\SYSTEM\CurrentControlSet\Control\CI\Policy').VerifiedAndReputablePolicyState
# → 1  (Smart App Control AÇIQ)

CiTool --list-policies
# → "VerifiedAndReputableDesktop"  IsEnforced=True  IsSystemPolicy=True
```

**Nəticə: bu, korporativ WDAC siyasəti DEYİL — Windows 11-in "Smart App Control" (SAC)
funksiyasıdır.** Bu fərq kritikdir, çünki:

- SAC **istisna (exclusion / path rule) DƏSTƏKLƏMİR**. "Layihə qovluğunu ağ siyahıya sal"
  yolu SAC üçün **mövcud deyil**.
- SAC-ı "Audit/Evaluation" rejiminə **əl ilə qaytarmaq olmur** — Windows özü qərar verir.
- SAC-ı söndürmək **birdəfəlikdir**: söndürdükdən sonra Windows-u yenidən quraşdırmadan
  geri qaytarmaq mümkün deyil.

Xəta kodu `0x800711C7` = "An Application Control policy has blocked this file".
`dotnet test -c Release` sınır, `-c Debug` isə işləyir, çünki SAC Release konfiqurasiyasında
yaradılan yeni, imzasız və "reputasiyasız" `.dll`-ləri daha aqressiv qiymətləndirir.

### 3.2 Üç həll yolu

#### Yol 1 — Smart App Control-u söndür ⭐ (dərhal işləyir, GERİ QAYTARILMIR)

```
Windows Security  →  App & browser control  →  Smart App Control settings  →  Off
```

Registry ilə də mümkündür (eyni birdəfəlik nəticə):
```powershell
# Administrator PowerShell
Set-ItemProperty 'HKLM:\SYSTEM\CurrentControlSet\Control\CI\Policy' `
    -Name VerifiedAndReputablePolicyState -Value 0
# Yenidən başlatma tələb olunur
```

> ⚠ **Geri qaytarılmır.** SAC yalnız Windows-un təmiz quraşdırılmasında yenidən aktivləşir.
> Bu maşın müştəri PC-si deyil, vendor iş stansiyasıdır və üzərində daim öz imzasız
> build-lərimiz yaradılır — ona görə **bu maşın üçün tövsiyə edilən yol budur**.
> Müştəri PC-lərində SAC-a TOXUNMA: orada düzgün həll imzalanmış installer-dir.

Yoxlama (yenidən başlatmadan sonra):
```powershell
(Get-ItemProperty 'HKLM:\SYSTEM\CurrentControlSet\Control\CI\Policy').VerifiedAndReputablePolicyState  # → 0
dotnet test KompasOS.sln -c Release
```

#### Yol 2 — Binarları imzala (əsl həll, amma dərhal deyil)

Sertifikat gələndən sonra hər Release build-dən sonra:

```powershell
dotnet build KompasOS.sln -c Release
.\installer\sign-artifacts.ps1 -Path src\KompasOS.UI\bin\Release\net8.0-windows
.\installer\sign-artifacts.ps1 -Path tests -Force        # test host da yüklənir
dotnet test KompasOS.sln -c Release --no-build
```

> ⚠ SAC yalnız imzaya deyil, həm də **reputasiyaya** baxır. Yeni sertifikatla imzalanmış,
> lakin hələ reputasiya yığmamış fayl SAC tərəfindən yenə bloklana bilər.
> Bunun praktikada nə qədər tez keçdiyi **yoxlanmalıdır** — buna görə Yol 2-ni
> gündəlik developer axını üçün tək ümid kimi planlaşdırmayın.

#### Yol 3 — Release testlərini SAC-siz mühitə köçür (heç nə söndürmədən)

- **CI runner** — GitHub `windows-latest` runner-lərində SAC yoxdur.
  `.github/workflows/ci.yml` `dev` job-u testləri Release-də işlədir; həqiqət mənbəyi odur.
- **Hyper-V / VM və ya ikinci maşın** — SAC söndürülmüş halda.
- Lokal gündəlik iş üçün `-c Debug` kifayətdir; kompilyasiya keyfiyyəti
  `dotnet build -c Release /warnaserror` ilə ayrıca qorunur.

`release.yml` testləri qəsdən `-c Debug`-da işlədir ki, "CI yaşıl / lokal qırmızı"
fərqi yaranmasın; Release kompilyasiya qapısı isə ayrıca addımdır.

#### Əlavə: əgər SAC yox, korporativ WDAC siyasəti olsaydı

Bu maşında belə deyil, amma müştəri mühitində rast gəlsəniz — orada **istisna mümkündür**:

```powershell
# Audit rejimə keçir (bloklamır, yalnız log-layır)
Set-RuleOption -FilePath .\MyPolicy.xml -Option 3          # "Audit Mode"
ConvertFrom-CIPolicy -XmlFilePath .\MyPolicy.xml -BinaryFilePath .\MyPolicy.cip

# Və ya qovluq üçün FilePath qaydası
New-CIPolicy -FilePath .\Allow-BuildDir.xml -Level FilePath `
    -ScanPath 'C:\Users\...\kompasos c#' -UserPEs

# Bloklanmış faylları hadisə jurnalında gör
Get-WinEvent -LogName 'Microsoft-Windows-CodeIntegrity/Operational' -MaxEvents 40 |
    Where-Object Id -in 3076, 3077 | Format-List TimeCreated, Message
```

Son əmr (CodeIntegrity hadisə jurnalı) SAC halında da faydalıdır — hansı faylın
bloklandığını dəqiq göstərir.

---

## 4. SmartScreen reputasiyası necə yığılır

İmza SmartScreen problemini **dərhal həll etmir** — onu həll edən şey imza + reputasiyadır.

- Reputasiya həm **fayl** (hash), həm də **naşir** (sertifikat) səviyyəsində toplanır.
- Hər yeni build yeni hash-dir → fayl reputasiyası sıfırlanır. Naşir reputasiyası isə
  sertifikat dəyişməyincə **qalır** — buna görə sertifikatı tez-tez dəyişməyin.
- Reputasiya yüklənmə/quraşdırma sayı və "şikayət yoxluğu" ilə artır. Dəqiq astana
  Microsoft tərəfindən açıqlanmır — **konkret gün/say vəd etmək olmaz**.
- EV sertifikatlar tarixən dərhal reputasiya alırdı; Microsoft bunu artıq zəmanət kimi
  təqdim etmir — ⚠ yoxlanmalıdır.

Reputasiya yığılana qədər praktik addımlar:

1. **Hər release-i eyni sertifikatla imzala** — naşir reputasiyası toplansın.
2. Release tezliyini azalt (hər kiçik dəyişikliyə yeni installer paylama).
3. Yanlış-pozitiv olarsa Microsoft-a təqdim et:
   <https://www.microsoft.com/wdsi/filesubmission> (Developer → "Software developer" kanalı).
4. Müştəriyə quraşdırma təlimatı ver: installer-in **SHA-256 checksum**-unu release
   səhifəsindən yoxlasın (`*.sha256` faylı hər release-də var).
5. `VersionInfo` metadata-sı doludur (`KompasOS.iss` + `KompasOS.UI.csproj`) — imzasız
   halda belə dialoqda boş "Unknown" əvəzinə şirkət adı görünür.

---

## 5. Təhlükəsizlik qaydaları (CLAUDE.md §5 — pozulmazdır)

- ❌ `.pfx`, `.p12`, `.snk`, parol, thumbprint **heç vaxt** repo-ya, XAML-a, config-ə düşmür.
  `.gitignore` bu uzantıları bloklayır, amma əsl müdafiə diqqətdir.
- ✔ Sirlər yalnız: GitHub Secrets / env dəyişəni / DPAPI ilə qorunan lokal store.
- ❌ **Self-signed sertifikat yaratma.** Nə SmartScreen-i, nə SAC-ı keçir; yalnız
  "imzalıdır" illüziyası verir. `sign-artifacts.ps1` bunu qəsdən dəstəkləmir.
- ✔ `.pfx` faylını repo qovluğundan **kənarda** saxla (məs. `C:\secrets\`), backup-ını
  şifrələnmiş şəkildə ayrı yerdə saxla. İtsə — yeni sertifikat almalı olursan.
- ✔ Sertifikat sızarsa **dərhal revoke** et və provayderə bildir.

---

## 6. Fayllar

| Fayl | Rolu |
|---|---|
| `installer/sign-artifacts.ps1` | Bütün imzalama məntiqi (Azure / .pfx / store) + yoxlama |
| `installer/KompasOS.iss` | Inno Setup; `#define SignSetup` və ya `/DSignSetup` ilə imzalama açılır |
| `.github/workflows/release.yml` | tag `v*` → build/test/publish/sign/installer/release |
| `.github/workflows/ci.yml` | dev + staging (imzasız artefakt) |
| `.gitignore` | sertifikat materialını bloklayır |
| `docs/DEPLOYMENT.md` | release proseduru, rollback, checklist |

## 7. Release-dən əvvəl yoxlama

- [ ] `dotnet build KompasOS.sln -c Release /warnaserror` — 0 warn/err
- [ ] `dotnet test KompasOS.sln -c Debug` — bütün testlər yaşıl (SAC səbəbi: §3)
- [ ] `dotnet list KompasOS.sln package --vulnerable --include-transitive` — High/Critical yoxdur
- [ ] Versiya artırılıb: `KompasOS.UI.csproj` `<Version>` **və** `KompasOS.iss` `AppVersion`
- [ ] `.\installer\sign-artifacts.ps1 -Path dist\KompasOS -IncludeInstaller -VerifyOnly` → hamısı `Valid`
- [ ] Hər faylda `Timestamp = bəli`
- [ ] Təmiz Windows 11 test maşınında installer işə düşür, uninstall işləyir
- [ ] `*.sha256` release-ə əlavə olunub
