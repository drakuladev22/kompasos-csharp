using System;
using KompasOS.Core.Domain.Auth;

namespace KompasOS.UI.Services;

/// <summary>
/// Cari admin-tier istifadəçinin rolu/ID-si və auth vəziyyəti. Bütün ekranlar
/// <see cref="IsAuthenticated"/>-a görə görünmə qərarı verir — "GÖRMƏK = SƏLAHİYYƏTİN
/// OLMASI" qaydası (bax CLAUDE.md). Post-login mutasiya YALNIZ
/// <see cref="SetAuthenticatedActor"/> vasitəsilə olmalıdır; <c>ActorId</c>/<c>ActorRole</c>
/// setter-ləri geriyə uyğunluq üçün qalır, amma yeni kod işlətməməlidir.
/// </summary>
public interface ICurrentActorContext
{
    Guid ActorId { get; set; }
    SystemRole ActorRole { get; set; }
    TenantScope CurrentScope { get; }
    StoreScope CurrentStoreScope { get; }

    /// <summary>
    /// Daxil olmuş işçinin GÖRÜNƏN adı — başlıqdakı avatar blokunun birinci sətri.
    ///
    /// <para>
    /// <b>Niyə burada saxlanılır.</b> Ad login cavabında (<c>PasswordLoginResult.FullName</c>)
    /// ARTIQ gəlir. Shell isə onu ayrıca <c>employees</c> sorğusu ilə oxuyurdu və başlıq
    /// həmin sorğu qayıdana qədər boş qalırdı. Ölçüldü (2026-09-22, canlı baza): tək sorğu
    /// <b>297 ms</b>, login anındakı yüklə paralel 12 sorğuda ən gec <b>2.5 s</b>, ilk
    /// bağlantı isə <b>3 s</b>. İstifadəçi bunu «adım görünmür, bölmə dəyişəndə düzəlir»
    /// kimi görürdü — əslində düzəldən bölmə dəyişməsi yox, KEÇƏN VAXT idi.
    /// </para>
    ///
    /// <para>
    /// <b>Niyə <c>SetAuthenticatedActor</c>-a parametr kimi əlavə edilmədi:</b> həmin imza
    /// onlarla test qoşqusunda implementasiya olunub; parametr əlavə etmək onların hamısını
    /// sındırardı və qazanc yalnız bir sətir mətndir. Defolt implementasiya isə heç nə
    /// saxlamır — qoşqular olduğu kimi qalır, həqiqi kontekst isə saxlayır.
    /// </para>
    ///
    /// <para>
    /// <b>Şəkil buraya qoyulmur:</b> o, <c>employees</c> sətrindədir və login cavabında yoxdur.
    /// Şəkil gec gəlsə avatar hərflərlə qalır — ad isə DƏRHAL görünür.
    /// </para>
    /// </summary>
    string ActorDisplayName { get => string.Empty; set { } }

    /// <summary>
    /// Login uğurlu olanadək <c>false</c>. UI navigasiya guard-ı və menu building
    /// yalnız buna görə qərar verir — dev bootstrap rolu (Root placeholder) menu açmasın.
    /// </summary>
    bool IsAuthenticated { get; }

    /// <summary>
    /// Auth vəziyyəti dəyişəndə (login/logout) atəşlənir. UI thread-ə marshaling
    /// abunəçinin öhdəsindədir.
    /// </summary>
    event EventHandler AuthChanged;

    /// <summary>
    /// Login uğurlu olanda çağırılan YEGANE mutasiya nöqtəsi. Bütün dörd sahə atomik
    /// yenilənir, sonra <see cref="AuthChanged"/> atəşlənir.
    /// </summary>
    void SetAuthenticatedActor(Guid actorId, SystemRole role, TenantScope scope, StoreScope storeScope);

    /// <summary>
    /// Sign-out: həssas sahələri təmizləyir (actor id, scope), <see cref="IsAuthenticated"/>-i
    /// false edir və <see cref="AuthChanged"/>-ı atəşlə. Fire-dən ƏVVƏL təmizlik olur —
    /// abunəçilər boş vəziyyət görsün.
    /// </summary>
    void SignOut();

    /// <summary>
    /// Senior review #20 fix: rol-defolt + fərdi override birləşdirilmiş yoxlaması.
    /// Rol-defolt üçün <see cref="PermissionCatalog.DefaultsByRole"/>; fərdi grant/revoke
    /// üçün <see cref="SetOverrides"/> ilə təyin edilmiş dəst.
    /// </summary>
    bool HasPermission(Permission permission);

