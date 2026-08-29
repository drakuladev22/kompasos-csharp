# KompasOS Dizayn Dili Matrisi (Faza 7)

Bu sənəd `src/KompasOS.UI/Views/` altındakı **56 XAML view**-i üç dizayn dilinə
paylayır: **Bento Grid**, **Liquid Glass**, **Haulix Lojistik**. Matris Faza 9-un
paralel apply-agent pipeline-ının giriş sənədidir.

Mənbə: `prompt/CSHARP_LOGIC_UI_FIX.md` — Faza 7 kriteriyaları.

---

## 1. Dizayn dili qısa qaydaları

| Dil | Nə vaxt | Nə vaxt YOX |
|---|---|---|
| **Bento Grid** | Data-ağır dashboard-lar; müxtəlif ölçülü kart mozaikası | Sıralı əməliyyat cədvəlləri, dialoglar, tam-ekran kiosk |
| **Liquid Glass** | Modal/dialog, sidebar overlay, toast, chat float, splash | Canlı saat, virtualized DataGrid, canlı kamera preview, FPS < 45 |
| **Haulix Lojistik** | Operativ iş ekranları: siyahılar, matrislər, queue, audit | Boş dashboard, tam-ekran modal |

Rəng-kodları (Haulix): Aktiv=#22C55E, Diqqət=#F59E0B, Problem=#EF4444,
Gözləmə=#6B7280, Məlumat=#3B82F6.

---

## 2. Tam matris (56 view)

