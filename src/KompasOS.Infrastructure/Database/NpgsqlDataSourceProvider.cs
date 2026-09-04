using System;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Interfaces;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;

namespace KompasOS.Infrastructure.Database;

/// <summary>
/// <see cref="INpgsqlDataSourceProvider"/>-in yeganə implementasiyası — proses üzrə TƏK
/// Postgres hovuzu (Y-15) və DSN dəyişəndə düzgün drain (Y-20).
///
/// <para><b>Ömür və paylaşma:</b> nüsxə <see cref="IConfigManager"/> obyektinə bağlıdır
/// (<see cref="For"/>). DI-da <c>IConfigManager</c> singleton olduğu üçün bütün repozitoriyalar
/// EYNİ provideri, deməli EYNİ hovuzu görür. Testlərdə hər test öz saxta
/// <c>IConfigManager</c>-ini qurur — ona görə hovuz da testlər arasında sızmır (qlobal
/// <c>static</c> vəziyyət yoxdur; keş <see cref="ConditionalWeakTable{TKey,TValue}"/>-dədir və
/// config obyekti zibilə gedəndə provider də gedir).</para>
///
/// <para><b>Niyə konstruktor injection deyil:</b> 50-dən çox repozitoriyanın konstruktoruna
/// yeni parametr əlavə etmək kompozisiya kökündə (App.xaml.cs) 50-dən çox qeydiyyat sətrinin
/// eyni anda dəyişməsini tələb edərdi. <see cref="For"/> həmin repozitoriyaların ARTIQ sahib
/// olduğu <see cref="IConfigManager"/>-dən çıxış edir: yeni asılılıq yoxdur, gizli qlobal
/// vəziyyət də yoxdur. Yeni kod üçün <see cref="INpgsqlDataSourceProvider"/> normal şəkildə
/// DI-dan da alına bilər — hər iki yol EYNİ nüsxəyə gedir.</para>
///
/// <para><b>Konkurrensiya:</b> oxu yolu kilidsizdir (<c>volatile</c> snapshot sahəsi); yalnız
/// yenidənqurma <see cref="SemaphoreSlim"/> ilə seriallaşdırılır. Fire-and-forget yoxdur —
/// köhnə hovuzun drain-i <c>await</c> olunur. CLAUDE.md konkurrensiyanı «bilinən həssas» elan
/// etdiyi üçün burada heç bir <c>async void</c> və heç bir kilidsiz mutasiya yoxdur.</para>
/// </summary>
public sealed class NpgsqlDataSourceProvider : INpgsqlDataSourceProvider
{
    /// <summary>
    /// Konfiqurasiya faylının nə qədər müddətə keşlənməsi. <see cref="ConfigManager.LoadAsync"/>
    /// hər çağırışda diskdən oxuyub AES-GCM açır — sorğu başına bir dəfə etmək olmaz.
    /// TTL yalnız «ehtiyat kəmər»dir: DB switch axını <see cref="ReloadAsync"/> çağırdığı üçün
    /// keçid TTL-i gözləmir.
    /// </summary>
    private static readonly TimeSpan ConfigTtl = TimeSpan.FromSeconds(30);

    private static readonly ConditionalWeakTable<IConfigManager, NpgsqlDataSourceProvider> Instances = new();
    private static readonly object InstancesLock = new();

    private readonly IConfigManager _config;
    private readonly SemaphoreSlim _rebuildGate = new(1, 1);

    /// <summary>Cari vəziyyətin dəyişməz (immutable) şəkli — atomik dəyişdirilir.</summary>
    private volatile Snapshot? _snapshot;

    private volatile bool _disposed;

    /// <summary>
    /// Loglama DI qurulandan SONRA «taxılır» (<see cref="AttachLoggerFactory"/>) — provider
    /// repozitoriyalar tərəfindən DI-dan əvvəl də yaradıla bilər. Bir dəfə təyin olunur.
    /// </summary>
    private volatile ILogger _log = NullLogger.Instance;

    public NpgsqlDataSourceProvider(IConfigManager config, ILoggerFactory? loggerFactory = null)
    {
        _config = config ?? throw new ArgumentNullException(nameof(config));
        if (loggerFactory is not null) _log = loggerFactory.CreateLogger<NpgsqlDataSourceProvider>();
    }