    /// <summary>Login uğurundan sonra employee-in fərdi grant/revoke-larını təyin et.</summary>
    void SetOverrides(System.Collections.Generic.IReadOnlySet<Permission> granted,
                      System.Collections.Generic.IReadOnlySet<Permission> denied);

    /// <summary>
    /// Login-də BAZADAN oxunmuş effektiv icazə dəstini təyin edir — «bu istifadəçi hansı
    /// bölmələri görür?» sualının həqiqi cavabı.
    ///
    /// <para>
    /// <b>Niyə lazımdır.</b> Bundan əvvəl bazis <see cref="PermissionCatalog.DefaultsByRole"/>
    /// idi — KODDAKI sabit matris. Operator <c>position_permissions</c>-da vəzifəyə icazə
    /// əlavə etsə (və ya götürsə) proqram bunu görmürdü: dəyişiklik yalnız yeni buraxılışla
    /// gəlirdi. İndi bazis bazadan gəlir, kod matrisi isə yalnız FALLBACK-dir.
    /// </para>
    ///
    /// <para>
    /// <c>null</c> — «baza cavab vermədi» DEYİL (o hal login-i rədd edir), «bu qoşqu
    /// sualı cavablandırmır» deməkdir: yalnız-yaddaş test adapterləri. Həmin halda
    /// davranış əvvəlki kimi qalır — rol-defoltu + fərdi override.
    /// </para>
    ///
    /// <para>
    /// <b>Boş dəst legitimdir</b> və rol-defoltuna QAYITMIR: vəzifəyə heç nə verilməyibsə
    /// doğru cavab «heç nə»dir. Rol-defoltuna düşsəydik, operatorun bütün icazələri
    /// götürməsi heç bir nəticə verməzdi.
    /// </para>
    /// </summary>
    /// <remarks>
    /// <b>DEFOLT HEÇ NƏ ETMİR — qəsdən</b>, eyni <see cref="ActingScope"/> naxışı ilə.
    /// Bu üzvü yazmayan hər kontekst test qoşqusudur və onların <see cref="HasPermission"/>
    /// implementasiyası onsuz da öz sabit cavabını qaytarır — dəsti saxlamaq orada heç nəyə
    /// təsir etməzdi. Yeganə produksiya konteksti (<see cref="CurrentActorContext"/>) onu
    /// üzərindən yazır və bu fakt <c>EffectivePermissionsFromDatabaseTests</c> ilə kilidlənib
    /// ki, sükutla yox olmasın.
    /// </remarks>
    void SetEffectivePermissions(System.Collections.Generic.IReadOnlySet<Permission>? effective) { }

    /// <summary>
    /// Ekranların sorğu göndərdiyi tenant — «HANSI ŞİRKƏTİN sənədi ilə işləyirəm».
    ///
    /// <para>
    /// <b>Adi (tenant) sessiyada <see cref="CurrentScope"/> ilə EYNİDİR.</b> Fərq yalnız
    /// vendor Root sessiyasındadır: <see cref="CurrentScope"/> orada cross-tenant Root
    /// qalır (Root Control və vendor telemetriyası məhz ona söykənir), bu xassə isə
    /// vendorun BAŞLIQDAN seçdiyi şirkətin scope-unu qaytarır.
    /// </para>
    ///
    /// <para>
    /// <b>Niyə iki ayrı xassə:</b> vendor bir PC-dən bir neçə müştəri şirkəti idarə edir.
    /// Aylıq hesabat, elanlar, tapşırıqlar — hamısı BİR şirkətin sənədidir və Root scope
    /// ilə sorğu qadağandır (cross-tenant sətirlərin qarışması məlumat sızmasıdır). Əvvəl
    /// bu ekranlar Root sessiyada sadəcə DAYANIRDI. <see cref="CurrentScope"/>-u
    /// üzərindən yazsaydıq isə Root Control və bərpa ekranları — yəni həqiqətən
    /// cross-tenant olanlar — sınardı.
    /// </para>
    ///
    /// <para>
    /// Root sessiyada şirkət HƏLƏ seçilməyibsə <see cref="TenantScope.Root"/> qayıdır və
    /// ekranlar öz fail-closed mesajlarını göstərir — sükutla boş nəticə YOX.
    /// </para>
    /// </summary>
    /// <remarks>
    /// <b>DEFOLT İMPLEMENTASİYA qəsdəndir:</b> Root OLMAYAN hər kontekst üçün doğru cavab
    /// elə <see cref="CurrentScope"/>-dur. Test qoşmaları və gələcək adapterlər (konsol host,
    /// inteqrasiya stub-ları) bu üzvü yazmağa məcbur deyil — və yazmasalar da davranış
    /// DÜZGÜN qalır, sükutla səhv olmur. Yalnız Root seçimini dəstəkləyən real kontekst
    /// (<see cref="CurrentActorContext"/>) onu üzərindən yazır.
    /// </remarks>
    TenantScope ActingScope => CurrentScope;