| # | Ekran (View) | Fayl yolu | Əsas stil | Bento? | Liquid? | Haulix? | Səbəb (Az) | P |
|---|---|---|---|---|---|---|---|---|
| 1 | MainWindow shell | `Views/MainWindow.xaml` | Haulix | – | – | ✓ | Header+Sidebar+StatusBar konteynerdir; bütün ekranların çərçivəsi. | P1 |
| 2 | LoginView | `Views/Login/LoginView.xaml` | Liquid Glass | – | ✓ | – | Auth modal-tip ekran; brend fon üzərində şüşə panel + PIN input. | P1 |
| 3 | KioskMainView | `Views/Kiosk/KioskMainView.xaml` | Hibrid (Bento + Glass float + solid clock) | ✓ | ✓ | – | Tam-ekran, sidebar YOX; Bento tile-lar, chat GlassFloat, saat solid. | P1 |
| 4 | AdminDashboardView | `Views/Admin/AdminDashboardView.xaml` | Bento Grid | ✓ | – | – | Rol-əsaslı KPI kart mozaikası — məlumat-ağır dashboard. | P1 |
| 5 | RootControlCenterView | `Views/RootControl/RootControlCenterView.xaml` | Hibrid (Bento + Haulix) | ✓ | – | ✓ | Sistem sağlamlıq kartları + tenant/audit cədvəli. | P4 |
| 6 | MultiStoreBenchmarkView | `Views/Benchmarks/MultiStoreBenchmarkView.xaml` | Bento Grid | ✓ | – | – | Mağazalararası KPI müqayisə paneli — dashboard. | P2 |
| 7 | VendorTelemetryDashboardView | `Views/Master/VendorTelemetryDashboardView.xaml` | Bento Grid | ✓ | – | – | Vendor tərəfi telemetriya — kart mozaikası. | P4 |
| 8 | DashboardBuilderView | `Views/Dashboard/DashboardBuilderView.xaml` | Bento Grid | ✓ | – | – | Drag-drop Bento canvas; kart əlavə/sil. | P3 |
| 9 | AnalyticsView | `Views/Analytics/AnalyticsView.xaml` | Bento Grid | ✓ | – | – | Chart-heavy analitika — dashboard. | P2 |
| 10 | EmployeeProfileView | `Views/Profile/EmployeeProfileView.xaml` | Bento Grid | ✓ | – | – | Bir işçinin bio + KPI + qrafik kart mozaikası. | P2 |
| 11 | EmployeesListView | `Views/Employees/EmployeesListView.xaml` | Haulix | – | – | ✓ | İşçi siyahısı DataGrid — sıx sətrlər, status badge. | P2 |
| 12 | FinesReviewView | `Views/Fines/FinesReviewView.xaml` | Haulix | – | – | ✓ | Fine appeal queue — rəng-kodlu status, əməliyyat cədvəli. | P2 |
| 13 | FineManagementView | `Views/Fines/FineManagementView.xaml` | Haulix | – | – | ✓ | Fine issue/list ekranı — cədvəl + filter. | P2 |
| 14 | SalesReviewQueueView | `Views/SalesReview/SalesReviewQueueView.xaml` | Haulix | – | – | ✓ | Return/sales review queue — sıx cədvəl. | P2 |
| 15 | SyncConflictsView | `Views/SyncConflicts/SyncConflictsView.xaml` | Haulix | – | – | ✓ | Konflikt siyahısı + side-by-side diff — operativ. | P2 |
| 16 | CampaignPeriodsView | `Views/Campaigns/CampaignPeriodsView.xaml` | Haulix | – | – | ✓ | Kampaniya siyahısı + status badge — cədvəl. | P3 |
| 17 | UserManagementView | `Views/Users/UserManagementView.xaml` | Haulix | – | – | ✓ | Users CRUD + rol badge — cədvəl. | P2 |
| 18 | PositionManagementView | `Views/Positions/PositionManagementView.xaml` | Haulix | – | – | ✓ | Vəzifə siyahısı + icazə matrisi. | P3 |
| 19 | EmployeeDocumentsView | `Views/Documents/EmployeeDocumentsView.xaml` | Haulix | – | – | ✓ | Sənəd siyahısı + status badge (bitib/qüvvədə). | P3 |
| 20 | BackupAccessView | `Views/Backup/BackupAccessView.xaml` | Haulix | – | – | ✓ | Backup əməliyyat cədvəli + audit. | P3 |
| 21 | ErpConnectionView | `Views/Erp/ErpConnectionView.xaml` | Haulix | – | – | ✓ | Çox-server 1C bağlantı vəziyyəti — status matris. | P3 |
| 22 | WebhookRegistryView | `Views/Webhooks/WebhookRegistryView.xaml` | Haulix | – | – | ✓ | Webhook siyahısı + son status. | P4 |
| 23 | PluginManagementView | `Views/Plugins/PluginManagementView.xaml` | Haulix | – | – | ✓ | Plugin siyahısı + versiya + status. | P4 |
| 24 | OvertimeTrackingView | `Views/Overtime/OvertimeTrackingView.xaml` | Haulix | – | – | ✓ | İş vaxtı artıqlığı cədvəli + təsdiq statusu. | P2 |
| 25 | AuditLogViewerView | `Views/Audit/AuditLogViewerView.xaml` | Haulix | – | – | ✓ | Audit log — virtualized DataGrid, tarixli. | P3 |
| 26 | StaffingPatternView | `Views/Staffing/StaffingPatternView.xaml` | Haulix | – | – | ✓ | Shift matrix — vaxt-vəzifə cədvəli. | P2 |
| 27 | DocumentComplianceView | `Views/Compliance/DocumentComplianceView.xaml` | Haulix | – | – | ✓ | Uyğunluq statusu — cədvəl + rəng-kod. | P3 |
| 28 | SupportInboxView | `Views/Support/SupportInboxView.xaml` | Haulix | – | – | ✓ | Support ticket inbox — cədvəl + prioritet badge. | P3 |
| 29 | CatalogManagementView | `Views/Catalog/CatalogManagementView.xaml` | Haulix | – | – | ✓ | Məhsul kataloqu — DataGrid + filter. | P3 |
| 30 | CameraPickerView | `Views/Camera/CameraPickerView.xaml` | Haulix (canlı preview solid) | – | – | ✓ | Kamera seçimi + canlı preview — preview blur olunmamalıdır. | P3 |
| 31 | TenantSubscriptionListView | `Views/Master/TenantSubscriptionListView.xaml` | Haulix | – | – | ✓ | Tenant abunə siyahısı — cədvəl. | P4 |
| 32 | UpdateBroadcastView | `Views/Master/UpdateBroadcastView.xaml` | Haulix | – | – | ✓ | Update wave siyahısı + progress. | P4 |
| 33 | PosThresholdView | `Views/PosThresholds/PosThresholdView.xaml` | Haulix | – | – | ✓ | POS eşik parametrləri cədvəli. | P3 |
| 34 | ExecutiveDigestConfigView | `Views/Digest/ExecutiveDigestConfigView.xaml` | Haulix | – | – | ✓ | Digest resipient/rule siyahısı. | P4 |
| 35 | DbSwitchView | `Views/DbSwitch/DbSwitchView.xaml` | Liquid Glass | – | ✓ | – | Kritik təsdiq modalı — dual-control PIN + audit. | P4 |
| 36 | DeveloperConsoleView | `Views/Developer/DeveloperConsoleView.xaml` | Haulix | – | – | ✓ | Log viewer + REPL — sıx mətn, solid (yenilənir). | P4 |
| 37 | TenantBrandingView | `Views/Branding/TenantBrandingView.xaml` | Haulix | – | – | ✓ | Rəng/logo form + preview paneli. | P4 |
| 38 | TelegramConfigView | `Views/Telegram/TelegramConfigView.xaml` | Haulix | – | – | ✓ | Bot token/chat konfiqurasiya formu. | P4 |
| 39 | RecoveryView | `Views/Recovery/RecoveryView.xaml` | Liquid Glass | – | ✓ | – | Ctrl+Shift+K bərpa ekranı — brend fon + glass panel. | P4 |
| 40 | FirstRunSetupWizard | `Views/Onboarding/FirstRunSetupWizard.xaml` | Liquid Glass | – | ✓ | – | Onboarding wizard — addım-addım glass modal. | P1 |
| 41 | PluginInstallWizard | `Views/Plugins/PluginInstallWizard.xaml` | Liquid Glass | – | ✓ | – | Install wizard — çox-addım glass modal. | P4 |
| 42 | KillSwitchOrderWizardWindow | `Views/Master/KillSwitchOrderWizardWindow.xaml` | Liquid Glass | – | ✓ | – | Kritik təsdiq wizard — dual-control glass modal. | P4 |
| 43 | MasterLicensePanelHostWindow | `Views/Master/MasterLicensePanelHostWindow.xaml` | Liquid Glass | – | ✓ | – | Master host pəncərəsi — glass shell. | P4 |
| 44 | ErpServerEditWindow | `Views/Erp/ErpServerEditWindow.xaml` | Liquid Glass | – | ✓ | – | Server redaktə modalı. | P3 |
| 45 | NewEmployeeWindow | `Views/Users/NewEmployeeWindow.xaml` | Liquid Glass | – | ✓ | – | Yeni işçi əlavə modalı. | P3 |
| 46 | WebhookRegisterWindow | `Views/Webhooks/WebhookRegisterWindow.xaml` | Liquid Glass | – | ✓ | – | Webhook qeydiyyat modalı. | P4 |
| 47 | FlagGridWindow | `Views/Positions/FlagGridWindow.xaml` | Liquid Glass | – | ✓ | – | İcazə flag matrisi modalı. | P4 |
| 48 | SplashWindow | `Views/Shared/SplashWindow.xaml` | Liquid Glass | – | ✓ | – | Başlanğıc splash — brend + glass panel. | P1 |
| 49 | LoadingOverlay | `Views/Shared/LoadingOverlay.xaml` | Liquid Glass | – | ✓ | – | Overlay spinner — glass panel. | P1 |
| 50 | HelpPopupWindow | `Views/Shared/HelpPopupWindow.xaml` | Liquid Glass | – | ✓ | – | Yardım pop-up modal. | P3 |
| 51 | ReasonInputWindow | `Views/Shared/ReasonInputWindow.xaml` | Liquid Glass | – | ✓ | – | Səbəb daxil et modalı (override/audit). | P2 |
| 52 | EmptyState | `Views/Shared/EmptyState.xaml` | Neutral | – | – | – | Kiçik atomic control — parent view stilini miras alır. | P3 |
| 53 | ComingSoonView | `Views/Placeholder/ComingSoonView.xaml` | Liquid Glass | – | ✓ | – | Placeholder view — brend fon + glass mesaj kartı. | P4 |
| 54 | AvatarControl | `Views/Shared/AvatarControl.xaml` | Neutral | – | – | – | Atomic control — inisial/şəkil avatar. | P3 |
| 55 | HelpButton | `Views/Shared/HelpButton.xaml` | Neutral | – | – | – | Atomic button control — token-lardan gəlir. | P3 |
| 56 | ThemeToggleButton | `Views/Shared/ThemeToggleButton.xaml` | Neutral | – | – | – | Atomic toggle button — StatusBar-a əlavə olunacaq. | P3 |

