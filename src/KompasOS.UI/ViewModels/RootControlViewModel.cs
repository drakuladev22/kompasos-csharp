using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.RootControl;
using KompasOS.Core.Domain.Policies;
using KompasOS.Core.Interfaces;
using KompasOS.UI.Services;
using Microsoft.Extensions.Logging;

namespace KompasOS.UI.ViewModels;

/// <summary>
/// SPEC Faza 6 — Root Control Center. 4 tab, 23 parametr.
/// Hər tab öz <see cref="RootParamCategory"/>-si üçün parametr sətirlərini göstərir.
///
/// <para>
/// <b>ŞİRKƏT (TENANT) SEÇİCİSİ — NİYƏ VAR:</b> <c>kompasos.system_limits</c>-in birincil
/// açarı <c>(tenant_id, limit_key)</c>-dir, yəni HƏR ŞİRKƏTİN öz Root parametrləri var.
/// Vendor bir PC-dən bir neçə şirkətin lisenziyasını idarə edir və vendor Root hesabı
/// konkret şirkətə bağlı DEYİL — <c>ICurrentActorContext.CurrentScope</c> belə halda
/// dev bootstrap-dan gələn TƏSADÜFİ GUID ola bilər. Ona görə bu ekranda scope aktordan
/// YOX, istifadəçinin açıq seçimindən gəlir; seçim yoxdursa yazı bloklanır.
/// </para>
/// </summary>
public partial class RootControlViewModel : ObservableObject
{
    private readonly IRootControlService _service;
    private readonly IRootControlTenantDirectory _tenantDirectory;
    private readonly ICurrentActorContext _actor;
    private readonly ILogger<RootControlViewModel> _log;

    /// <summary>
    /// Yükləmə nəsli. Şirkət sürətlə dəyişdirilsə köhnə (hələ uçan) yükləmə YENİ şirkətin
    /// ekranına köhnə dəyərləri yaza bilərdi — bu, səhv şirkətə yazma riskidir. Nəsil
    /// nömrəsi uyğun gəlmirsə nəticə atılır. Sahə yalnız UI thread-dən oxunur/yazılır.
    /// </summary>
    private int _loadGeneration;

    /// <summary>Vendor-un idarə etdiyi şirkətlər (ComboBox mənbəyi).</summary>
    public ObservableCollection<TenantOptionViewModel> Tenants { get; } = new();

