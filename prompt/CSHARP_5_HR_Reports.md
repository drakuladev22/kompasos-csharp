# CSHARP-5: HR MODULU — CƏRİMƏ, MƏZUNIYYƏT, KÖÇÜRMƏLƏr, HESABATLAR

CSHARP-4 tamamlandıqdan sonra. Mənbə-həqiqət: SPEC Faza 3 (cərimə-düsturu,
HR-lifecycle), SPEC Faza 4 (ekranlar), SPEC Faza 8 (ROOT-parametrlər).

===============================================================================
FAZA 1 — CƏRİMƏ SİSTEMİ
===============================================================================
`FineCalculationUseCase.cs` — SPEC-dəki DƏQIQ cərimə-düsturu ilə
(Faza 3-dən köçür, İCAD ETMƏ):
- Faiz-əsaslı hesablama (aylıq maaşdan %)
- "Premiyadan kəsilir" qaydası (Dual-Track sistemi)
- Cərimə-etirazı axını (`FineAppealUseCase.cs`)
- Export: aylıq cərimə icmalı (Excel — `dotnet add package ClosedXML`)
- Audit-log-a yazılır (server vaxtı)

WPF: `FineManagementView.xaml`, `FineAppealView.xaml` — MaterialDesign
DataGrid ilə (virtual-rendering — SPEC Faza 12-nin "O(n²) DataTable"
dərsindən: BULK update, sətir-sətir YOX).

**DAYAN, nəticəni göstər.**

===============================================================================
FAZA 2 — MƏZUNIYYƏT VƏ İCAZƏ SİSTEMİ
===============================================================================
`LeaveRequestUseCase.cs`, `LeaveApprovalUseCase.cs`:
- İllik məzuniyyət balansı (SPEC-dəki hesablama düsturu)
- Xəstəlik icazəsi, ödənişsiz icazə tipləri
- Overlap-yoxlama (eyni tarixdə çox adam icazədə olmasın)
- HR_Admin təsdiqi axını
- Mövsümi/müvəqqəti işçi avtomatik-deaktivasiya (V2 Faza 3-dən)
- İşçi öz balansını görə bilir (ROOT-parametrli görünmə)

**DAYAN, nəticəni göstər.**

===============================================================================
FAZA 3 — KÖÇÜRMƏLƏr VƏ ONBOARDING/OFFBOARDING
===============================================================================
**Filiallar-arası daimi köçürmə (V2):**
`TransferRequestUseCase.cs` — sorğu → HR_Admin təsdiqi →
`employee.StoreId` yenilənir, tarixçə saxlanılır.

**Onboarding checklist (V2):**
`OnboardingChecklistUseCase.cs` — ROOT-idarəli bəndlər, tamamlanma-
izləmə, sənəd-yükləmə (biometrik-razılıq arxivi daxil).

**Offboarding checklist (V2):**
`OffboardingChecklistUseCase.cs` — avadanlıq-qaytarma, son-hesablaşma,
çıxış-müsahibəsi bəndləri; deaktiv edəndə `face_embedding` SİLİNMƏLİDİR
(SPEC Faza 12 + GDPR).

**DAYAN, nəticəni göstər.**

===============================================================================
FAZA 4 — GÜNDƏLİK TABEL VƏ HESABATLAR
===============================================================================
`AttendanceReportUseCase.cs`:
- Gündəlik tabel (mağaza/işçi/tarix üzrə)
- Export: aylıq + xüsusi aralıq (ClosedXML ilə)
- Pre-export doğrulama (SPEC-dəki format-yoxlamalar)
- "Aylıq Davamiyyət" və "Premiya və Cərimə" ayrı fayllar (SPEC Faza 3)

**Batch-update prinsipi (SPEC Faza 12-dən):**
Böyük siyahılar (500+ sətir) — MaterialDesign-ın öz virtual-DataGrid-i
istifadə et (`DataGrid` ilə `VirtualizingStackPanel` — WPF-in özü bunu
native dəstəkləyir, heç bir əl işi lazım olmur).

**DAYAN, nəticəni göstər.**

===============================================================================
FAZA 5 — İŞÇİ ÖZ-XİDMƏT (SPEC-dəki öz-payslip, öz-düzəliş)
===============================================================================
`SelfCorrectionRequestUseCase.cs` (V2):
- İşçi öz check-in/face-recognition uyğunsuzluğu üçün
  izahat+sübut göndərir
- Task Engine-ə düşür, HR/Store Manager baxır

İşçi öz-payslip görünüşü:
- Öz cərimə/xal tarixçəsi (ROOT-parametrlə görünmə)
- Export öz hesabatı (PDF — `dotnet add package QuestPDF`)

**DAYAN, nəticəni göstər.**

===============================================================================
FAZA 6 — TESTLƏR
===============================================================================
- Cərimə-düsturunun SPEC-ə uyğunluğu (kritik: düstur dəqiq olmalıdır)
- Offboarding-də `face_embedding` silinməsinin testi
- DataGrid virtual-rendering-in böyük (1000+ sətir) datasında
  UI-thread-i bloklamadığının testi

`dotnet test` — HAMISI KEÇSIN.
**DAYAN, nəticəni göstər.**