---

## 3. Dil-üzrə qruplaşdırma

### 3.1 BENTO GRID (8 view — dashboard / kart mozaikası)
- **AdminDashboardView** — CEO/Admin KPI mozaikası; rol filtrinə görə kart görünür.
- **MultiStoreBenchmarkView** — mağazalararası benchmark; Hero+Medium kart qarışığı.
- **VendorTelemetryDashboardView** — vendor telemetriya KPI-ları.
- **DashboardBuilderView** — user-drag Bento canvas; kart əlavə/sil.
- **AnalyticsView** — chart + KPI kombinasiyası.
- **EmployeeProfileView** — profil, KPI, qrafik kart mozaikası.
- **KioskMainView** (Bento tile hissəsi) — 5 vəziyyət tile-ları BentoGrid içində.
- **RootControlCenterView** (Bento status hissəsi) — sistem sağlamlıq kartları.

### 3.2 LIQUID GLASS (16 view — modal / dialog / overlay / splash / wizard)
- **LoginView** — brend fon + glass PIN panel.
- **SplashWindow** — başlanğıc glass panel.
- **LoadingOverlay** — parent üzərində glass overlay.
- **RecoveryView** — Ctrl+Shift+K bərpa; glass panel.
- **ComingSoonView** — placeholder glass kart.
- **HelpPopupWindow** — kiçik yardım pop-up.
- **ReasonInputWindow** — audit/override səbəb modalı.
- **NewEmployeeWindow** — modal form.
- **ErpServerEditWindow** — modal edit form.
- **WebhookRegisterWindow** — modal qeydiyyat.
- **FlagGridWindow** — icazə flag modal matrisi.
- **DbSwitchView** — kritik DB switch təsdiqi (dual-control).
- **KillSwitchOrderWizardWindow** — kill-switch wizard.
- **MasterLicensePanelHostWindow** — master host shell.
- **FirstRunSetupWizard** — onboarding çox-addım wizard.
- **PluginInstallWizard** — plugin install wizard.
- **KioskMainView** (chat float hissəsi) — GlassFloat chat widget.