    /// <summary>
    /// Verilmiş konfiqurasiya obyekti üçün paylaşılan provider. Eyni
    /// <see cref="IConfigManager"/> nüsxəsi üçün HƏMİŞƏ eyni provider qayıdır.
    /// </summary>
    public static NpgsqlDataSourceProvider For(IConfigManager config, ILoggerFactory? loggerFactory = null)
    {
        if (config is null) throw new ArgumentNullException(nameof(config));

        if (Instances.TryGetValue(config, out var existing) && !existing._disposed)
        {
            existing.AttachLoggerFactory(loggerFactory);
            return existing;
        }

        lock (InstancesLock)
        {
            if (Instances.TryGetValue(config, out existing) && !existing._disposed)
            {
                existing.AttachLoggerFactory(loggerFactory);
                return existing;
            }
            // Dispose olunmuş nüsxəni əvəz et: proses eyni config ilə yenidən qurula bilər
            // (inteqrasiya testləri, host restart) və ölü provideri qaytarmaq hər sorğunu
            // ObjectDisposedException-a çevirərdi.
            if (existing is not null) Instances.Remove(config);
            var created = new NpgsqlDataSourceProvider(config, loggerFactory);
            Instances.Add(config, created);
            return created;
        }
    }

    /// <summary>
    /// Loglamanı sonradan qoşur. Yalnız hələ təyin olunmayıbsa işləyir — ilk real logger
    /// qalır ki, kateqoriya sorğudan-sorğuya dəyişməsin.
    /// </summary>
    public void AttachLoggerFactory(ILoggerFactory? loggerFactory)
    {
        if (loggerFactory is null) return;
        if (!ReferenceEquals(_log, NullLogger.Instance)) return;
        _log = loggerFactory.CreateLogger<NpgsqlDataSourceProvider>();
    }

    public int ActiveDataSourceCount => _snapshot?.Source is null ? 0 : 1;

    public Task<NpgsqlDataSource?> GetAsync(CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        // İSTİ YOL: konfiqurasiya hələ təzədirsə heç bir kilid, heç bir disk oxusu, heç bir
        // allokasiya yoxdur — hazır Task snapshot-da saxlanılır.
        var snapshot = _snapshot;
        if (snapshot is not null && !snapshot.IsStale(ConfigTtl)) return snapshot.Completed;

        return ResolveAsync(forceConfigReload: false, ct);
    }

    public async Task<NpgsqlDataSource> RequireAsync(CancellationToken ct = default)
    {
        var src = await GetAsync(ct).ConfigureAwait(false);
        return src ?? throw new InvalidOperationException(
            "Postgres bağlantısı konfiqurasiya olunmayıb (kompasos.config → PostgresDsn boşdur). " +
            "Əməliyyat sükutla atlanmır — İlk qurma sehrbazını tamamlayın.");
    }

    public void Invalidate()
    {
        // Snapshot-un yalnız «vaxtı keçmiş» sayılması kifayətdir: hovuz özü qorunur, növbəti
        // çağırış konfiqurasiyanı yenidən oxuyur və DSN eynidirsə HƏMİN hovuzu qaytarır.
        var snapshot = _snapshot;
        if (snapshot is not null) snapshot.ForceStale();
    }

    public Task<NpgsqlDataSource?> ReloadAsync(CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        Invalidate();
        return ResolveAsync(forceConfigReload: true, ct);
    }

