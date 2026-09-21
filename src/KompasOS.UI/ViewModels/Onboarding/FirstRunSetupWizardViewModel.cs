using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KompasOS.Core.Application.Onboarding;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Onboarding;
using Microsoft.Extensions.Logging;

using KompasOS.UI.Services;

namespace KompasOS.UI.ViewModels.Onboarding;

/// <summary>
/// SPEC bölmə 7 — İlk quraşdırma sihirbazı (4 addım).
/// <para>
/// Ekran YALNIZ <see cref="FirstRunSetupUseCase.IsRequiredAsync"/> true olduqda göstərilir
/// (tenant boşdur — heç bir Executive yoxdur). Bu ekranda səlahiyyət yoxlaması OLA BİLMƏZ —
/// aktor yoxdur.
/// </para>
/// </summary>
public partial class FirstRunSetupWizardViewModel : ObservableObject
{
    private readonly FirstRunSetupUseCase _useCase;
    private readonly ICurrentActorContext _actor;
    private readonly KompasOS.Core.Interfaces.IConfigManager _config;
    private readonly ILogger<FirstRunSetupWizardViewModel> _log;

    private Guid? _scopeTenantIdOverride;

    /// <summary>
    /// Bu ekranin sorgularinin getdiyi tenant.
    ///
    /// <para>
    /// <b>BUG FIX &#8212; evvel sabit <c>Guid.Empty</c> idi</b> ve bu ekranda
    /// <c>ICurrentActorContext</c> umumiyyetle inject edilmirdi, yeni tenant-i
    /// oyrenmeyin HEC BIR yolu yox idi. Netice: sorgu bos GUID-li &#171;sirkete&#187; gedirdi
    /// ve ekran hemise bos gorunurdu &#8212; xeta kimi yox, &#171;melumat yoxdur&#187; kimi.
    /// </para>
    /// <para>
    /// Setter yalniz test/debug ucun saxlanilib.
    /// </para>
    /// </summary>
    public Guid ScopeTenantId
    {
        get => _scopeTenantIdOverride ?? _actor.ActingScope.TenantId;
        set => _scopeTenantIdOverride = value;
    }

    /// <summary>
    /// Sihirbazın YAZACAĞI tenant kimliyini müəyyən edir və <see cref="ScopeTenantId"/>-ni
    /// kilidləyir.
    ///
    /// <para>
    /// <b>BUG FIX — əvvəl dəyər <c>_actor.ActingScope.TenantId</c>-dən gəlirdi.</b> Sihirbaz
    /// login-dən ƏVVƏL açılır (route <c>onboarding</c> pre-auth-dır), aktor isə hələ yoxdur —
    /// yəni oxunan dəyər <c>CurrentActorContext</c>-in dev defoltu, TƏSADÜFİ
    /// <c>Guid.NewGuid()</c> idi. Nəticə: CEO təsadüfi tenant altına yazılırdı,
    /// <c>Argon2PasswordAuthenticator</c> isə config-dəki tenant ilə axtarır — həmin CEO
    /// «İstifadəçi adı və ya parol yanlışdır» alırdı. Növbəti açılışda GUID yenidən dəyişir,
    /// sihirbaz təkrar açılır, DB-də isə hər cəhddən bir zibil tenant/mağaza sətri qalır.
    /// </para>
    /// <para>
    /// İndi mənbə HƏQİQİ olandır — <c>kompasos.config</c>. Config-də <c>TenantId</c> varsa
    /// (adi hal: <c>--onboard-config</c> onu yazıb) o işlədilir. Yoxdursa sihirbaz YENİ
    /// kimlik qurur və <see cref="CompleteAsync"/> UĞURLU olan kimi onu config-ə yazır —
    /// yəni kimlik yalnız real quraşdırma baş verəndə sabitlənir.
    /// </para>
    /// </summary>
    private async Task<Guid> ResolveTenantIdAsync()
    {
        if (_scopeTenantIdOverride is Guid overridden) return overridden;

        Guid? fromConfig = null;
        try
        {
            fromConfig = (await _config.LoadAsync().ConfigureAwait(true))?.TenantId;
        }
        catch (Exception ex)
        {
            // Config oxunmursa sihirbaz DAYANMIR — yeni kimlik qurulur və sonda yazılmağa
            // çalışılır. Səbəb loglanır, çünki yazı da uğursuz olacaqsa istifadəçi bunu
            // tamamlama mesajında görməlidir.
            _log.LogWarning(ex, "SETUP_CONFIG_READ_FAILED — tenant kimliyi config-dən oxunmadı.");
        }

        var resolved = fromConfig is Guid t && t != Guid.Empty ? t : Guid.NewGuid();
        _scopeTenantIdOverride = resolved;
        _tenantCameFromConfig = fromConfig is Guid c && c != Guid.Empty;
        _log.LogInformation(
            "SETUP_TENANT_RESOLVED tenant={Tenant} mənbə={Source}",
            resolved, _tenantCameFromConfig ? "config" : "yeni");
        return resolved;
    }