    public ObservableCollection<RootParamRowViewModel> TimeAccess { get; } = new();
    public ObservableCollection<RootParamRowViewModel> Fines { get; } = new();
    public ObservableCollection<RootParamRowViewModel> Face { get; } = new();
    public ObservableCollection<RootParamRowViewModel> System { get; } = new();

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SaveAllCommand))]
    private bool _isBusy;

    [ObservableProperty] private string? _statusMessage;

    /// <summary>Şirkət siyahısı oxuna bilmədikdə göstərilən AÇIQ səbəb (boş ComboBox-un altında).</summary>
    [ObservableProperty] private string? _tenantLoadError;

    /// <summary>
    /// Şirkət dəyişdirildikdə ləğv edilən saxlanılmamış redaktələr barədə xəbərdarlıq.
    /// <para>
    /// <b>Niyə ayrıca property, <see cref="StatusMessage"/>-in içində deyil:</b> status
    /// dərhal sonra gələn «… yükləndi» mesajı ilə üzərinə yazılır və istifadəçi
    /// dəyişikliklərini itirdiyini HEÇ VAXT görməzdi. Bu sətir növbəti şirkət
    /// dəyişikliyinədək ekranda qalır.
    /// </para>
    /// </summary>
    [ObservableProperty] private string? _discardedEditsNotice;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SaveAllCommand))]
    [NotifyPropertyChangedFor(nameof(HasTenantSelected), nameof(SelectedTenantHeader))]
    private TenantOptionViewModel? _selectedTenant;

    public bool HasTenantSelected => SelectedTenant is not null;

    /// <summary>
    /// Ekranın yuxarısında görünən «hansı şirkəti redaktə edirəm» mətni. Root səhvən
    /// başqa şirkətin cərimə dərəcəsini dəyişməsin deyə həmişə görünən yerdədir.
    /// </summary>
    public string SelectedTenantHeader => SelectedTenant is null
        ? "Şirkət seçilməyib"
        : $"Redaktə edilir: {SelectedTenant.CompanyName}";

    /// <summary>
    /// Şirkət seçimi dəyişəndə başlayan YENİDƏN-YÜKLƏMƏ tapşırığı. Seçim dəyişikliyi
    /// property setter-indən gəldiyi üçün ora <c>await</c> qoymaq mümkün deyil; tapşırıq
    /// burada saxlanılır ki, <see cref="LoadAsync"/> və testlər onu gözləyə bilsin
    /// («fire-and-forget» — amma izlənilən).
    /// </summary>
    public Task PendingReload { get; private set; } = Task.CompletedTask;

    /// <summary>
    /// Təsdiq dialoqu (mətn, başlıq) → istifadəçi «Bəli» dedimi.
    /// <para>
    /// <b>Niyə seam:</b> <see cref="MessageBox"/> UI-siz mühitdə (unit test) modal pəncərə
    /// açıb prosesi dondurur. Defolt davranış dəyişmir — yalnız testdə əvəz olunur.
    /// </para>
    /// </summary>
    public Func<string, string, bool> ConfirmDialog { get; set; } = (text, caption) =>
        MessageBox.Show(text, caption, MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No)
            == MessageBoxResult.Yes;

    /// <summary>Xəta dialoqu (mətn, başlıq). Eyni səbəbdən seam-dir.</summary>
    public Action<string, string> ErrorDialog { get; set; } = (text, caption) =>
        MessageBox.Show(text, caption, MessageBoxButton.OK, MessageBoxImage.Error);

    // TƏHLÜKƏSİZLİK FIX: əvvəl burada `ActorRole = SystemRole.Root` və
    // `ActorId = Guid.NewGuid()` placeholder-ləri vardı və HEÇ VAXT real login-dən
    // doldurulmurdu. Nəticə: (a) SaveAllAsync-dəki Root yoxlaması həmişə keçirdi,
    // (b) audit-ə hər açılışda TƏSADÜFİ GUID + role=ROOT yazılırdı — yəni audit
    // qeydi var idi, amma YALAN idi (CLAUDE.md: "hər manual override immutable
    // audit log-a yazılır" pozuntusu). İndi hər ikisi `_actor`-dan oxunur.
    public SystemRole ActorRole => _actor.ActorRole;
    public Guid ActorId => _actor.ActorId;

    public RootControlViewModel(IRootControlService service,
                                IRootControlTenantDirectory tenantDirectory,
                                ICurrentActorContext actor,
                                ILogger<RootControlViewModel> log)
    {
        _service = service;
        _tenantDirectory = tenantDirectory;
        _actor = actor;
        _log = log;
        Populate();
    }

    private void Populate()
    {
        Fill(TimeAccess, RootParamCategory.TimeAndAccess);
        Fill(Fines, RootParamCategory.Fines);
        Fill(Face, RootParamCategory.FaceRecognition);
        Fill(System, RootParamCategory.SystemAndLicense);
    }

    private void Fill(ObservableCollection<RootParamRowViewModel> dest, RootParamCategory cat)
    {
        dest.Clear();
        foreach (var d in RootControlCatalog.ByCategory(cat))
            dest.Add(new RootParamRowViewModel(d));
    }

    /// <summary>
    /// Ekran açılanda: əvvəl şirkət siyahısı, sonra (seçim varsa) həmin şirkətin dəyərləri.
    /// </summary>
    public async Task LoadAsync()
    {
        await LoadTenantsAsync().ConfigureAwait(true);
        // Tək şirkət avtomatik seçildisə, seçim hadisəsi artıq yükləməni başladıb —
        // ikinci dəfə oxumuruq, sadəcə gözləyirik.
        await PendingReload.ConfigureAwait(true);
    }

    // ─────────────────────────── şirkət siyahısı ───────────────────────────

    /// <summary>
    /// Şirkət siyahısını oxuyur. Tək şirkət varsa avtomatik seçilir (adi hal — əlavə
    /// klik lazım deyil). Siyahı boşdursa və ya oxuna bilmirsə səbəb AÇIQ yazılır;
    /// sükutla boş ComboBox qalmır.
    /// </summary>
    [RelayCommand]
    public async Task LoadTenantsAsync()
    {
        // Seçim siyahı yenidən qurulanda itməsin (ComboBox ItemsSource təmizlənəndə
        // SelectedItem-i null edir) — ID-yə görə bərpa edirik.
        var previouslySelectedId = SelectedTenant?.TenantId;

        try
        {
            IsBusy = true;
            TenantLoadError = null;
            StatusMessage = "Şirkət siyahısı oxunur…";

            var rows = await _tenantDirectory.ListAsync().ConfigureAwait(true);

            Tenants.Clear();
            foreach (var (tenantId, companyName, status) in rows)
                Tenants.Add(new TenantOptionViewModel(tenantId, companyName, status));

            if (Tenants.Count == 0)
            {
                TenantLoadError =
                    "Heç bir şirkət tapılmadı — `kompasos.tenants` cədvəli boşdur. " +
                    "Root parametrləri şirkət olmadan dəyişdirilə bilməz.";
                StatusMessage = TenantLoadError;
                return;
            }

            if (previouslySelectedId is Guid keep)
                SelectedTenant = Tenants.FirstOrDefault(t => t.TenantId == keep);

            // Tək şirkət → avtomatik seç. Bu, seçim hadisəsini və dəyər yükləməsini işə salır.
            if (SelectedTenant is null && Tenants.Count == 1)
                SelectedTenant = Tenants[0];

            if (SelectedTenant is null)
                StatusMessage = $"{Tenants.Count} şirkət tapıldı — dəyərləri görmək üçün şirkət seçin.";
        }
        catch (InvalidOperationException ex)
        {
            // Portun AÇIQ diaqnozu (DSN yoxdur, cədvəl yoxdur, RLS icazəsi yoxdur) —
            // mətn istifadəçi üçün yazılıb, generik «Xəta» ilə əvəz etmirik.
            _log.LogWarning(ex, "Root Control şirkət siyahısı oxunmadı");
            Tenants.Clear();
            TenantLoadError = ex.Message;
            StatusMessage = ex.Message;
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "Root Control şirkət siyahısı — gözlənilməz xəta");
            Tenants.Clear();
            TenantLoadError = $"Şirkət siyahısı oxuna bilmədi: {ex.Message}";
            StatusMessage = TenantLoadError;
        }
        finally
        {
            // Avtoseçim dəyər yükləməsini başladıbsa spinner sönməsin — hələ oxunur.
            if (PendingReload.IsCompleted) IsBusy = false;
        }
    }

    partial void OnSelectedTenantChanged(TenantOptionViewModel? value)
    {
        // KRİTİK: köhnə şirkətin dəyərləri ekranda BİR AN BELƏ qalmamalıdır — istifadəçi
        // onları yeni şirkətin dəyəri sanıb «yadda saxla» basa bilər. Sıfırlama
        // sinxrondur (yükləmə await-dən əvvəl).
        var discardedEdits = ResetRowsToDefaults();
        DiscardedEditsNotice = discardedEdits > 0
            ? $"Diqqət: şirkət dəyişdirildi — {discardedEdits} saxlanılmamış dəyişiklik ləğv edildi."
            : null;

        if (value is null)
        {
            StatusMessage = "Şirkət seçilməyib — dəyərlər göstərilmir.";
            return;
        }

        StatusMessage = $"«{value.CompanyName}» yüklənir…";

        PendingReload = LoadValuesAsync(value, ++_loadGeneration);
    }

    /// <summary>
    /// Bütün sətirləri kataloq defoltuna qaytarır. Geriyə: neçə saxlanılmamış dəyişikliyin
    /// ləğv edildiyi (istifadəçiyə deyilir, sükutla atılmır).
    /// </summary>
    private int ResetRowsToDefaults()
    {
        var discarded = 0;
        foreach (var row in AllRows())
        {
            if (row.IsDirty) discarded++;
            row.CurrentValue = row.Descriptor.DefaultRaw;
            row.PendingValue = row.Descriptor.DefaultRaw;
            row.IsDirty = false;
        }
        return discarded;
    }

    /// <summary>
    /// Seçilmiş şirkətin parametrlərini oxuyur. Fire-and-forget çağırıldığı üçün BÜTÜN
    /// istisnalar burada tutulur — tutulmamış istisna arxa planda tətbiqi sındırardı.
    /// </summary>
    private async Task LoadValuesAsync(TenantOptionViewModel tenant, int generation)
    {
        try
        {
            IsBusy = true;
            foreach (var row in AllRows())
            {
                // ConfigureAwait(true) — UI thread-də qalmaq lazım, çünki ObservableProperty
                // dəyişikliyi binding update-i tetikləyir (arxa thread-dən yazmaq crash mənbəyidir).
                var v = await _service.GetAsync(tenant.Scope, row.Descriptor.Key).ConfigureAwait(true);

                // Bu yükləmə köhnəlibsə (istifadəçi artıq başqa şirkət seçib) nəticəni ATIRIQ.
                if (generation != _loadGeneration) return;

                row.CurrentValue = v ?? row.Descriptor.DefaultRaw;
                row.PendingValue = row.CurrentValue;
                row.IsDirty = false;
            }

            if (generation != _loadGeneration) return;
            StatusMessage = $"«{tenant.CompanyName}» — {AllRows().Count()} parametr yükləndi.";
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Root Control yükləmə xətası (tenant {Tenant})", tenant.TenantId);
            if (generation == _loadGeneration)
                StatusMessage = $"«{tenant.CompanyName}» dəyərləri oxunmadı: {ex.Message}";
        }
        finally
        {
            if (generation == _loadGeneration) IsBusy = false;
        }
    }

    // ─────────────────────────── yadda saxlama ───────────────────────────

    private bool CanSaveAll() => !IsBusy && SelectedTenant is not null;

    [RelayCommand(CanExecute = nameof(CanSaveAll))]
    private async Task SaveAllAsync()
    {
        // Fail-closed: autentikasiya olunmamış aktor (IsAuthenticated=false halında
        // CurrentActorContext.ActorRole defolt olaraq Root qalır!) buraya düşməməlidir.
        //
        // Y-21: üç şərt BİR atomik surətdən oxunur. Ayrı-ayrı oxunuşlarda çıxış (SignOut)
        // ilə yarışda «IsAuthenticated=true + defolt Root rolu» birləşməsi yarana bilərdi —
        // yəni sistem limitlərini yazan qapı məhz ən pis anda AÇILARDI. Loq sətri də eyni
        // surətdən yazılır ki, rədd səbəbi sonradan izah oluna bilsin.
        var session = _actor.Snapshot;
        if (!session.IsAuthenticated || session.ActorRole != SystemRole.Root || session.ActorId == Guid.Empty)
        {
            StatusMessage = "Yalnız Root dəyişə bilər. (can_manage_system_limits = ROOT_ONLY)";
            _log.LogWarning("ROOT_CONTROL_SAVE_DENIED authenticated={Auth} role={Role} actorId={Id}",
                session.IsAuthenticated, session.ActorRole, session.ActorId);
            return;
        }

        // Şirkət seçilməyibsə yazı BLOKLANIR. Düymə onsuz da deaktivdir (CanSaveAll),
        // amma komanda birbaşa da çağırıla bilər — qapı burada da var (fail-closed).
        var tenant = SelectedTenant;
        if (tenant is null)
        {
            StatusMessage = Tenants.Count == 0
                ? "Yadda saxlanmadı: şirkət seçilməyib — siyahı boşdur. " + (TenantLoadError ?? "")
                : "Yadda saxlanmadı: əvvəlcə şirkət seçin — hər şirkətin öz Root parametrləri var " +
                  "və hansına yazılacağı təxmin edilə bilməz.";
            _log.LogWarning("ROOT_CONTROL_SAVE_DENIED səbəb=tenant_seçilməyib tenantCount={Count}", Tenants.Count);
            return;
        }

        try
        {
            IsBusy = true;
            var dirty = AllRows().Where(r => r.IsDirty).ToList();
            if (dirty.Count == 0)
            {
                StatusMessage = "Dəyişiklik yoxdur.";
                return;
            }

            // Kritik: sistem-səviyyəli parametr dəyişikliyi üçün təsdiq tələb olunur.
            // Təsdiq mətnində ŞİRKƏT ADI var — səhv şirkətə yazmağın son qoruyucusu.
            var preview = string.Join("\n", dirty.Take(6).Select(r => $"  • {r.TitleAz} ({r.Key})"));
            if (dirty.Count > 6) preview += $"\n  …və {dirty.Count - 6} əlavə.";
            var confirmed = ConfirmDialog(
                $"ŞİRKƏT: {tenant.CompanyName}\n\n{dirty.Count} sistem parametrini dəyişdirmək üzrəsiniz:\n\n{preview}\n\nDavam edilsin?",
                "Root parametr dəyişikliyini təsdiqlə");
            if (!confirmed)
            {
                StatusMessage = "Ləğv edildi.";
                return;
            }

            var saved = 0;
            var failed = new List<string>();
            foreach (var row in dirty)
            {
                // Scope AKTORDAN yox, SEÇİMDƏN gəlir: vendor Root hesabının scope-u
                // konkret şirkəti göstərmir (`SetAsync` onu istisna ilə rədd edir).
                if (await _service.SetAsync(tenant.Scope, row.Descriptor.Key,
                                            row.PendingValue ?? "", ActorId, ActorRole).ConfigureAwait(true))
                {
                    row.CurrentValue = row.PendingValue;
                    row.IsDirty = false;
                    saved++;
                }
                else
                {
                    // Sükutla udmuruq — hansı parametrin yazılmadığı deyilir.
                    failed.Add(row.TitleAz);
                }
            }

            StatusMessage = failed.Count == 0
                ? $"«{tenant.CompanyName}» — {saved}/{dirty.Count} parametr yadda saxlanıldı."
                : $"«{tenant.CompanyName}» — {saved}/{dirty.Count} saxlanıldı. " +
                  $"Saxlanılmayan: {string.Join(", ", failed)} — log-a baxın.";
        }
        catch (InvalidOperationException ex)
        {
            // Servisin AÇIQ diaqnozları (tenant seçilməyib, sxem uyğunsuzdur və s.) —
            // mətn artıq istifadəçi üçün yazılıb, generik «Xəta» ilə əvəz etmirik.
            _log.LogWarning(ex, "Root Control yadda saxlama bloklandı");
            StatusMessage = ex.Message;
            ErrorDialog(ex.Message, "Yadda saxlamaq mümkün olmadı");
        }
        catch (Exception ex)
        {
            // Əvvəl bu metodda catch YOX idi — DB xətası tutulmamış istisna kimi çıxırdı.
            _log.LogError(ex, "Root Control yadda saxlama xətası");
            StatusMessage = "Yadda saxlanmadı — log-a baxın.";
            ErrorDialog(ex.Message, "Yadda saxlamaq mümkün olmadı");
        }
        finally { IsBusy = false; }
    }

    private IEnumerable<RootParamRowViewModel> AllRows()
    {
        foreach (var r in TimeAccess) yield return r;
        foreach (var r in Fines) yield return r;
        foreach (var r in Face) yield return r;
        foreach (var r in System) yield return r;
    }
}

