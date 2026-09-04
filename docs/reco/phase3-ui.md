# Faza 3 — UI / Naviqasiya senior auditi

**Sahə:** `RECONCILIATION_PHASE1.md` §5 (124 Python faylı) — ekranlar, ViewModel-lər, naviqasiya
axını, rol-əsaslı menyu, kiosk rejimi, dashboard.
**Mənbələr:** yalnız kod.
Python: `C:\Users\Drakula\Desktop\KompasOS\src\presentation`
C#: `C:\Users\Drakula\Desktop\kompasos c#\src\KompasOS.UI`
**Status:** heç nə düzəldilməyib — yalnız tapıntı.

## Nə yoxlandı

- 44 qeydiyyatlı marşrutun hamısı (`App.xaml.cs:886-989`) üç oxda: DI qeydiyyatı →
  `nav.Register` → `ShellViewModel` menyu elementi.
- 53 ViewModel-in hamısı mexaniki olaraq: `IsBusy`, `[RelayCommand]` sayı, xətanın
  istifadəçiyə çatması, `LoadAsync`-də `try/catch`.
- 69 Core use case faylının HƏR public metodunun UI çağıranı (mexaniki qrep, `src/KompasOS.UI`).
- Dərin oxu: 22 ekran/VM + 8 Python qarşılığı (`group_a_kiosk.py`, `group_b.py`,
  `kiosk_self_service.py`, `user_admin.py`, `report_export.py`, `shell/menu.py`,
  `navigation.py`, `screens/base.py`).

## Risk yekunu

| Risk | Say |
|---|---|
| Kritik | 9 |
| Yüksək | 11 |
| Orta | 10 |
| Aşağı | 4 |

Ölü use case metodu: **104** (8 use case sinfi bütövlükdə UI-dan çağırılmır).

---

# 1. Əsas tapıntı cədvəli