    private bool _tenantCameFromConfig;

    public ObservableCollection<StoreDraftRow> Stores { get; } = new();
    public ObservableCollection<InviteDraftRow> Invites { get; } = new();

    // Step 1 — stores
    [ObservableProperty] private string _storeCode = string.Empty;
    [ObservableProperty] private string _storeName = string.Empty;
    [ObservableProperty] private string _storeBrand = string.Empty;
    [ObservableProperty] private string _storeAddress = string.Empty;

    // Step 2 — Executive account (SEC-024: CEO, Root DEYİL)
    [ObservableProperty] private string _executiveFirstName = string.Empty;
    [ObservableProperty] private string _executiveLastName = string.Empty;
    [ObservableProperty] private string _executiveUsername = string.Empty;
    [ObservableProperty] private string _executivePassword = string.Empty;
    [ObservableProperty] private string? _recoveryEmail;

    // Step 3 — invites
    [ObservableProperty] private string _inviteFirstName = string.Empty;
    [ObservableProperty] private string _inviteLastName = string.Empty;
    [ObservableProperty] private string _inviteUsername = string.Empty;
    /// <summary>
    /// Dəvət olunan şəxsin rolu — KANONİK DB kodu (<c>HR_ADMIN</c>, <c>MAGAZA_MENECERI</c>…).
    /// Ekranda kod yox, azərbaycanca ad görünür: <see cref="InviteRoleOptions"/>.
    /// </summary>
    [ObservableProperty] private string _inviteRoleCode =
        RoleCodeParser.ToDbCode(SystemRole.HrAdmin);
    [ObservableProperty] private string _inviteTemporaryPassword = string.Empty;
    [ObservableProperty] private string? _inviteEmail;

    /// <summary>
    /// Dəvət rolu üçün açılan siyahı.
    ///
    /// <para>
    /// <b>Nə sınmışdı:</b> siyahı XAML-də sabit sətir massivi idi və İNGİLİSCƏ ALIAS-lar
    /// yazılmışdı (<c>STORE_MANAGER</c>, <c>SELLER</c>, <c>CAMERA_OPERATOR</c>). Kanonik
    /// kodlar isə azərbaycancadır (<c>MAGAZA_MENECERI</c>, <c>SATICI</c>,
    /// <c>KAMERA_NEZARETCISI</c>) — <see cref="RoleCodeParser"/> alias-ları tanıdığı üçün
    /// dəvət İŞLƏYİRDİ, lakin bazaya kanonik olmayan kod düşürdü. Eyni sürüşmə
    /// <c>009-support-branch-channel.sql</c>-də də olub. İndi siyahı <b>tək mənbədən</b>
    /// qurulur, yəni sürüşmək üçün yer qalmır.
    /// </para>
    ///
    /// <para>
    /// <b>Root və CEO siyahıda yoxdur:</b> Root təchizatçıdır, CEO isə elə bu sehrbazın
    /// ÖZÜNÜN yaratdığı icraçı hesabdır — onu dəvətlə ikinci dəfə yaratmaq mənasızdır.
    /// </para>
    /// </summary>
    public IReadOnlyList<RoleOption> InviteRoleOptions { get; } =
        RoleDisplayName
            .OptionsFor(new[]
            {
                SystemRole.Admin, SystemRole.HrAdmin, SystemRole.StoreManager,
                SystemRole.CameraOperator, SystemRole.Seller,
            })
            .Select(o => new RoleOption(RoleCodeParser.ToDbCode(o.Role), o.Label))
            .ToList();