/// <summary>
/// ComboBox sətri: bir şirkət. <see cref="IRootControlTenantDirectory"/> tuple qaytarır —
/// tuple sahələri FIELD olduğu üçün XAML-də bind olunmur; bu tip həmin körpüdür.
/// </summary>
public sealed class TenantOptionViewModel
{
    /// <summary>
    /// ⚠️ Bu, <c>kompasos.tenants.tenant_id</c>-dir, cədvəlin <c>id</c> sütunu YOX —
    /// <c>system_limits.tenant_id</c> və RLS scope məhz bununla uyğunlaşır.
    /// </summary>
    public Guid TenantId { get; }

    public string CompanyName { get; }

    /// <summary>DB-dəki xam status mətni (ACTIVE / SUSPENDED / …).</summary>
    public string Status { get; }

    /// <summary>Hazır scope — hər çağırışda yenidən yaratmırıq, `Create` validasiyası bir dəfə işləyir.</summary>
    public TenantScope Scope { get; }

    /// <summary>Status pill-i üçün Azərbaycanca qısa etiket.</summary>
    public string StatusLabel => Status.ToUpperInvariant() switch
    {
        "ACTIVE" or "AKTIV" => "Aktiv",
        "SUSPENDED" or "DAYANDIRILIB" => "Dayandırılıb",
        "EXPIRED" or "BITIB" => "Vaxtı bitib",
        "TRIAL" => "Sınaq",
        "" => "Naməlum",
        _ => Status,
    };