### 3.3 HAULIX LOJISTIK (30 view — operativ iş ekranları)
- **MainWindow** — Header + Sidebar + StatusBar shell (bütün Haulix/Bento view-lərin çərçivəsi).
- **EmployeesListView, UserManagementView, PositionManagementView, EmployeeDocumentsView** — HR siyahıları + status badge.
- **FinesReviewView, FineManagementView** — cərimə queue və idarəetmə.
- **SalesReviewQueueView** — return/sales queue.
- **SyncConflictsView** — konflikt siyahısı + diff.
- **CampaignPeriodsView** — kampaniya cədvəli.
- **OvertimeTrackingView, StaffingPatternView** — vaxt/shift matrisləri.
- **AuditLogViewerView** — virtualized log DataGrid.
- **DocumentComplianceView, SupportInboxView, CatalogManagementView** — status-heavy siyahılar.
- **CameraPickerView** — canlı preview solid saxla; ətraf Haulix.
- **BackupAccessView, ErpConnectionView, WebhookRegistryView, PluginManagementView** — konfiqurasiya cədvəlləri.
- **TenantSubscriptionListView, UpdateBroadcastView, PosThresholdView, ExecutiveDigestConfigView** — master/admin cədvəllər.
- **DeveloperConsoleView** — log/REPL; solid vacib (yenilənir).
- **TenantBrandingView, TelegramConfigView** — konfiqurasiya formaları.
- **RootControlCenterView** (audit/tenant cədvəl hissəsi).

### 3.4 HIBRID / MIX
| View | Kompozisiya | Qayda |
|---|---|---|
| **KioskMainView** | BentoGrid tile + GlassFloat chat + **solid** live clock | Saat MUTLƏQ glass panelin xaricində, solid; chat GlassFloat sağ-alt küncdə; sidebar YOX. |
| **MainWindow** | Haulix AppHeader+AppSidebar+AppStatusBar shell + ContentPresenter | Shell Haulix; içindəki view öz stilini tətbiq edir. |
| **RootControlCenterView** | Bento status kartları (üst) + Haulix audit cədvəli (alt) | Kartlar 2x2 Bento; cədvəl VirtualizingStackPanel. |
| **CameraPickerView** | Haulix siyahı + **solid** canlı kamera preview | Preview blur DAIMA qadağan — real-vaxt qavrayışı pozulur. |
| **AuditLogViewerView** | Haulix + virtualized DataGrid | Sətrlər glass içində DEYIL — virtualization + blur jank verir. |
| **DashboardBuilderView** | Bento canvas + Liquid Glass add-card pop-up | Canvas Bento; pop-up GlassModal. |