    // Step 4 — provisioning
    [ObservableProperty] private bool _provisionTenant = true;
    [ObservableProperty] private int _recommendedAdminCount = FirstRunSetupUseCase.DefaultRecommendedAdminCount;

    [ObservableProperty] private int _currentStep;
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string? _statusMessage;
    [ObservableProperty] private bool _isRequired = true;
    [ObservableProperty] private bool _isCompleted;
    [ObservableProperty] private string? _completionWarning;

    public int TotalSteps { get; } = 4;

    public bool IsStep0Visible => CurrentStep == 0;
    public bool IsStep1Visible => CurrentStep == 1;
    public bool IsStep2Visible => CurrentStep == 2;
    public bool IsStep3Visible => CurrentStep == 3;

    public string StepTitle => CurrentStep switch
    {
        0 => "1. Mağazalar",
        1 => "2. CEO hesabı",
        2 => "3. Dəvətlər (istəyə bağlı)",
        3 => "4. Təchizat və tamamlama",
        _ => string.Empty,
    };

    private readonly KompasOS.UI.Services.INavigationService? _nav;

    /// <summary>
    /// Login-ə avtomatik keçidi dayandıran səbəb — <c>null</c> = keçid sərbəstdir.
    ///
    /// <para>
    /// <b>Niyə ayrıca sahə, niyə <see cref="CompletionWarning"/>-a baxılmır:</b> həmin
    /// xassəyə MƏSLƏHƏT xarakterli mesajlar da düşür (<c>SingleAdminWarning</c> —
    /// «tək admin var»). Ona baxsaq, normal quraşdırma — bir CEO, dəvətsiz — keçidi
    /// bloklayar və sihirbaz yenə dead-end olar. Burada YALNIZ istifadəçini həqiqətən
    /// dayandırmalı olan hal qeyd olunur.
    /// </para>
    /// </summary>
    private string? _navigationBlockedReason;

    public FirstRunSetupWizardViewModel(
        FirstRunSetupUseCase useCase,
        ICurrentActorContext actor,
        KompasOS.Core.Interfaces.IConfigManager config,
        ILogger<FirstRunSetupWizardViewModel> log,
        KompasOS.UI.Services.INavigationService? nav = null)
    {
        _useCase = useCase;
        _actor = actor;
        _config = config;
        _log = log;

        // `null` = naviqasiya edilmir (test qoşquları). Produksiyada DI onu ötürür.
        _nav = nav;
    }