    /// <summary>
    /// Vendor Root sessiyasında işlənəcək şirkəti təyin edir. <c>null</c> → seçim ləğv olunur.
    /// <para>
    /// Root OLMAYAN sessiyada çağırış <see cref="InvalidOperationException"/> atır: adi
    /// istifadəçi öz şirkətini dəyişə bilməz — bu, tenant izolyasiyasının pozulması olardı.
    /// </para>
    /// <para>Dəyişiklik <see cref="AuthChanged"/> atəşləyir ki, açıq ekranlar yenilənsin.</para>
    /// </summary>
    /// <remarks>
    /// Defolt: DƏSTƏKLƏNMİR. Şirkət keçidi yalnız vendor Root sessiyasını idarə edən real
    /// kontekstin işidir; sükutla heç nə etməmək daha pis olardı — çağıran «keçid oldu»
    /// sanardı və başqa şirkətin datası ilə işlədiyini bilməzdi.
    /// </remarks>
    void SetActingTenant(Guid? tenantId) =>
        throw new NotSupportedException(
            "Bu aktor konteksti şirkət keçidini dəstəkləmir.");

    /// <summary>
    /// Y-21 — sessiyanın BÜTÖV, öz-özünə uyğun surəti.
    ///
    /// <para>
    /// <b>Niyə lazımdır.</b> Sessiya bir neçə sahədən ibarətdir və onlar BİRLİKDƏ dəyişir
    /// (<see cref="SetAuthenticatedActor"/>, <see cref="SignOut"/>). Çağıran onları AYRI-AYRI
    /// oxuyanda iki oxunuşun arasına <c>SignOut</c> düşə bilər: <c>IsAuthenticated</c> hələ
    /// <c>true</c>, <c>CurrentScope</c> isə artıq NÖVBƏTİ (fantom) tenant. Arxa fon
    /// <c>EvidenceUploadDrainService</c> məhz bu iki oxunuşu edirdi — nəticədə mövcud olmayan
    /// tenant üçün Drive scope qurulub keşdə əbədi qalırdı (açıq SQLite bağlantısı ilə).
    /// </para>
    ///
    /// <para>
    /// Surət BİR kilid altında götürülür, ona görə oxunan sahələr həmişə eyni ana aiddir.
    /// Sessiya vəziyyətinin BİRDƏN ÇOX sahəsinə baxan hər kod bu üzvü işlətməlidir.
    /// </para>
    /// </summary>
    /// <remarks>
    /// Defolt implementasiya sahələri bir-bir oxuyur — test qoşquları üçün kifayətdir
    /// (onlar tək thread-dən işləyir və mutasiya etmir). Real, paylaşılan kontekst
    /// (<see cref="CurrentActorContext"/>) onu kilid altında üzərindən yazır.
    /// </remarks>
    ActorSnapshot Snapshot =>
        new(IsAuthenticated, ActorId, ActorRole, CurrentScope, CurrentStoreScope, ActingScope);
}

/// <summary>
/// Sessiyanın bir anına aid dəyişməz surəti (Y-21). Sahələr BİRLİKDƏ götürülüb —
/// aralarında uyğunsuzluq ola bilməz.
/// </summary>
/// <param name="IsAuthenticated">Login uğurlu olubmu.</param>
/// <param name="ActorId">Cari istifadəçinin ID-si (login yoxdursa <see cref="Guid.Empty"/>).</param>
/// <param name="ActorRole">Cari rol.</param>
/// <param name="Scope">Sessiyanın öz scope-u (vendor Root üçün cross-tenant Root).</param>
/// <param name="StoreScope">Mağaza əhatəsi.</param>
/// <param name="ActingScope">Ekranların sorğu göndərdiyi scope — vendor Root üçün seçilmiş şirkət.</param>
public sealed record ActorSnapshot(
    bool IsAuthenticated,
    Guid ActorId,
    SystemRole ActorRole,
    TenantScope Scope,
    StoreScope StoreScope,
    TenantScope ActingScope);

public sealed class CurrentActorContext : ICurrentActorContext
{
    private readonly object _lock = new();
    private System.Collections.Generic.IReadOnlySet<Permission> _granted =
        new System.Collections.Generic.HashSet<Permission>();
    private System.Collections.Generic.IReadOnlySet<Permission> _denied =
        new System.Collections.Generic.HashSet<Permission>();
    private System.Collections.Generic.IReadOnlySet<Permission>? _effective;