**Ümumi tərkib:** 8 Bento + 16 Liquid Glass + 30 Haulix + 6 hibrid (əsas stil sütununda sayılıb).
4 view (EmptyState, AvatarControl, HelpButton, ThemeToggleButton) neytraldır —
parent kontekstindən token miras alır.

---

## 4. Faza 9 apply-plan (4 paralel qrup + optional buffer)

Hər qrup ~10-14 view, cross-file konflikt YOX (fərqli qovluqlar). Qruplar
sinxron-paralel işləyə bilər; hər agent öz ownership qovluğundan kənara çıxmır.

### Group A — Dashboard / Analytics / Admin / Master — 12 view
**Owner:** `apply-agent-dashboard`
Bento-ağırlıqlı; MainWindow shell + KioskMain hibridi burada.

1. `MainWindow.xaml` — Haulix shell (AppHeader+AppSidebar+AppStatusBar) — **P1, BLOCKER**
2. `Admin/AdminDashboardView.xaml` — Bento — P1
3. `Kiosk/KioskMainView.xaml` — Hibrid (Bento+GlassFloat+solid clock) — P1
4. `Analytics/AnalyticsView.xaml` — Bento — P2
5. `Benchmarks/MultiStoreBenchmarkView.xaml` — Bento — P2
6. `Dashboard/DashboardBuilderView.xaml` — Bento+Glass pop-up — P3
7. `Profile/EmployeeProfileView.xaml` — Bento — P2
8. `RootControl/RootControlCenterView.xaml` — Hibrid — P4
9. `Master/VendorTelemetryDashboardView.xaml` — Bento — P4
10. `Master/TenantSubscriptionListView.xaml` — Haulix — P4
11. `Master/UpdateBroadcastView.xaml` — Haulix — P4
12. `Master/MasterLicensePanelHostWindow.xaml` — Liquid Glass — P4

### Group B — HR / Employees / Fines / Sales / Attendance — 13 view
**Owner:** `apply-agent-hr-fines`
Haulix-ağırlıqlı; ən çox ziyarət olunan operativ ekranlar.

1. `Employees/EmployeesListView.xaml` — Haulix — P2
2. `Users/UserManagementView.xaml` — Haulix — P2
3. `Users/NewEmployeeWindow.xaml` — Liquid Glass — P3
4. `Positions/PositionManagementView.xaml` — Haulix — P3
5. `Positions/FlagGridWindow.xaml` — Liquid Glass — P4
6. `Fines/FinesReviewView.xaml` — Haulix — P2
7. `Fines/FineManagementView.xaml` — Haulix — P2
8. `SalesReview/SalesReviewQueueView.xaml` — Haulix — P2
9. `Overtime/OvertimeTrackingView.xaml` — Haulix — P2
10. `Staffing/StaffingPatternView.xaml` — Haulix — P2
11. `Documents/EmployeeDocumentsView.xaml` — Haulix — P3
12. `Compliance/DocumentComplianceView.xaml` — Haulix — P3
13. `Campaigns/CampaignPeriodsView.xaml` — Haulix — P3

### Group C — Auth / Login / Onboarding / Shared modals — 11 view
**Owner:** `apply-agent-auth-shared`
Liquid Glass-ağırlıqlı; startup axını + shared komponentlər.

1. `Login/LoginView.xaml` — Liquid Glass — P1
2. `Shared/SplashWindow.xaml` — Liquid Glass — P1
3. `Shared/LoadingOverlay.xaml` — Liquid Glass — P1
4. `Onboarding/FirstRunSetupWizard.xaml` — Liquid Glass — P1
5. `Recovery/RecoveryView.xaml` — Liquid Glass — P4
6. `Shared/ReasonInputWindow.xaml` — Liquid Glass — P2
7. `Shared/HelpPopupWindow.xaml` — Liquid Glass — P3
8. `Shared/HelpButton.xaml` — Neutral (token audit) — P3
9. `Shared/AvatarControl.xaml` — Neutral (token audit) — P3
10. `Shared/EmptyState.xaml` — Neutral (token audit) — P3
11. `Shared/ThemeToggleButton.xaml` — Neutral (StatusBar-a integrasiya) — P3