    /// <summary>
    /// Quraşdırma bitəndən sonra Login ekranına keçir.
    ///
    /// <para>
    /// <b>NƏ SINMIŞDI:</b> sihirbaz uğurla bitirdi, <c>IsCompleted = true</c> qoyulurdu —
    /// və HEÇ NƏ olmurdu. <c>IsCompleted</c> XAML-də ümumiyyətlə istifadə olunmur, yəni
    /// ekran dəyişmirdi: istifadəçi «Quraşdırma tamamlandı» yazısını görüb eyni sihirbazda
    /// qalırdı. Nə Login açılırdı, nə də hansısa düymə görünürdü — tək çıxış yolu proqramı
    /// bağlayıb yenidən açmaq idi, bunu isə heç yerdə yazmamışdıq.
    /// </para>
    ///
    /// <para>
    /// Keçid <c>SetupCompletedEvent</c> hadisəsi ilə nəzərdə tutulmuşdu, LAKİN həmin
    /// hadisənin HEÇ BİR dinləyicisi yoxdur — jurnal bunu açıq yazırdı:
    /// <c>DOMAIN_EVENT_NO_HANDLER event=SetupCompletedEvent … sükutla itdi</c>.
    /// Hadisə domendə qalır (başqa modul sonradan qoşula bilər), naviqasiya isə UI-nin
    /// öz işidir və birbaşa burada edilir.
    /// </para>
    ///
    /// <para>
    /// <b>YALNIZ BLOKLAYICI xəbərdarlıq keçidi dayandırır</b> — hər xəbərdarlıq yox.
    /// Bu ayrım əvvəlki cəhddə BURAXILMIŞDI və nəticə qüsurun özü oldu: şərt
    /// <see cref="CompletionWarning"/>-a baxırdı, ora isə <c>SingleAdminWarning</c>
    /// («tək admin var, ən azı iki tövsiyə olunur») da düşür. Yəni NORMAL quraşdırmada —
    /// bir CEO, dəvətsiz — məsləhət xarakterli mesaj keçidi bloklayırdı və sihirbaz yenə
    /// dead-end olurdu.
    /// </para>
    ///
    /// <para>
    /// Bloklayıcı sayılan YEGANƏ hal: şirkət kimliyi config-ə yazıla bilmədi
    /// (<see cref="_navigationBlockedReason"/>). O mesaj birbaşa deyir ki, yaradılan
    /// hesabla giriş MÜMKÜN OLMAYACAQ — avtomatik keçid onu ekrandan silib istifadəçini
    /// səbəbi bilinməyən login xətası ilə baş-başa qoyardı.
    /// </para>
    /// </summary>
    private void GoToLoginIfClean()
    {
        if (_nav is null) return;
        if (_navigationBlockedReason is not null) return;

        try
        {
            _nav.NavigateTo("login");
        }
        catch (Exception ex)
        {
            // Keçid alınmasa istifadəçi ən azı NƏ edəcəyini bilsin — sükutla eyni
            // ekranda qalmaq məhz düzəltdiyimiz qüsurdur.
            _log.LogWarning(ex, "SETUP_NAV_TO_LOGIN_FAILED");
            StatusMessage = "Quraşdırma tamamlandı. Giriş ekranı açılmadı — "
                          + "proqramı bağlayıb yenidən açın.";
        }
    }

    partial void OnCurrentStepChanged(int value)
    {
        OnPropertyChanged(nameof(IsStep0Visible));
        OnPropertyChanged(nameof(IsStep1Visible));
        OnPropertyChanged(nameof(IsStep2Visible));
        OnPropertyChanged(nameof(IsStep3Visible));
        OnPropertyChanged(nameof(StepTitle));
    }

    public async Task LoadAsync()
    {
        try
        {
            IsBusy = true;
            IsRequired = await _useCase.IsRequiredAsync(ScopeTenantId);
            if (!IsRequired)
            {
                StatusMessage = "Sistem artıq qurulub — sihirbaz lazım deyil.";
                IsCompleted = true;
            }
            else
            {
                StatusMessage = "Yeni tenant. Zəhmət olmasa 4 addımı tamamlayın.";
            }
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Onboard vəziyyəti alınmadı");
            StatusMessage = UserFacingError.Describe(ex);
        }
        finally { IsBusy = false; }
    }

    [RelayCommand]
    private void AddStore()
    {
        if (string.IsNullOrWhiteSpace(StoreCode) ||
            string.IsNullOrWhiteSpace(StoreName) ||
            string.IsNullOrWhiteSpace(StoreBrand))
        {
            StatusMessage = "Mağaza kodu, adı və brendi boş ola bilməz.";
            return;
        }
        Stores.Add(new StoreDraftRow(StoreCode.Trim(), StoreName.Trim(), StoreBrand.Trim(),
            (StoreAddress ?? string.Empty).Trim()));
        StoreCode = StoreName = StoreBrand = StoreAddress = string.Empty;
        StatusMessage = $"{Stores.Count} mağaza əlavə edildi.";
    }

    [RelayCommand]
    private void RemoveStore(StoreDraftRow row)
    {
        if (row is null) return;
        Stores.Remove(row);
    }