    // Y-21 — BÜTÜN sessiya sahələri sadə sahələrdir və HƏM oxunuşda, HƏM yazılışda `_lock`
    // altındadır. Əvvəl yazılışlar kilidli, oxunuşlar isə kilidsiz/volatile-siz avtomatik
    // xassələr idi: oxuyan thread digərinin yazdığını qismən görə bilirdi (yarımçıq sessiya),
    // özü də CLR-in yenidən sıralamasına görə İSTƏNİLƏN qarışıqda. CLAUDE.md bunu açıq
    // qadağan edir: «paylaşılan vəziyyət kilidsiz oxunmur».
    //
    // Default state: IsAuthenticated = false. Role Root olaraq qalır ki, ActorRole-a
    // birbaşa null-dereference edən köhnə kod (30+ yerdə oxunur) crash etməsin —
    // menu building "IsAuthenticated" yoxlamasından keçir, bu Role dev-də istifadə olunmur.
    private Guid _actorId = Guid.Empty;
    private SystemRole _actorRole = SystemRole.Root;
#pragma warning disable CS0618 // yalnız dev bootstrap; Batch A çıxış müqaviləsi (§3.5)
    private TenantScope _currentScope = TenantScope.ForTests(Guid.NewGuid());
#pragma warning restore CS0618
    private StoreScope _currentStoreScope;
    private bool _isAuthenticated;
    private Guid? _actingTenantId;

    public Guid ActorId
    {
        get { lock (_lock) return _actorId; }
        set { lock (_lock) _actorId = value; }
    }

    public SystemRole ActorRole
    {
        get { lock (_lock) return _actorRole; }
        set { lock (_lock) _actorRole = value; }
    }

    public TenantScope CurrentScope
    {
        get { lock (_lock) return _currentScope; }
    }

    public StoreScope CurrentStoreScope
    {
        get { lock (_lock) return _currentStoreScope; }
    }

    public bool IsAuthenticated
    {
        get { lock (_lock) return _isAuthenticated; }
    }

    public event EventHandler? AuthChanged;

    public CurrentActorContext()
    {
#pragma warning disable CS0618
        _currentStoreScope = StoreScope.AllStores(_currentScope);
#pragma warning restore CS0618
    }

    /// <inheritdoc />
    public TenantScope ActingScope
    {
        get { lock (_lock) return ActingScopeLocked(); }
    }

    /// <summary>Kilid ARTIQ tutulub — <see cref="ActingScope"/> və <see cref="Snapshot"/> ortaq nüvəsi.</summary>
    private TenantScope ActingScopeLocked()
    {
        if (!_currentScope.IsRoot) return _currentScope;
        return _actingTenantId is Guid id ? TenantScope.Create(id) : TenantScope.Root;
    }

    /// <inheritdoc />
    public ActorSnapshot Snapshot
    {
        get
        {
            // Y-21: altı sahənin hamısı BİR kilid altında — çağıran heç vaxt
            // «login var, amma scope artıq başqasınındır» kimi yarımçıq vəziyyət görmür.
            lock (_lock)
            {
                return new ActorSnapshot(
                    _isAuthenticated,
                    _actorId,
                    _actorRole,
                    _currentScope,
                    _currentStoreScope,
                    ActingScopeLocked());
            }
        }
    }