| # | C# fayl:sətir | Python fayl:sətir | A/B | Tapıntı | İstifadəçi nəyi edə bilmir | Risk |
|---|---|---|---|---|---|---|
| 1 | `ViewModels/ShellViewModel.cs:69-71`, `124-125` + `App.xaml.cs:979-980` | `screens/group_b.py:295` (`OperatorQueueScreen`) | A+B | **Kamera operatoru öz iş yerinə çata bilmir.** `IsKioskLocked = Seller or CameraOperator` → sidebar TAM gizlənir (`ShellViewModel.cs:88-91`). `leave-verification` marşrutu `CanVerifyReturns` tələb edir; `PermissionCatalog.cs:139` bu flag-ı YALNIZ `CameraOperator`-a verir. Yəni menyu elementi yalnız sidebar-ı olmayan rol üçün qurulur. Root/Ceo-da bu flag defolt YOXDUR. | `LeaveVerificationQueueView` heç bir rol tərəfindən açıla bilmir. Qayıdış təsdiqi — məhsulun əsas axını — əlçatmazdır. | **Kritik** |
| 2 | `ViewModels/ShellViewModel.cs:151-152` | `controllers/sync_conflicts.py` | A+B | Eyni tələ: `sync-conflicts` menyusu `CanResolveSyncConflicts` ilə qapılıb; `PermissionCatalog.cs:136` bu flag-ı yalnız `CameraOperator`-a verir (IsCameraOnly), o rol isə kiosk-lock-dadır. | `SyncConflictsView` heç kimə görünmür — audit-kritik konfliktlər həll olunmur. | **Kritik** |
| 3 | `Services/ICurrentActorContext.cs:135-143` (`SetOverrides`) | `controllers/permission_matrix.py` | B | `SetOverrides` produksiya kodunda **HEÇ VAXT çağırılmır** (yalnız 3 test faylında: `tests/KompasOS.UI.Tests/{CatalogEditingTests.cs:151, FinePermissionOverrideTests.cs:87, PermissionOverrideSweepTests.cs:125}`). `LoginViewModel.ApplyAuthenticatedActor` (`LoginViewModel.cs:203-231`) onu çağırmır. Nəticədə `_granted`/`_denied` həmişə boşdur və `HasPermission` sadəcə rol-defoltudur. | Fərdi GRANT verilmiş istifadəçi bölməni yenə görmür; fərdi REVOKE olunmuş istifadəçi bölməni yenə görür. `ShellViewModel.cs:94-105`-dəki «bug fix» şərhi funksional olaraq ölüdür. | **Kritik** |
| 4 | `ViewModels/KioskViewModel.cs:45-87` + `Views/Kiosk/KioskMainView.xaml:146-165` | `screens/group_a_kiosk.py:626-1742` (`EmployeeHomeScreen`) | A+B | `kiosk` marşrutu — Seller/CameraOperator-un login-dən sonra düşdüyü YEGANƏ ekran (`LoginViewModel.cs:243-248`) — **tam skeletondur**. `KioskViewModel`-in heç bir use case/repository asılılığı yoxdur; `StartCheckIn` sadəcə enum-u çevirir və «bu skeleton məlumatı göstərir» yazır (`:51`). `EndShift` DB-yə heç nə yazmır. | Satıcı işə başlaya, fasilə istəyə, şift bağlaya bilmir — heç bir əməliyyat qeydə alınmır. | **Kritik** |
| 5 | `ViewModels/KioskViewModel.cs:56-64` + `KioskMainView.xaml:154-156` | `screens/group_b.py:295` (təsdiq operatorda) | B | `SimulateVerified` düyməsi («TƏSDİQ») **işçinin özünə** öz check-in-ini təsdiqləməyə imkan verir. Kamera operatoru tamam yan keçilir. | İşçi öz qayıdışını özü təsdiqləyir — vəzifə ayrılığı UI səviyyəsində pozulur. | **Kritik** |
| 6 | Heç bir yerdə (`grep -rn "IssueLateArrivalAsync\|IssueManualAsync\|IssueAutoDelayAsync" src/` → yalnız `UseCases/FineIssuanceUseCase.cs`) | `screens/group_b.py:984` (`FineEntryScreen`), `controllers/fine_entry.py` | A | **Cərimə vermək mümkün deyil.** `FineIssuanceUseCase`-in üç issue metodunun da UI çağıranı yoxdur. CLAUDE.md-nin `max(0, delay) * 2 + requested` qaydası burada yaşayır və UI-dan əlçatmazdır. | Kamera operatoru gecikməyə görə cərimə yaza bilmir. `FinesReviewView` heç vaxt yaradılmayan cəriməyə baxır. | **Kritik** |
| 7 | `ViewModels/Camera/LeaveVerificationQueueViewModel.cs:199-230` (`ApplyOverrideAsync` çağırılır) — `ApproveOverrideAsync`/`RejectOverrideAsync` çağıranı yox | `screens/group_b.py:675` (`ManualTimeOverrideDialog`) | A+B | `UseCases/LeaveVerificationUseCase.cs:504` və `:517` (dual-control İKİNCİ təsdiqi) heç bir UI-dan çağırılmır. `ApplyOverrideAsync` (`:440`) 30+ dəqiqəlik düzəlişi `RequiresDualControl` vəziyyətinə salır və `ManualOverride.IsEffective` yalnız ikinci təsdiqdən sonra `true` olur. | Operator 30+ dəq. düzəliş tətbiq edir → HR-də təsdiq ekranı yoxdur → override ƏBƏDİ gözləmədə qalır, işçinin icazəsi bağlanmır. Üstəlik `ApplyOverrideAsync` «gözləyən override» halında `InvalidOperationException` atır (`:492-496`) → operator ikinci cəhd də edə bilmir. | **Kritik** |
| 8 | Heç bir yerdə (fine appeal submit) | `screens/group_a_kiosk.py:1127` (`appeal_requested`), `controllers/kiosk_self_service.py:363, 449` (`_submit_appeal`), `screens/group_f.py` (`FineAppealScreen`) | A | **İşçi cəriməyə etiraz edə bilmir.** C#-da apellyasiya YARADAN heç bir UI yoxdur. `FinesReviewViewModel.cs:115-160` yalnız `Approve`/`Reject` edir. `EmployeeHomeViewModel.cs:52, 61` yalnız `AppealDaysLeft`/`HasAppealCountdown` GÖSTƏRİR — düymə yoxdur. | İşçi geri sayımı görür, amma etiraz düyməsi yoxdur. Etiraz icmalı ekranı boş növbəyə baxır. | **Kritik** |
| 9 | `ViewModels/AdminDashboardViewModel.cs:50-57` + `Views/Admin/AdminDashboardView.xaml.cs:12` | `screens/group_c.py` (`DashboardScreen`) | B | `Loaded += async (_, _) => await vm.LoadAsync();` — gizli `async void`. `AdminDashboardViewModel.LoadAsync`-də **`try/catch` YOXDUR**: `_db.HealthCheckAsync()` (`:53`) və `_dir.ListActiveAsync()` (`:55`) qorunmayıb. Bu, login-dən sonrakı İLK ekrandır (`LoginViewModel.cs:247`). | DB offline olanda proqram login-dən dərhal sonra çökür — Python dövrünün əsas crash sinfi. | **Kritik** |
| 10 | `Views/Master/MasterLicensePanelHostWindow.xaml.cs` — çağıranı yox (`grep -rn "MasterLicensePanelHost" src/` → yalnız `App.xaml.cs:810` DI qeydiyyatı) | `controllers/root_control.py:1186` | A+B | **Wave 5 Master License Panel bütövlükdə əlçatmazdır.** 5 ekran (`TenantSubscriptionListView`, `VendorTelemetryDashboardView`, `UpdateBroadcastView`, `KillSwitchOrderWizardWindow`, host pəncərə) DI-da qeyd olunub, lakin `nav.Register` yoxdur, menyu elementi yoxdur və heç bir kod `GetRequiredService<MasterLicensePanelHostWindow>()` çağırmır. | Vendor icarə siyahısını, telemetriyanı, update broadcast-ı və kill-switch sehrbazını aça bilmir. `MasterLicensePanelUseCase.ExecuteKillSwitchAsync` ölüdür. | **Kritik** |
| 11 | `Views/Admin/AdminDashboardView.xaml:43-52` | `screens/group_c.py` | A+B | Dashboard-dakı «Root Control» sürətli-keçid düyməsi **heç bir icazə qapısı olmadan** render olunur (`CommandParameter="root"`). Marşrut isə `RouteAccessPolicy.RootOnly()` (`App.xaml.cs:895-896`). | Admin/HrAdmin/StoreManager/CEO «Root Control» düyməsini görür, klikləyir və izahsız «səlahiyyətiniz yoxdur» alır — CLAUDE.md «görmək = səlahiyyət» qaydasının birbaşa pozuntusu. | **Yüksək** |
| 12 | `ViewModels/ShellViewModel.cs:192-193` vs `App.xaml.cs:959-960` | — | A+B | Menyu `CanContactSupport` ilə qapılıb (defolt: Root, Ceo, Admin, HrAdmin — `PermissionCatalog.cs:31`), marşrut isə `CanViewTechnicalSupport` tələb edir (defolt: **yalnız Root** — `PermissionCatalog.cs:79`). | CEO/Admin/HrAdmin «Dəstək Inbox» menyusunu görür → klik → rədd. | **Yüksək** |
| 13 | `ViewModels/ShellViewModel.cs:113-117` vs `App.xaml.cs:919-920` | — | A+B | «Sənədlər» menyusu `CanManageEmployees` blokunun içindədir (Root/Ceo/Admin/HrAdmin), marşrut isə `CanManageEmployeeDocuments` tələb edir (yalnız Root/Ceo — `PermissionCatalog.cs:45`). | Admin və HrAdmin «Sənədlər»i görür, açanda rədd olunur. | **Yüksək** |
| 14 | `ViewModels/ShellViewModel.cs:145-148` vs `App.xaml.cs:935-936` | — | A+B | «Kataloqlar» menyusu `CanManageWorkModes \|\| CanManageFineTypes \|\| CanManageLeaveTypes` ilə açılır (HrAdmin-də `CanManageLeaveTypes` var — `PermissionCatalog.cs:53`), marşrut isə `CanManageSalesPoints` tələb edir (yalnız Root/Ceo). | HrAdmin «Kataloqlar»ı görür → klik → rədd. İcazə növlərini heç vaxt idarə edə bilmir. | **Yüksək** |
| 15 | `ViewModels/ShellViewModel.cs:199` və `:206` | — | A+B | `dashboard-builder` və `analytics` menyu elementləri **heç bir `if` olmadan** əlavə olunur. Marşrutlar isə icazə tələb edir (`App.xaml.cs:961-962`, `:907-908`). | HrAdmin/StoreManager «Panel Qurucusu»nu görür və rədd olunur. Fərdi revoke olunmuş istifadəçi «Analitika»nı görür və rədd olunur. | **Yüksək** |
| 16 | `ViewModels/ShellViewModel.cs:173-176` vs `App.xaml.cs:901-902`, `:975-976` | — | A | Əks istiqamətli uyğunsuzluq: «Brend» və «Kamera Seçimi» menyusu `CanManageSystemLimits` (RootOnly — `PermissionCatalog.cs:60`) ilə qapılıb, marşrutlar isə `RootCeo()` və `CanManageDevices` (Root/Ceo) icazə verir. | CEO-nun brendinq və kamera seçiminə icazəsi var, amma menyuda element yoxdur → funksiyaya çata bilmir. | **Yüksək** |
| 17 | `ViewModels/ShellViewModel.cs:182-183` vs `App.xaml.cs:951-952` | — | A | «Overtime» menyusu `CanFillDailyAttendance` (Root/Ceo/StoreManager) ilə qapılıb, marşrut isə `CanManageShifts \|\| CanViewEmployeeReports` (Admin və HrAdmin-də də var). | Admin/HrAdmin overtime izləməsinə icazəli, amma menyuda görmür. | **Orta** |
| 18 | `ViewModels/ShellViewModel.cs:82-211` — `admin` üçün NavItem yoxdur; `Controls/HaulixShell/AppSidebar.xaml:43` yalnız `NavItems`-i render edir; `AppHeader.xaml:97-104` loqoda klik hadisəsi yoxdur | `shell/menu.py:799` (`build_default_registry` — dashboard menyu elementi ilə) | A+B | **Dashboard-a qayıtmaq yolu yoxdur.** `admin` marşrutu yalnız login-dən sonrakı ilkin keçiddir (`LoginViewModel.cs:247`). Sidebar-da, header-də və loqoda «ana səhifə» yoxdur. | İstifadəçi hər hansı bölməyə keçdikdən sonra dashboard-a yalnız çıxıb yenidən daxil olmaqla qayıda bilir. | **Yüksək** |
| 19 | `ViewModels/AdminDashboardViewModel.cs:56` | — | B | `LoadAsync` hər çağırışda `Stats.Add(...)` edir, `Stats.Clear()` yoxdur. View və VM `AddSingleton`-dur (`App.xaml.cs:667`, `:834`), WPF `Loaded` isə vizual ağaca hər qoşulmada yenidən atəşlənir. | Dashboard-a hər qayıdışda «Aktiv işçilər» kartı təkrar-təkrar əlavə olunur. | **Orta** |
| 20 | `Views/Admin/AdminDashboardView.xaml:30` | `screens/group_c.py` (`DashboardScreen` — canlı sağlamlıq) | A+B | `<haulix:StatusBadge Kind="Aktiv" Label="Online" />` sabit kodlanıb; yanındakı `DbHealthMessage` isə `✗ ...` göstərə bilər (`AdminDashboardViewModel.cs:54`). | İstifadəçi «Online» nişanı ilə «✗ DB əlçatmazdır» mətnini eyni sətirdə görür — sistem sağlamlığına dair yanlış siqnal. | **Orta** |
| 21 | `Views/Shared/ReasonInputWindow.xaml:29` + `.xaml.cs:16-22` | `widgets/forms.py` | B | `Prompt(title, …)` parametri **heç yerdə göstərilmir**: başlıq TextBlock-u sabit «Səbəb daxil edin»dir və `Window.Title` `WindowStyle="None"` (`:8`) səbəbindən görünmür. Bu modal 25 yerdə istifadə olunur. | PIN sıfırlama, şifrə sıfırlama, vəzifə kodu, sənəd nömrəsi — hamısı «Səbəb daxil edin» başlığı ilə açılır. İstifadəçi nə istənildiyini yalnız alt mətndən anlayır. | **Yüksək** |
| 22 | `Views/Shared/ReasonInputWindow.xaml:35-41` ← `ViewModels/Users/UserManagementViewModel.cs:113`, `:138` | — | B | Yeni PIN və yeni müvəqqəti şifrə **maskasız `TextBox`**-da daxil edilir (`PasswordBox` deyil), üstəlik `AcceptsReturn="True"` və yalnız `minLength` yoxlanılır — rəqəm/mürəkkəblik yoxlaması yoxdur. | HR-in ekranında işçinin yeni PIN-i/şifrəsi açıq görünür. Həmçinin PIN-ə hərf yazmaq mümkündür, sonra kiosk PIN-pad-ı (`KioskPinPadView.xaml:45-56` — yalnız rəqəm) onu heç vaxt daxil edə bilmir. | **Yüksək** |
| 23 | `Views/Catalog/CatalogManagementView.xaml:65, 217, 383`; `Views/Campaigns/CampaignPeriodsView.xaml:52`; `Views/Dashboard/DashboardBuilderView.xaml:39, 47, 57`; `Views/Attendance/DailyAttendanceSheetView.xaml:183, 194, 205, 217`; `Views/DbSwitch/DbSwitchView.xaml:153`; `Views/Admin/AdminDashboardView.xaml:57` | `theme/qss.py`, `widgets/buttons.py` | B | Sistemli naxış: icazə `IsEnabled="{Binding CanEdit/CanManage/CanStartKiosk}"` ilə tətbiq olunur — məzmun **deaktiv halda render olunur**. CLAUDE.md: «UI never renders content a role isn't authorized for, even in a disabled state». | İcazəsi olmayan istifadəçi bütün redaktə sahələrini və düymələri görür (boz halda) — hansı səlahiyyətlərin mövcud olduğunu sızdırır. | **Yüksək** |
| 24 | `ViewModels/Kiosk/EmployeeHomeViewModel.cs:86-93` + `Views/Kiosk/EmployeeHomeView.xaml:224-239` | `screens/group_a_kiosk.py:658-673` | A | Python `EmployeeHomeScreen` 13 əməliyyat siqnalı verir: `action_requested`(:815), `photo_change_requested`(:777), `logout_requested`(:781), `tasks_requested`(:1070), `rewards_requested`(:1097), `appeal_requested`(:1127), `open_shift_release_requested`(:1243), `open_shift_claim_requested`(:1278), `annual_leave_request_requested`(:1350), `transfer_withdraw_requested`(:1489), `transfer_request_requested`(:1494), `handoff_note_requested`(:1577), `handoff_acknowledge_requested`(:1613). C#-da **2** var: `StartBreak`, `Logout`. | İşçi: açıq şifti götürə/buraxa bilmir, illik məzuniyyət sorğusu verə bilmir, filial köçürmə sorğusu verə/geri götürə bilmir, tapşırıq sübutu göndərə bilmir, təhvil qeydini təsdiqləyə bilmir, xal detalına baxa bilmir, profil şəklini dəyişə bilmir. Kartlar məlumatı göstərir, amma hamısı **yalnız oxunandır**. | **Kritik** |
| 25 | `ViewModels/Kiosk/EmployeeHomeViewModel.cs` — fasilə növü seçimi yoxdur | `screens/group_a_kiosk.py:908` (`set_break_options`), `:940` (`selected_break_leave_type_id`) | A | Python-da fasilə kartında icazə növü ComboBox-u var; C#-da `StartBreakCommand` növ seçimi olmadan çağırılır. | İşçi hansı icazə növü ilə fasiləyə çıxdığını seçə bilmir. | **Orta** |
| 26 | `Views/Kiosk/KioskPinPadView.xaml:45-56` | `screens/group_a_kiosk.py:254` (`_build_face_button`), `:273` (`face_login_requested`) | A | PIN-pad-da üz ilə giriş düyməsi yoxdur. C#-da ümumiyyətlə üz idarəetməsi ekranı yoxdur (`controllers/face_login.py`, `face_setup.py`, `face_control.py`, `screens/face_control.py` — heç birinin qarşılığı yoxdur). | İşçi üzlə daxil ola bilmir; HR üz şablonlarını qeyd/silə bilmir. `FaceControlUseCase.AllowsOperation` ölüdür. | **Yüksək** |
| 27 | `ViewModels/KioskShellViewModel.cs:363-368` | — | B | Qayıdış qeydiyyatı uğursuz olanda xəta mesajı `_homeVm.FinesStatus`-a yazılır — yəni **Cərimələr kartının** alt yazısına. | İstifadəçi «Qayıdış qeydə alınmadı» mesajını cərimə kartında axtarmalıdır; status kartında heç nə dəyişmir. | **Orta** |
| 28 | `ViewModels/KioskShellViewModel.cs:455-457` | — | B | `VerifySessionPin`: `catch { return false; }` — Argon2 istisnası (korlanmış hash, pepper uyğunsuzluğu) «PIN yanlışdır» kimi udulur, log da yazılmır. | İşçi düzgün PIN yazır, «yanlış PIN» alır və səbəbi heç kim öyrənə bilmir. | **Orta** |
| 29 | `ViewModels/Developer/DeveloperConsoleViewModel.cs:69-78` | `screens/group_i.py` | B | `LoadAsync`-də `_permissions.HasPermissionAsync(...)` `try/catch`-siz çağırılır, view isə `Loaded += async …` (`Views/Developer/DeveloperConsoleView.xaml.cs:12`) — gizli `async void`. | DB əlçatmaz olanda Developer Console açılışı prosesi çökdürür. | **Yüksək** |
| 30 | `ViewModels/RecoveryViewModel.cs:72-86` | `controllers/recovery_console.py` (753 sətr), `screens/group_a_entry.py` (`ConnectionSettingsScreen`) | A+B | `OpenLogsFolder`/`OpenConfigFolder` qovluq yoxdursa **səssizcə heç nə etmir** (`if (Directory.Exists(...))` — else qolu yoxdur). Həmçinin C# recovery-də bağlantı parametrlərini REDAKTƏ etmək yoxdur; yalnız test + qovluq açma var (97 sətr vs 753). | İstifadəçi düyməyə basır, heç nə olmur, səbəb bilinmir. Bağlantı sınıqdırsa onu bərpa ekranından düzəldə bilmir. | **Yüksək** |
| 31 | `Controls/HaulixShell/AppHeader.xaml:46-52` | `screens/group_g.py` (`NotificationPanel`), `controllers/notifications.py` | A+B | Bildiriş zəngi düyməsinin `Command`-ı yoxdur; `CountBadge Count="0"` sabitdir (`:56`). | Zəngə basmaq heç nə etmir; bildiriş sayı həmişə 0. Bildiriş paneli ümumiyyətlə köçürülməyib. | **Yüksək** |
| 32 | `Controls/HaulixShell/AppHeader.xaml:105-110` | `shell/admin_shell.py` | A | Qlobal axtarış qutusu `Visibility="Collapsed"`. | Qlobal axtarış yoxdur. | **Aşağı** |
| 33 | `ViewModels/Reports/MonthlyReportsViewModel.cs:227-440` (4 əmr) | `controllers/report_export.py:530` (`_on_correction`), `:553` (`_open_correction_dialog`), `:596` (`_submit_correction`); `screens/group_h.py` (`ExportCorrectionDialog`) | A | Export düzəliş (correction) axını köçürülməyib: `ExportPreflightUseCase.RecordCorrectionAsync` və `ListCorrectionsAsync` ölüdür. | İxracdan sonra aşkarlanan səhvi düzəldib qeyd edə bilmir — `CanManageExportCorrections` flag-ının UI-da qarşılığı yoxdur. | **Yüksək** |
| 34 | `ViewModels/Users/UserManagementViewModel.cs` (7 əmr: ResetPin, ResetPassword, Deactivate, Reactivate, ChangePosition, CreateEmployee, Refresh) | `controllers/user_lifecycle.py` (598), `controllers/user_admin.py` | A | İşçi məlumatlarını REDAKTƏ etmək yoxdur — `UserManagementUseCase.UpdateProfileAsync` çağıranı yoxdur. Offboarding checklist də yoxdur (`OffboardingChecklistUseCase` bütövlükdə ölüdür; `screens/offboarding_checklist.py` qarşılığı yoxdur). | Yanlış yazılmış ad/telefon/vəzifə tarixi düzəldilə bilmir; işdən çıxma prosesi izlənmir. | **Orta** |
| 35 | `ViewModels/EmployeesListViewModel.cs` (2 əmr: Refresh, CreateEmployee) | `screens/group_c.py` (`UsersScreen`) | A | İşçi siyahısı praktiki olaraq yalnız oxunandır. | Siyahıdan işçi detalına keçid yoxdur (`NavigateTo` çağıranları: yalnız `App.xaml.cs`, `LoginViewModel`, `RecoveryViewModel`, `ShellViewModel` — ekranlararası naviqasiya ÜMUMİYYƏTLƏ yoxdur). | **Orta** |
| 36 | `ViewModels/AnalyticsViewModel.cs` (1 əmr) | `screens/group_c.py`, `controllers/screen_data.py:4059` | A+B | Analitika ekranında filtr/tarix aralığı/ixrac əmri yoxdur — yalnız `LoadAsync`. | İstifadəçi analitikanı dövrə görə süzə və ya ixrac edə bilmir. | **Orta** |
| 37 | Bütün `Views/**/*.xaml.cs:12` (`Loaded += async (_, _) => await vm.LoadAsync();` — 40 fayl) | `screens/base.py` (`ContentSwitcher`, bölmə xəta banneri) | B | Bu naxış gizli `async void`-dir: `LoadAsync`-dən sızan hər istisna dispatcher-də tutulmamış qalır → proses çökür. 4 VM-in `LoadAsync`-i qorunmayıb (#9, #29 və `AuditLogViewerViewModel.cs:53`, `RootControlViewModel.cs:149`). Həmçinin Python-un bölmə-səviyyəli xəta izolyasiyası (`SectionResult`/`SectionFailure`) köçürülməyib. | Bir bölmənin uğursuzluğu bütün ekranı boş qoyur (və ya prosesi çökdürür), Python-da isə ekranın qalanı işləyirdi. | **Yüksək** |
| 38 | `Services/NavigationService.cs:88` | `presentation/navigation.py` | B | View-lar `AddSingleton`-dur (`App.xaml.cs:689-703`, `:831-838`), `SetCurrent` isə eyni instansiyanı təkrar qoşur. `Loaded` hər qoşulmada atəşlənir → `LoadAsync` təkrarlanır. Əksər VM-lərdə kolleksiyalar `Clear()` edilir, lakin #19-dakı kimi istisnalar var və hər keçiddə lazımsız DB sorğusu gedir. | Naviqasiyada gecikmə; bəzi ekranlarda dublikat sətirlər. | **Orta** |
| 39 | `Services/NavigationService.cs:77-78` | — | B | `NavigateTo` naməlum marşrut üçün `InvalidOperationException` atır; `ShellViewModel.Navigate` (`:215`) `try/catch`-siz çağırır. | Marşrut adı səhv yazılsa (menyu ilə `nav.Register` arasında uyğunsuzluq) proses çökür — mesaj yoxdur. | **Orta** |
| 40 | `ViewModels/LoginViewModel.cs:243-248` + `Services/NavigationService.cs:80-86` | `presentation/app.py` | B | `RouteAfterLogin` `admin`-ə göndərir, lakin `admin` marşrutu `CanViewSystemHealth \|\| CanViewEmployeeReports` tələb edir (`App.xaml.cs:905-906`). Bu ikisi də olmayan rol (məs. fərdi revoke) üçün `NavigateTo` `SetCurrent` çağırmır — `CurrentView` LoginView olaraq qalır, amma `IsShellVisible` artıq `true`-dur. | İstifadəçi «Uğurlu — səhifəyə keçid…» yazısını görür, sidebar açılır, mərkəzdə isə hələ də login formu qalır. | **Yüksək** |
| 41 | `ViewModels/AdminDashboardViewModel.cs:26-31` | — | B | `CanStartKiosk` `_actor.ActorRole`-u birbaşa müqayisə edir, `HasPermission` istifadə etmir — layihənin öz qaydasından kənar yeganə yer. | Fərdi icazə dəyişikliyi kiosk düyməsinə təsir etmir. | **Orta** |
| 42 | `Views/Placeholder/ComingSoonView.xaml.cs:11-25` | — | B | `KioskPlaceholderView`, `AdminPlaceholderView`, `RootPlaceholderView`, `RecoveryPlaceholderView` sinifləri var, lakin nə DI-da, nə `nav.Register`-də istifadə olunmur. `coming-soon` marşrutu `NavigationService.cs:25`-də pre-auth siyahısındadır, amma qeydiyyatdan keçmir. | Ölü kod; `coming-soon`-a naviqasiya `InvalidOperationException` atar. | **Aşağı** |
| 43 | `App.xaml.cs:987-989` | — | B | `bento-demo`, `glass-demo`, `haulix-demo` marşrutları `RootOnly()` ilə qeyd olunub, lakin menyu elementi yoxdur və heç bir kod ora naviqasiya etmir. | Dizayn demo-ları praktiki olaraq əlçatmazdır (istehsalatda problem deyil, amma ölü qeydiyyatdır). | **Aşağı** |
| 44 | `src/KompasOS.UI` bütövlükdə (`grep -rn "I18n\|Translator\|\.resx"` → 0) | `i18n/translator.py`, `i18n/catalog_az.py`, `i18n/text.py` (`az_upper`) | A | Lokallaşdırma mexanizmi yoxdur; bütün mətnlər sərt kodlanıb. `az_upper` (İ/ı hərfləri üçün düzgün böyütmə) qarşılığı yoxdur — XAML-da `ToUpper` istifadə olunan yerlərdə «İşçilər» → «IŞÇILƏR» kimi səhv çıxar. | Yalnız Azərbaycan dili qərarı verilibsə, birinci hissə problem deyil; `az_upper` isə dildən asılı olmayaraq lazımdır. **Bu qərarın verilib-verilmədiyini koddan müəyyən edə bilmirəm.** | **Aşağı** |

### Modal NameScope naxışı — yoxlanıldı, PROBLEM YOXDUR

`ReasonInputWindow.xaml:15-25`, `ChangePasswordWindow.xaml:15-25`, `ChoiceInputWindow.xaml:14-23`,
`DualControlWindow.xaml:14-23` — hamısında `GlassPanel` **qardaş** fon qatı kimi işlədilib,
wrapper kimi deyil. `GlassPanel`-in `ContentControl`+`ControlTemplate`-ə keçirilməsindən
(commit `f64b4d8`) sonra wrapper istifadəsi də təhlükəsizdir
(`DbSwitchView.xaml:105`, `PluginInstallWizard.xaml:104`, `RecoveryView.xaml:13`,
`KillSwitchOrderWizardWindow.xaml:39` — hamısı işləyir). Bu maddədə tapıntı yoxdur.

---

# 2. Ölü funksiyalar — Core-da var, HEÇ BİR UI çağırmır

Metod adının `src/KompasOS.UI` altında `.MetodAdı(` şəklində çağıranı yoxdur.
Bütün siyahı `src/` üzrə (Infrastructure daxil) təkrar yoxlanıldı — yalnız testlərdə çağırılır.

## 2.1 Bütövlükdə ölü use case sinifləri (8)

| # | Use case | Python UI qarşılığı | Nəticə |
|---|---|---|---|
| D1 | `ExceptionEngineUseCase` | `screens/group_i.py` (`ExceptionsScreen`), `controllers/exceptions.py` | İstisna inbox-u yoxdur; `CanViewExceptions` flag-ının UI-da yeri yoxdur |
| D2 | `FieldReportUseCase` | `screens/field_reports.py` (998), `controllers/field_reports.py` (632) | Sahə hesabatı yazıla/bağlana bilmir |
| D3 | `LicenseStatusUseCase` | `screens/group_e.py` (`LicenseInactiveScreen`) | Lisenziya vəziyyəti görünmür; lisenziya bitəndə istifadəçi izahsız qalır |
| D4 | `OffboardingChecklistUseCase` | `screens/offboarding_checklist.py` | İşdən çıxma checklist-i yoxdur |
| D5 | `OpenShiftMarketUseCase` | `screens/open_shift.py`, `controllers/open_shift.py` (600) | Açıq şift bazarı yoxdur |
| D6 | `SalesPointsUseCase` | `screens/group_f.py` (`SalesPointsScreen`), `controllers/sales_points.py`, `points_disputes.py` | Xal verilə/düzəldilə/mübahisə edilə bilmir |
| D7 | `TaskWorkflowUseCase` | `screens/group_f.py` (`TasksScreen`), `controllers/tasks.py` | Tapşırıq təyin/sübut/təsdiq axını yoxdur |
| D8 | `WhatsNewUseCase` | `screens/whats_new.py`, `controllers/whats_new.py` | «Nə Yeni?» jurnalı yoxdur |

## 2.2 Qismən ölü — sinif istifadə olunur, metodun çağıranı yoxdur (96 metod)

| Use case | Çağırılmayan metodlar | Bunun mənası |
|---|---|---|
| `FineIssuanceUseCase` | `IssueLateArrivalAsync`, `IssueManualAsync`, `IssueAutoDelayAsync`, `LateArrivalIdempotencyKey`, `AutoDelayIdempotencyKey` | **Cərimə vermək mümkün deyil** (#6) |
| `LeaveVerificationUseCase` | `ApproveOverrideAsync`, `RejectOverrideAsync` | **Dual-control override əbədi gözləmədə** (#7) |
| `MorningCheckInUseCase` | `StartAsync` | Səhər check-in axını UI-dan başlamır (#4) |
| `ShiftUseCase` | `StartAsync`, `EndAsync` | Şift açma/bağlama DB-yə düşmür (#4) |
| `AnnualLeaveUseCase` | `SubmitAsync`, `CancelApprovedAsync`, `ApproveAsSickLeaveAsync` | İllik məzuniyyət sorğusu verilə/ləğv edilə bilmir; xəstəlik icazəsinə çevrilmə yoxdur |
| `ShiftSwapUseCase` | `SubmitAsync`, `PendingInboxAsync`, `MyRequestsAsync`, `AttachManagerNoteAsync`, `RequireRequestAsync` | Növbə dəyişmə axını bütövlükdə UI-sızdır |
| `ShiftPlanningUseCase` | `ViewMatrixAsync`, `AssignWeekAsync`, `AssignWorkDayAsync`, `AssignOffDayAsync`, `ClearDayAsync`, `ApplyAssignmentAsync`, `ForLabor` | Növbə planlaşdırma matrisi yoxdur (`screens/group_c.py` `ShiftPlanningScreen`/`DailyRosterScreen`) |
| `EmployeeTransferUseCase` | `SubmitAsync`, `WithdrawAsync` | Filial köçürmə sorğusu (#24) |
| `BreakGlassUseCase` | `RequestGrantAsync`, `ApproveGrantAsync`, `RejectGrantAsync`, `RevokeGrantAsync` | Fövqəladə giriş reyestri UI-sızdır (`screens/break_glass.py`) |
| `DualControlDeadlockGuardUseCase` | `CheckAsync`, `CheckBeforeChangeAsync`, `CheckBeforeFlagLossAsync` | İcazə dəyişikliyi zamanı dual-control deadlock xəbərdarlığı istifadəçiyə çatmır |
| `PerformanceReviewsUseCase` | `SubmitReviewAsync`, `ListOwnAsync` | Performans qiymətləndirməsi yoxdur |
| `AnnouncementUseCase` | `BroadcastAsync`, `WithdrawAsync` | Elan yayımlana bilmir (`CanBroadcastAnnouncements` UI-sız) |
| `ExportPreflightUseCase` | `RecordCorrectionAsync`, `ListCorrectionsAsync`, `FilterByRole` | Export düzəlişi (#33) |
| `AttendanceReportUseCase` | `ExportMonthlyAsync` | Aylıq davamiyyət ixracı ayrıca yoldan gedir; bu metod istifadəsizdir |
| `PayslipUseCase` | `RenderMonthlyAsync` | Əmək haqqı vərəqəsi yaradılmır |
| `FineManagementUseCase` | `ReverseAsync`, `UndecidedAppealCountAsync` | Cərimə geri qaytarıla bilmir; qərar verilməmiş etiraz sayacı göstərilmir |
| `EmployeeDocumentsUseCase` | `AttachFileAsync` | Sənədə fayl əlavə edilə bilmir (yalnız metadata) |
| `UserManagementUseCase` | `UpdateProfileAsync` | İşçi məlumatı redaktə edilə bilmir (#34) |
| `DailyAttendanceSheetUseCase` | `ListUnconfirmedAsync` | Təsdiqlənməmiş tabellər siyahısı göstərilmir |
| `CatalogManagementUseCase` | `ListWorkModesForSelectionAsync`, `ListFineTypesForSelectionAsync` | Digər ekranlarda kataloq seçimi (cərimə növü seçimi) qurulmayıb |
| `EmployeeProfileUseCase` | `CanViewAsync`, `VisibleEmployeeIds` | Profil görünürlük qapısı UI-da tətbiq olunmur |
| `SupportChatUseCase` | `SendAsync` | İşçi tərəfli dəstək çatı yoxdur (`screens/group_e.py` `SupportChatWidget`) |
| `FaceControlUseCase` / `FaceDuplicatesUseCase` | `AllowsOperation` / `FindAsync` | Üz idarəetməsi UI-sız (#26) |
| `FraudDetectionUseCase` | `FindDuplicatesAsync`, `ScoreCollusionAsync` | Fırıldaq siqnalları göstərilmir |
| `PairCorrelationUseCase` | `EvaluateAsync` | Cüt korrelyasiya analizi göstərilmir |
| `AttritionRiskUseCase` / `BehaviorBaselineUseCase` | `RecalculateAllAsync` | Yenidən hesablamanı işə salan UI yoxdur (`screens/attrition_risk.py` qarşılığı yoxdur) |
| `BulkOperationsUseCase` | — sinif istifadə olunur, ekran yoxdur (`screens/bulk_operations.py` 730 sətr) | Toplu əməliyyat ekranı yoxdur |
| `PermissionRequestUseCase` | `RequestAsync` | İstifadəçi əlavə icazə tələb edə bilmir |
| `MasterLicensePanelUseCase` | `ExecuteKillSwitchAsync` | Kill-switch icra edilə bilmir (#10) |
| `VendorTelemetryUseCase` | `ReportAsync` | Telemetriya göndərilmir |
| `MultiStoreBenchmarkUseCase` | `StoreVsNetworkAsync` | Mağaza↔şəbəkə müqayisəsi ekranda yoxdur |
| `SalesReviewQueueUseCase` | `QueueSizeAsync` | Növbə sayacı göstərilmir |
| `SyncConflictsUseCase` | `OpenCountAsync` | Açıq konflikt sayacı göstərilmir |
| `ReportingUseCase` | `LoadSharePolicyAsync` | Paylaşım siyasəti UI-da tətbiq olunmur |
| `DeveloperConsoleUseCase` | `TopCrashes`, `WidespreadCrashes`, `Thresholds` | Konsol bu kəsimləri göstərmir |
| `ExecutiveDigestUseCase` / `PaymentRemindersUseCase` / `JobRunnerUseCase` | `RunAsync`, `RunDueAsync`, `BuildMessage` | Planlaşdırılmış işlər — **heç bir yerdən (UI və ya Infrastructure) çağırılmır**; scheduler qoşulmayıb |
| `AttendanceApprovalUseCase` | `Rejected` | — |

---

# 3. Marşrut ↔ menyu ↔ DI matrisi (qısa)

Aşağıdakı marşrutların **DI-da qeydiyyatı və `nav.Register`-i var, lakin `ShellViewModel`-də
menyu elementi YOXDUR**:

| Marşrut | View | Necə açılır? |
|---|---|---|
| `admin` | `AdminDashboardView` | Yalnız login-dən sonra bir dəfə (#18) |
| `kiosk` | `KioskMainView` | Yalnız Seller/CameraOperator login-i |
| `bento-demo`, `glass-demo`, `haulix-demo` | demo view-lar | Heç cür (#43) |

**DI-da var, marşrutu da menyusu da yoxdur** (əlçatmaz): `MasterLicensePanelHostWindow`,
`TenantSubscriptionListView`, `VendorTelemetryDashboardView`, `UpdateBroadcastView`,
`KillSwitchOrderWizardWindow` (#10), `ComingSoonView` və 4 törəməsi (#42).

**Menyusu var, marşrut icazəsi ilə uyğunsuz** (klik → rədd): `support-inbox` (#12),
`documents` (#13), `catalog` (#14), `dashboard-builder`, `analytics` (#15).

**Marşrut icazəsi var, menyu elementi yoxdur** (funksiya əlçatmaz): `branding`,
`camera-picker` CEO üçün (#16), `overtime` Admin/HrAdmin üçün (#17).

**Menyusu var, amma menyunu görə biləcək rol sidebar-ı görmür** (heç kimə əlçatmaz):
`leave-verification` (#1), `sync-conflicts` (#2).