    [RelayCommand]
    private void AddInvite()
    {
        if (string.IsNullOrWhiteSpace(InviteFirstName) ||
            string.IsNullOrWhiteSpace(InviteLastName) ||
            string.IsNullOrWhiteSpace(InviteUsername) ||
            string.IsNullOrWhiteSpace(InviteRoleCode) ||
            string.IsNullOrWhiteSpace(InviteTemporaryPassword))
        {
            StatusMessage = "Ad, soyad, istifadəçi adı, rol kodu və müvəqqəti şifrə boş ola bilməz.";
            return;
        }
        Invites.Add(new InviteDraftRow(
            InviteFirstName.Trim(), InviteLastName.Trim(),
            InviteUsername.Trim(), InviteRoleCode.Trim().ToUpperInvariant(),
            InviteTemporaryPassword, string.IsNullOrWhiteSpace(InviteEmail) ? null : InviteEmail!.Trim()));
        InviteFirstName = InviteLastName = InviteUsername = InviteTemporaryPassword = string.Empty;
        InviteEmail = null;
        StatusMessage = $"{Invites.Count} dəvət hazırlandı.";
    }

    [RelayCommand]
    private void RemoveInvite(InviteDraftRow row)
    {
        if (row is null) return;
        Invites.Remove(row);
    }

    [RelayCommand]
    private void GoNext()
    {
        if (CurrentStep == 0 && Stores.Count == 0)
        {
            StatusMessage = "Ən azı bir mağaza əlavə edin.";
            return;
        }
        if (CurrentStep == 1 && !ExecutiveIsFilled())
        {
            StatusMessage = "CEO hesabı üçün ad, soyad, istifadəçi adı və şifrə tələb olunur.";
            return;
        }
        if (CurrentStep < TotalSteps - 1) CurrentStep++;
    }

    [RelayCommand]
    private void GoBack()
    {
        if (CurrentStep > 0) CurrentStep--;
    }