    private async Task<NpgsqlDataSource?> ResolveAsync(bool forceConfigReload, CancellationToken ct)
    {
        await _rebuildGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            // Qapıda gözləyərkən başqa çağıran artıq yeniləyibsə təkrar iş görmə.
            var snapshot = _snapshot;
            if (!forceConfigReload && snapshot is not null && !snapshot.IsStale(ConfigTtl))
                return snapshot.Source;

            string? dsn;
            try
            {
                var cfg = await _config.LoadAsync(ct).ConfigureAwait(false);
                dsn = string.IsNullOrWhiteSpace(cfg?.PostgresDsn) ? null : cfg!.PostgresDsn;
            }
            catch (Exception ex) when (snapshot?.Source is not null)
            {
                // İşlək hovuz varkən konfiqurasiya oxusunun müvəqqəti uğursuzluğu (fayl kilidi,
                // DPAPI gecikməsi) bütün tətbiqi söndürməməlidir. SÜKUTLA keçmirik — xəbərdarlıq
                // loglanır və mövcud hovuz saxlanılır; TTL növbəti dəfə yenidən cəhd edəcək.
                _log.LogWarning(ex,
                    "DB_POOL_CONFIG_RELOAD_FAILED — kompasos.config oxuna bilmədi, mövcud hovuz " +
                    "saxlanıldı (dsn={Dsn}).", snapshot.RedactedDsn);
                snapshot.MarkRefreshed();
                return snapshot.Source;
            }

            var normalized = dsn is null ? null : DsnConverter.ToNpgsql(dsn);
            normalized = normalized is null ? null : ApplyPoolLimits(normalized);

            if (snapshot is not null && string.Equals(snapshot.ConnectionString, normalized, StringComparison.Ordinal))
            {
                // DSN dəyişməyib — hovuz olduğu kimi qalır, yalnız TTL sayğacı yenilənir.
                snapshot.MarkRefreshed();
                return snapshot.Source;
            }

            NpgsqlDataSource? built = null;
            if (normalized is not null)
            {
                built = NpgsqlDataSource.Create(normalized);
            }

            var next = new Snapshot(normalized, built);
            var previous = snapshot;
            _snapshot = next;

            if (previous?.Source is not null)
            {
                // Y-20: KÖHNƏ hovuz drain olunur. Npgsql boşdakı bağlantıları dərhal bağlayır,
                // icarədə olanları isə qaytarılan kimi. Bu await olmasaydı köhnə bazaya açıq
                // bağlantılar qalar və switch-dən sonra bəzi sorğular hələ də ORAYA gedərdi.
                await previous.Source.DisposeAsync().ConfigureAwait(false);
                _log.LogWarning(
                    "DB_POOL_SWITCHED — Postgres DSN dəyişdi, köhnə hovuz drain edildi. " +
                    "köhnə={Old} yeni={New}", previous.RedactedDsn, next.RedactedDsn);
            }
            else if (built is not null)
            {
                _log.LogInformation("DB_POOL_OPENED — mərkəzi Postgres hovuzu quruldu: {Dsn}", next.RedactedDsn);
            }
            else
            {
                _log.LogWarning("DB_POOL_UNCONFIGURED — kompasos.config-də PostgresDsn yoxdur; " +
                                "Postgres tələb edən əməliyyatlar açıq xəta verəcək.");
            }

            return built;
        }
        finally
        {
            _rebuildGate.Release();
        }
    }

    /// <summary>
    /// Hovuzun maksimum ölçüsü. Npgsql defolt <c>100</c>-dür — 50-dən çox repozitoriya öz
    /// hovuzunu qurduğu üçün Y-15-də effektiv tavan minlərlə sessiya idi və Supabase pooler-i
    /// dolurdu. İndi TƏK hovuz var, ona görə dəyər kiçikdir: masaüstü müştəri eyni anda 8-dən
    /// çox canlı sorğu icra etmir (dashboard yüklənməsi belə ardıcıl gedir), pooler kvotası isə
    /// bir neçə mağaza PC-si arasında bölünür.
    /// <para>
    /// <b>Niyə <c>system_limits</c>-dən CANLI oxunmur:</b> <c>DB_POOL_MIN_SIZE</c> /
    /// <c>DB_POOL_MAX_SIZE</c> açarları <c>SystemLimitKey</c>-də MÖVCUDDUR, lakin onların
    /// dəyərini oxumaq üçün <see cref="SupabaseSystemLimits"/>-ə, ona görə də ELƏ BU
    /// provider-dən gələn bağlantıya ehtiyac var — yəni canlı oxu «hovuz qurmaq üçün hovuz
    /// lazımdır» dövrəsidir. Açarları burada oxunmuş kimi göstərmək
    /// <c>SystemLimitUsage.Wired</c> siyahısına YALAN yazmaq olardı (Root paneldə «bu düymə
    /// işləyir» görünərdi, halbuki dəyişiklik heç nəyə təsir etməzdi).
    /// </para>
    /// <para>
    /// <b>Operator üçün işlək düymə:</b> DSN-in özünə <c>Maximum Pool Size=N</c> yazmaq. Aşağıdakı
    /// kod DSN-də açıq göstərilmiş dəyərə TOXUNMUR — yəni tənzimləmə config faylındadır, DB-də yox.
    /// </para>
    /// </summary>
    internal const int DefaultMaxPoolSize = 8;

    /// <summary>
    /// Hovuzda saxlanılan minimum boş bağlantı. <c>1</c> — ilk sorğunun TLS handshake
    /// gecikməsini udmaq üçün kifayətdir, boşda duran əlavə sessiya tutmur.
    /// </summary>
    internal const int DefaultMinPoolSize = 1;

    /// <summary>
    /// Hovuz hədlərini bağlantı sətrinə tətbiq edir. DSN-də açıq göstərilmiş dəyər
    /// ÜSTÜNLÜKLÜDÜR — operatorun qərarını üzərinə yazmırıq.
    /// </summary>
    internal static string ApplyPoolLimits(string connectionString)
    {
        NpgsqlConnectionStringBuilder b;
        try
        {
            b = new NpgsqlConnectionStringBuilder(connectionString);
        }
        catch (ArgumentException)
        {
            // Parse edilə bilməyən DSN-ə toxunmuruq — xəta çağırana Npgsql-dən gəlsin.
            return connectionString;
        }

        // DİQQƏT: `NpgsqlConnectionStringBuilder.ContainsKey` BURADA İŞLƏMİR — o, açarın
        // Npgsql üçün TANINAN olub-olmadığını deyir, DSN-də HƏQİQƏTƏN yazılıb-yazılmadığını yox
        // (yəni həmişə `true`). Faktiki açarları görmək üçün baza sinif işlədilir: o, yalnız
        // verilmiş açar-dəyər cütlərini saxlayır.
        var raw = new System.Data.Common.DbConnectionStringBuilder { ConnectionString = connectionString };
        var hasMax = raw.ContainsKey("Maximum Pool Size") || raw.ContainsKey("MaxPoolSize") || raw.ContainsKey("Max Pool Size");
        var hasMin = raw.ContainsKey("Minimum Pool Size") || raw.ContainsKey("MinPoolSize") || raw.ContainsKey("Min Pool Size");

        if (!hasMax) b.MaxPoolSize = DefaultMaxPoolSize;
        if (!hasMin) b.MinPoolSize = Math.Min(DefaultMinPoolSize, b.MaxPoolSize);

        return b.ConnectionString;
    }

    /// <summary>
    /// Log üçün TƏHLÜKƏSİZ DSN təsviri — parol və istifadəçi adı ÇIXARILIR.
    /// Jurnal faylı dəstək üçün göndərilir; oraya düşən parol effektiv olaraq sızmadır.
    /// </summary>
    internal static string Redact(string? connectionString)
    {
        if (string.IsNullOrWhiteSpace(connectionString)) return "(konfiqurasiya yoxdur)";
        try
        {
            var b = new NpgsqlConnectionStringBuilder(connectionString);
            return $"{b.Host}:{b.Port}/{b.Database}";
        }
        catch (ArgumentException)
        {
            return "(oxunmayan DSN)";
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        await _rebuildGate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_disposed) return;
            _disposed = true;
            var snapshot = _snapshot;
            _snapshot = null;
            if (snapshot?.Source is not null)
                await snapshot.Source.DisposeAsync().ConfigureAwait(false);
        }
        finally
        {
            _rebuildGate.Release();
            // `_rebuildGate` QƏSDƏN dispose OLUNMUR: `AvailableWaitHandle`-a heç vaxt müraciət
            // etmirik, deməli sərbəst buraxılası əməliyyat sistemi resursu yoxdur. Dispose
            // etsəydik, qapıda gözləyən paralel çağıran ObjectDisposedException alardı —
            // Y-19-dakı eyni yarış naxışı. (Bax DriveScopeFactory.Dispose.)
        }
    }

    /// <summary>
    /// Dəyişməz vəziyyət şəkli. Sahələr yalnız <c>_rebuildGate</c> altında yaradılır;
    /// <see cref="_lastResolvedTicks"/> isə <see cref="Interlocked"/> ilə yenilənir.
    /// </summary>
    private sealed class Snapshot
    {
        private long _lastResolvedTicks;

        public Snapshot(string? connectionString, NpgsqlDataSource? source)
        {
            ConnectionString = connectionString;
            Source = source;
            RedactedDsn = Redact(connectionString);
            Completed = Task.FromResult(source);
            _lastResolvedTicks = DateTime.UtcNow.Ticks;
        }

        public string? ConnectionString { get; }
        public NpgsqlDataSource? Source { get; }
        public string RedactedDsn { get; }

        /// <summary>Hazır <see cref="Task"/> — isti yolda allokasiya olmasın deyə.</summary>
        public Task<NpgsqlDataSource?> Completed { get; }

        public bool IsStale(TimeSpan ttl)
        {
            var ticks = Interlocked.Read(ref _lastResolvedTicks);
            return ticks == 0 || DateTime.UtcNow.Ticks - ticks > ttl.Ticks;
        }

        public void MarkRefreshed() => Interlocked.Exchange(ref _lastResolvedTicks, DateTime.UtcNow.Ticks);

        public void ForceStale() => Interlocked.Exchange(ref _lastResolvedTicks, 0);
    }
}