    /// <summary>
    /// Status pill-inin rəngi. Dayandırılmış şirkəti YAŞIL «Aktiv» kimi göstərmək
    /// istifadəçini çaşdırardı — rəng statusdan hesablanır, XAML-də sabit yazılmır.
    /// </summary>
    public Controls.HaulixShell.StatusKind StatusKind => Status.ToUpperInvariant() switch
    {
        "ACTIVE" or "AKTIV" => Controls.HaulixShell.StatusKind.Aktiv,
        "TRIAL" => Controls.HaulixShell.StatusKind.Gözləmə,
        "SUSPENDED" or "DAYANDIRILIB" or "EXPIRED" or "BITIB" => Controls.HaulixShell.StatusKind.Problem,
        _ => Controls.HaulixShell.StatusKind.Məlumat,
    };

    public string DisplayName => $"{CompanyName} — {StatusLabel}";

    public TenantOptionViewModel(Guid tenantId, string companyName, string status)
    {
        // TenantScope.Create Guid.Empty və Root sentinel-i rədd edir — səhv sətir buradaca
        // AÇIQ istisna verir, «hansısa şirkət» kimi sükutla keçmir.
        Scope = TenantScope.Create(tenantId);
        TenantId = tenantId;
        CompanyName = string.IsNullOrWhiteSpace(companyName) ? "(adsız şirkət)" : companyName;
        Status = status ?? "";
    }