### Group D — Config / Sync / Audit / Camera / Erp / Plugins — 14 view
**Owner:** `apply-agent-config-audit`
Haulix + kritik Liquid Glass wizard-lar; low-frequency amma admin üçün vacib.

1. `SyncConflicts/SyncConflictsView.xaml` — Haulix — P2
2. `Audit/AuditLogViewerView.xaml` — Haulix (virtualized) — P3
3. `Support/SupportInboxView.xaml` — Haulix — P3
4. `Catalog/CatalogManagementView.xaml` — Haulix — P3
5. `Backup/BackupAccessView.xaml` — Haulix — P3
6. `Camera/CameraPickerView.xaml` — Haulix (preview solid) — P3
7. `Erp/ErpConnectionView.xaml` — Haulix — P3
8. `Erp/ErpServerEditWindow.xaml` — Liquid Glass — P3
9. `Webhooks/WebhookRegistryView.xaml` — Haulix — P4
10. `Webhooks/WebhookRegisterWindow.xaml` — Liquid Glass — P4
11. `Plugins/PluginManagementView.xaml` — Haulix — P4
12. `Plugins/PluginInstallWizard.xaml` — Liquid Glass — P4
13. `PosThresholds/PosThresholdView.xaml` — Haulix — P3
14. `Digest/ExecutiveDigestConfigView.xaml` — Haulix — P4

### Group E — Root / DevOps / Branding / Master edge (optional buffer) — 6 view
**Owner:** `apply-agent-root-devops`

1. `DbSwitch/DbSwitchView.xaml` — Liquid Glass (dual-control) — P4
2. `Developer/DeveloperConsoleView.xaml` — Haulix solid — P4
3. `Branding/TenantBrandingView.xaml` — Haulix — P4
4. `Telegram/TelegramConfigView.xaml` — Haulix — P4
5. `Master/KillSwitchOrderWizardWindow.xaml` — Liquid Glass — P4
6. `Placeholder/ComingSoonView.xaml` — Liquid Glass — P4

**Ardıcıllıq:** Group A-nın `MainWindow.xaml` **BLOCKER**-dir — shell tokenləri
(Header/Sidebar/StatusBar) hazır olmayınca B/C/D content view-ları düzgün render
olmaz. Group A MainWindow işə salınandan sonra B/C/D/E paralel gedə bilər.

**Prioritet dalğaları:**
- **Wave 1 (P1):** MainWindow, LoginView, SplashWindow, LoadingOverlay,
  AdminDashboardView, KioskMainView, FirstRunSetupWizard — startup + kiosk + admin.
- **Wave 2 (P2):** HR/Fine/Sales/Overtime/Staffing + MultiStoreBenchmark +
  Analytics + EmployeeProfile + ReasonInputWindow.
- **Wave 3 (P3):** qalan siyahılar + shared atomic control-lar + camera + document.
- **Wave 4 (P4):** master/root/vendor/plugin/devops rare-visit ekranlar.

---

## 5. Komponent kitabxanası — apply-agent istifadə cədvəli

Aşağıdakı komponentlər `bento-controls`, `liquid-glass-controls`,
`haulix-shell-controls` agent-ləri tərəfindən paralel yaradılır; apply-agent-lər
onları **hazır sayır** və birbaşa istinad edir.

### 5.1 `src/KompasOS.UI/Controls/BentoGrid/`

| Control | İstifadə | Nə vaxt |
|---|---|---|
| `BentoGrid` | Custom Panel (row/column span) | Bento view root konteyneri |
| `BentoCard` | ContentControl + CardSize enum | Hər dashboard kart |
| `CardSize` enum | Micro(1x1), Small(1x1), Medium(2x1), Wide(3x1), Large(2x2), Hero(3x2) | BentoCard Size property |
| `BentoAnimations` | Staggered load (50ms) | Dashboard açılışında |

### 5.2 `src/KompasOS.UI/Controls/LiquidGlass/`