    [RelayCommand]
    private async Task CompleteAsync()
    {
        if (Stores.Count == 0)
        {
            StatusMessage = "Ən azı bir mağaza olmalıdır.";
            CurrentStep = 0;
            return;
        }
        if (!ExecutiveIsFilled())
        {
            StatusMessage = "CEO hesabı hələ doldurulmayıb.";
            CurrentStep = 1;
            return;
        }
        if (ProvisionTenant && string.IsNullOrWhiteSpace(RecoveryEmail))
        {
            StatusMessage = "Öz-hosted tenant üçün bərpa e-poçtu tələb olunur.";
            CurrentStep = 1;
            return;
        }

        try
        {
            IsBusy = true;
            StatusMessage = "Quraşdırma tamamlanır…";
            var executive = new ExecutiveAccountDraft(
                ExecutiveFirstName.Trim(), ExecutiveLastName.Trim(),
                ExecutiveUsername.Trim(), ExecutivePassword,
                string.IsNullOrWhiteSpace(RecoveryEmail) ? null : RecoveryEmail!.Trim());
            var stores = Stores.Select(s => new StoreDraft(s.Code, s.Name, s.Brand, s.Address)).ToList();
            var invites = Invites.Select(i => new InviteDraft(
                i.FirstName, i.LastName, i.Username, i.RoleCode, i.TemporaryPassword,
                StoreId: null, NotificationEmail: i.Email)).ToList();

            // Tenant kimliyi config-dən gəlir (yoxdursa burada qurulur) — bax
            // `ResolveTenantIdAsync`. Aktor kontekstindən OXUNMUR: sihirbaz pre-auth açılır.
            var tenantId = await ResolveTenantIdAsync();

            var result = await _useCase.CompleteAsync(
                tenantId, executive, stores, invites, ProvisionTenant, RecommendedAdminCount);

            switch (result.Outcome)
            {
                case SetupOutcome.Ok:
                    IsCompleted = true;
                    CompletionWarning = result.Checklist?.SingleAdminWarning;
                    StatusMessage = "Quraşdırma tamamlandı — sistem indi hazırdır.";

                    // Kimlik YALNIZ quraşdırma uğurlu olandan sonra sabitlənir. Əks halda
                    // uğursuz cəhd config-i yarımçıq bir tenant-a bağlayardı.
                    // Yazı UĞURSUZ olsa istifadəçi bunu GÖRMƏLİDİR: config-siz yaradılmış
                    // CEO növbəti açılışda login ola bilməz və səbəb tamamilə görünməz qalar.
                    if (!_tenantCameFromConfig)
                    {
                        try
                        {
                            await _config.SaveTenantIdAsync(tenantId).ConfigureAwait(true);
                        }
                        catch (Exception ex)
                        {
                            _log.LogError(ex, "SETUP_TENANT_SAVE_FAILED tenant={Tenant}", tenantId);

                            // BLOKLAYICI: bu hesabla giriş mümkün olmayacaq, ona görə
                            // istifadəçi mesajı OXUMALIDIR — Login-ə keçid edilmir.
                            _navigationBlockedReason = "tenant-config";
                            CompletionWarning =
                                $"DİQQƏT: şirkət kimliyi ({tenantId}) konfiqurasiyaya YAZILA BİLMƏDİ. " +
                                "Bu kimlik `KOMPASOS_ONBOARD_TENANT_ID` ilə `--onboard-config` " +
                                "əmrinə verilməsə, yaradılan hesabla giriş mümkün olmayacaq. " +
                                UserFacingError.Describe(ex, "Səbəb");
                        }
                    }

                    GoToLoginIfClean();
                    break;
                case SetupOutcome.AlreadyCompleted:
                    IsCompleted = true;
                    StatusMessage = "Sistem başqa cihazdan artıq qurulub — bu sihirbaz atlanır.";
                    // Sistem onsuz da qurulub: istifadəçini burada saxlamağın mənası yoxdur,
                    // ona lazım olan Login ekranıdır.
                    GoToLoginIfClean();
                    break;
                case SetupOutcome.NoStores:
                    StatusMessage = "Ən azı bir mağaza tələb olunur.";
                    CurrentStep = 0;
                    break;
                case SetupOutcome.PositionSeedMissing:
                    StatusMessage = "Rol kodu tapılmadı — DB seed tam deyil (dəvətin rol kodunu yoxlayın: CEO, HR_ADMIN, STORE_MANAGER, SELLER).";
                    break;
                case SetupOutcome.ProvisioningPortMissing:
                    StatusMessage = "Öz-hosted tenant portu bağlanmayıb — provisionTenant seçimini söndürün.";
                    break;
                case SetupOutcome.RecoveryEmailRequired:
                    StatusMessage = "Öz-hosted tenant üçün bərpa e-poçtu tələb olunur.";
                    CurrentStep = 1;
                    break;
                case SetupOutcome.UntrustedClock:
                    StatusMessage = "Server saatı etibarsızdır — hazırda quraşdırma tamamlana bilməz.";
                    break;
            }
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Onboard uğursuz oldu");
            StatusMessage = UserFacingError.Describe(ex);
        }
        finally { IsBusy = false; }
    }

    private bool ExecutiveIsFilled() =>
        !string.IsNullOrWhiteSpace(ExecutiveFirstName) &&
        !string.IsNullOrWhiteSpace(ExecutiveLastName) &&
        !string.IsNullOrWhiteSpace(ExecutiveUsername) &&
        !string.IsNullOrWhiteSpace(ExecutivePassword);
}

public sealed record StoreDraftRow(string Code, string Name, string Brand, string Address);

/// <summary>Açılan siyahı sətri: bazaya gedən kanonik kod + ekranda görünən ad.</summary>
public sealed record RoleOption(string Code, string Label)
{
    public override string ToString() => Label;
}

public sealed record InviteDraftRow(
    string FirstName, string LastName, string Username, string RoleCode,
    string TemporaryPassword, string? Email)
{
    /// <summary>
    /// Siyahıda kod yox, azərbaycanca ad göstərilir. `RoleCode` özü QALIR — bazaya gedən
    /// dəyər odur və dəvəti yoxlayan operator lazım gələrsə onu logda görür.
    /// </summary>
    public string RoleLabel => RoleDisplayName.Describe(RoleCode);
}