    public override string ToString() => DisplayName;
}

public partial class RootParamRowViewModel : ObservableObject
{
    public RootParameterDescriptor Descriptor { get; }
    public string Key => Descriptor.Key;
    public string TitleAz => Descriptor.TitleAz;
    public string Type => Descriptor.Type.ToString();

    /// <summary>
    /// K-21 — bu parametrin dəyişdirilməsi HƏQİQƏTƏN nəticə verirmi?
    /// <para>
    /// 235 Root parametrindən yalnız 43-ü kod tərəfindən oxunur. Qalanları burada görünür,
    /// dəyişdirilir, bazaya yazılır — və heç nə baş vermir, heç bir xəta da verilmir.
    /// İstifadəçi «gecikmə tolerantlığını 5 dəqiqə etdim» deyə bilər, halbuki həmin dəyər
    /// heç yerdə oxunmur. Ona görə vəziyyət GİZLƏDİLMİR, ekranda AÇIQ göstərilir.
    /// </para>
    /// <para>
    /// Sətir gizlədilmir, çünki dəyər bazada real olaraq saxlanılır və gələcək versiyada
    /// qoşulanda qüvvəyə minəcək — istifadəçi onu indidən qura bilər, sadəcə nə vaxt
    /// işləyəcəyini bilməlidir.
    /// </para>
    /// </summary>
    public bool IsWired => SystemLimitUsage.IsWired(Descriptor.Key);

    /// <summary>Qoşulu olmayan parametr üçün izah — ToolTip-də göstərilir.</summary>
    public string? NotWiredNoticeAz => IsWired
        ? null
        : "Bu parametr hələ heç bir funksiyaya qoşulmayıb — dəyər saxlanılır, lakin " +
          "hazırda təsir göstərmir.";

    /// <summary>Enum tipi üçün seçim variantları (CSV-dən split olunur).</summary>
    public IReadOnlyList<string>? EnumOptions => Descriptor.EnumOptionsCsv?.Split(',', StringSplitOptions.RemoveEmptyEntries);

    [ObservableProperty] private string? _currentValue;
    [ObservableProperty] private string? _pendingValue;
    [ObservableProperty] private bool _isDirty;

    public RootParamRowViewModel(RootParameterDescriptor d)
    {
        Descriptor = d;
        CurrentValue = d.DefaultRaw;
        PendingValue = d.DefaultRaw;
    }

    partial void OnPendingValueChanged(string? value) => IsDirty = value != CurrentValue;
}