| Control | İstifadə | Nə vaxt |
|---|---|---|
| `GlassModal` | Blur + translucent modal | LoginView, wizard-lar, edit form-lar |
| `GlassPanel` | Yarı-şəffaf panel | Splash, RecoveryView, ComingSoon |
| `GlassToast` | 3sn, sağ-alt bildiriş | Toast service üçün |
| `GlassFloat` | Üzmə widget | Kiosk chat sağ-alt küncdə |

**Qaydalar:**
- Canlı saat, DataGrid virtual sətrləri, canlı kamera preview GlassPanel içində OLMASIN.
- PerformanceMonitor FPS < 45 aşkarlarsa avtomatik solid rəngə keçir.

### 5.3 `src/KompasOS.UI/Controls/HaulixShell/`

| Control | İstifadə | Nə vaxt |
|---|---|---|
| `AppHeader` (56px) | logo + axtarış + bildiriş + avatar | MainWindow-un üst zolağı |
| `AppSidebar` (240px<->64px, 200ms CubicEaseInOut) | rol-əsaslı nav | MainWindow-un sol zolağı; **Kiosk-da YOX** |
| `AppStatusBar` (32px) | server saatı + tenant + DB statusu | MainWindow-un alt zolağı |
| `StatusBadge` | rəng-kodlu vəziyyət | siyahı/cədvəl sütunlarında |
| `TrendBadge` | yuxarı/aşağı ox + faiz | dashboard KPI kartlarında |
| `CountBadge` | rəqəm badge | bildiriş sayı, inbox |

### 5.4 Mövcud tema resursları (import obyektli)

- `Themes/KompasButtons.xaml` — Primary/Secondary/Tertiary/Ghost button style-ları
- `Themes/KompasColors.Light.xaml`, `KompasColors.Dark.xaml` — rəng token-ları (Glass token-ları burada)
- `Themes/KompasSpacing.xaml` — 4/8/12/16/24/32 spacing token-ları
- `Themes/KompasEffects.xaml` — kölgə, blur, glow effektləri
- `Themes/KompasAnimations.xaml` — 100/150/200ms easing storyboard-ları

**Apply-agent-lərin lokal qanunu:**

1. **Yalnız DynamicResource token istifadə et** — hardcoded rəng/spacing YOX.
2. **Font.Sans + FontSize token-ları** — TextBlock FontFamily StaticResource.
3. **VirtualizingPanel.IsVirtualizing=True** — bütün DataGrid/ListView-lərdə.
4. **Kiosk KioskClockText GlassPanel-in içinə salınmasın** — solid rəng, ayrı Border.
5. **Canlı kamera preview GlassPanel-in içinə salınmasın** — solid Border + Image.
6. **Animasiya:** ekran keçidi 180ms Fade+Slide, kart hover 150ms shadow+translateY(-2px),
   düymə hover 100ms scale(1.02), Bento kart yükləmə 50ms staggered.

---

## 6. Xülasə (report-back)

- **Enumerated view:** 56 XAML file (Glob src/KompasOS.UI/Views/**/*.xaml).
- **Per-style count (əsas stil):**
  - Bento Grid: **8**
  - Liquid Glass: **16**
  - Haulix Lojistik: **30** (MainWindow shell daxil)
  - Neutral atomic: **4** (EmptyState, AvatarControl, HelpButton, ThemeToggleButton)
  - Hibrid (birdən çox stil): **6** view (əsas stil sütununda sayılıb)
- **Faza 9 partition (4 əsas + 1 optional buffer):**
  - Group A (Dashboard/Admin/Master): 12 view — apply-agent-dashboard
  - Group B (HR/Fines/Employees): 13 view — apply-agent-hr-fines
  - Group C (Auth/Login/Shared): 11 view — apply-agent-auth-shared
  - Group D (Config/Sync/Audit/Camera): 14 view — apply-agent-config-audit
  - Group E (Root/DevOps/edge): 6 view — apply-agent-root-devops (optional)
- **Blocker:** MainWindow.xaml Haulix shell — hazır olmayınca B/C/D content
  view-ları düzgün render olmaz. Group A-nın ilk tapşırığıdır.
- **Kritik qeyd:** Kiosk KioskClockText, CameraPickerView canlı preview, virtualized
  DataGrid sətrləri MUTLƏQ solid saxlanılmalıdır — real-vaxt qavrayışı / performans üçün.