    /// <inheritdoc />
    public void SetActingTenant(Guid? tenantId)
    {
        lock (_lock)
        {
            if (!_currentScope.IsRoot)
            {
                throw new InvalidOperationException(
                    "Şirkət seçimi yalnız vendor Root sessiyasında mümkündür — adi istifadəçi " +
                    "öz şirkətindən kənara çıxa bilməz.");
            }

            if (tenantId == Guid.Empty)
            {
                throw new ArgumentException(
                    "Boş GUID şirkət ola bilməz — seçimi ləğv etmək üçün `null` ötürün.",
                    nameof(tenantId));
            }

            _actingTenantId = tenantId;
        }

        // Açıq ekranlar seçimi dərhal görməlidir. Kilid DIŞINDA atəşlənir — abunəçi
        // yenidən konteksti oxuyarsa kilid təkrar alınmalı olur (deadlock riski).
        AuthChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Bax <see cref="ICurrentActorContext.ActorDisplayName"/>. Kilid ALTINDA deyil:
    /// tək sətir istinadının yazılışı onsuz da atomikdir və başlıq üçün «bir an köhnə»
    /// dəyər zərərsizdir — icazə və ya scope deyil, yalnız görünən mətndir.
    /// </summary>
    public string ActorDisplayName { get; set; } = string.Empty;

    public void SetAuthenticatedActor(Guid actorId, SystemRole role, TenantScope scope, StoreScope storeScope)
    {
        if (actorId == Guid.Empty) throw new ArgumentException("Actor ID boş ola bilməz.", nameof(actorId));
        if (scope is null) throw new ArgumentNullException(nameof(scope));
        if (storeScope is null) throw new ArgumentNullException(nameof(storeScope));

        lock (_lock)
        {
            _actorId = actorId;
            _actorRole = role;
            _currentScope = scope;
            _currentStoreScope = storeScope;
            _isAuthenticated = true;

            // Yeni login əvvəlki sessiyanın şirkət seçimini MİRAS ALMAMALIDIR. Əks halda
            // vendor A şirkətini seçib çıxsa, növbəti istifadəçi hesabatı bilmədən həmin
            // şirkətin kontekstində açardı — tenant izolyasiyasının sükutla pozulması.
            _actingTenantId = null;
        }

        // DB sessiyalarının `app.user_id` GUC-u — RLS-in filial görünürlüyü buna baxır.
        // Kilidin İÇİNDƏ deyil, ÇÖLÜNDƏ: statik yazılış onsuz da atomikdir və kilid
        // sahəsini genişləndirmək digər sapları lazımsız gözlədərdi.
        KompasOS.Infrastructure.Database.AmbientDbActor.Set(actorId);

        AuthChanged?.Invoke(this, EventArgs.Empty);
    }

    public void SignOut()
    {
        lock (_lock)
        {
            // Həssas sahələri fire-dən əvvəl təmizlə — abunəçi boş vəziyyət görsün.
            _actorId = Guid.Empty;
            _actorRole = SystemRole.Root;
#pragma warning disable CS0618
            _currentScope = TenantScope.ForTests(Guid.NewGuid());
            _currentStoreScope = StoreScope.AllStores(_currentScope);
#pragma warning restore CS0618
            _isAuthenticated = false;
            _granted = new System.Collections.Generic.HashSet<Permission>();
            _denied = new System.Collections.Generic.HashSet<Permission>();

            // MÜTLƏQ null-a qaytarılır: qalsaydı, növbəti istifadəçi əvvəlkinin
            // icazələri ilə proqrama girərdi — sessiyalar arası sızma.
            _effective = null;

            // Şirkət seçimi də həssas sessiya vəziyyətidir — çıxışda təmizlənir.
            _actingTenantId = null;

            // Ad da təmizlənir: qalsaydı, növbəti istifadəçi giriş edənə qədər
            // başlıqda ƏVVƏLKİNİN adı görünərdi.
            ActorDisplayName = string.Empty;
        }

        // MÜTLƏQ təmizlənir: qalsaydı, növbəti istifadəçi (və ya login ekranındakı
        // anonim sorğular) əvvəlki işçinin filial görünürlüyünü miras alardı.
        KompasOS.Infrastructure.Database.AmbientDbActor.Clear();

        AuthChanged?.Invoke(this, EventArgs.Empty);
    }

    public bool HasPermission(Permission permission)
    {
        // DENY hər zaman qazanır (SEC — Root-un revoke-u belə hər hansı grant-ı bloklayır).
        lock (_lock)
        {
            if (_denied.Contains(permission)) return false;

            // BAZADAN gələn dəst varsa qərar ONUNDUR. Görünüş vəzifə matrisini və fərdi
            // override-ları onsuz da birləşdirib, ona görə burada əlavə birləşdirmə yoxdur.
            // Yuxarıdakı DENY yoxlaması saxlanılır — eyni qaydanın ikinci qatı ucuzdur və
            // görünüş nədənsə köhnə sətir qaytarsa belə geri alınmış icazə keçməyəcək.
            if (_effective is not null) return _effective.Contains(permission);

            if (_granted.Contains(permission)) return true;
            // Rol-defolt fallback — yalnız baza cavabı OLMAYAN qoşqularda (testlər).
            return PermissionCatalog.DefaultsByRole.TryGetValue(_actorRole, out var defaults)
                && defaults.Contains(permission);
        }
    }

    public void SetOverrides(System.Collections.Generic.IReadOnlySet<Permission> granted,
                             System.Collections.Generic.IReadOnlySet<Permission> denied)
    {
        lock (_lock)
        {
            _granted = granted ?? new System.Collections.Generic.HashSet<Permission>();
            _denied = denied ?? new System.Collections.Generic.HashSet<Permission>();
        }
    }

    public void SetEffectivePermissions(System.Collections.Generic.IReadOnlySet<Permission>? effective)
    {
        lock (_lock) _effective = effective;
    }
}
