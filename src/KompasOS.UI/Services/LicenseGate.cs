using System;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Application.Licensing;
using KompasOS.Core.Domain.Licensing;
using KompasOS.Core.Interfaces;
using Microsoft.Extensions.Logging;

namespace KompasOS.UI.Services;

/// <summary>
/// Quraşdırmanın lisenziya vəziyyətini saxlayan və dəyişəndə xəbər verən qapı.
///
/// <para>
/// <b>NİYƏ VAR.</b> <c>LicenseStatusUseCase</c> və <c>ILicenseTenantRepository</c> yazılmışdı,
/// lakin UI-dan HEÇ VAXT çağırılmırdı: lisenziya heç yerdə yoxlanılmırdı. Müştəri abunəni
/// dayandırsa belə proqram işləməyə davam edirdi — yəni sahibkarın monetizasiya zənciri
/// faktiki olaraq yox idi.
/// </para>
///
/// <para>
/// <b>Tenant kimliyi AKTORDAN yox, CONFIG-dən oxunur.</b> Səbəb: lisenziya QURAŞDIRMAYA
/// aiddir, sessiyaya yox. Aktordan oxusaydıq yoxlama yalnız login-dən sonra işləyərdi və
/// müddəti bitmiş quraşdırmada istifadəçi ən azı Login ekranına qədər gəlib «niyə girə
/// bilmirəm?» sualı ilə qalardı. Config mənbəyi eyni zamanda <c>Argon2PasswordAuthenticator</c>-un
/// istifadə etdiyi dəyərdir — iki tərəf eyni tenant haqqında danışır.
/// </para>
///
/// <para>
/// <b>FAIL-OPEN, LAKİN GÖRÜNƏN.</b> Status oxuna bilmirsə (DSN yoxdur, cədvəl yoxdur, sətir
/// yoxdur, şəbəkə kəsilib) qapı BLOKLAMIR. Bu, qəsdli qərardır:
/// </para>
/// <list type="bullet">
///   <item>şəbəkə nasazlığı bütün mağazanın işini dayandırmamalıdır — kassa sistemi üçün bu,
///         lisenziya pozuntusundan qat-qat baha başa gəlir;</item>
///   <item>«qoruma öz istifadəçisini cəzalandırmır» qərarı layihədə artıq var
///         (bax <c>003</c> miqrasiyasında <c>public_holidays</c> izahı).</item>
/// </list>
/// <para>
/// Amma vəziyyət SÜKUTLA keçmir: <see cref="StatusText"/> UI-da görünür və hər uğursuz
/// oxu <c>LICENSE_CHECK_FAILED</c> ilə loglanır. Bloklama YALNIZ vendor sətri açıq şəkildə
/// «bitib/deaktiv» dediyi halda baş verir — yəni yalan-pozitiv mümkün deyil.
/// </para>
/// </summary>
public interface ILicenseGate
{
    /// <summary>Son uğurlu qiymətləndirmə. Heç vaxt oxunmayıbsa <c>null</c>.</summary>
    LicenseStatus? Current { get; }

    /// <summary>
    /// Proqram bloklanmalıdır? YALNIZ status oxunub və <c>IsUsable=false</c> olduqda <c>true</c>.
    /// Naməlum vəziyyət bloklamır (bax sinif başlığı).
    /// </summary>
    bool IsBlocked { get; }

    /// <summary>İstifadəçiyə göstərilən qısa vəziyyət mətni (Azərbaycanca).</summary>
    string StatusText { get; }

    /// <summary>Vəziyyət dəyişdikdə atəşlənir (bloklama ekranına keçid buna bağlıdır).</summary>
    event EventHandler? Changed;

    /// <summary>Vəziyyəti yenidən oxuyur.</summary>
    /// <summary>
    /// Lisenziya vəziyyətini yeniləyir.
    /// </summary>
    /// <param name="force">
    /// <c>true</c> — KEŞİ KEÇ, birbaşa bazadan oxu.
    ///
    /// <para>
    /// <b>Nə sınmışdı:</b> «Lisenziya bitib» örtüyündəki «Yenilə» düyməsi keşli yolu
    /// çağırırdı. <c>LicenseStatusUseCase</c> nəticəni <b>15 dəqiqə</b> saxlayır, yəni
    /// ödəniş edilib lisenziya bərpa olunsa belə düymə həmin müddət ərzində HEÇ NƏ
    /// dəyişmirdi — istifadəçi basır, ekran olduğu kimi qalır. Use-case-də bunun üçün
    /// <c>ForceRefreshAsync</c> vardı və şərhində «İndi Yoxla düyməsi» yazılmışdı, lakin
    /// onu çağıran yox idi.
    /// </para>
    ///
    /// <para>
    /// Ürək döyüntüsü (<c>LicenseHeartbeatWorker</c>) isə keşi İŞLƏDİR: o, fonda dövri
    /// işləyir və hər dəfə bazaya getmək lüzumsuz yükdür.
    /// </para>
    /// </param>
    Task RefreshAsync(CancellationToken ct = default, bool force = false);
}

/// <inheritdoc />
public sealed class LicenseGate : ILicenseGate
{
    private readonly LicenseStatusUseCase _useCase;
    private readonly IConfigManager _config;
    private readonly ILogger<LicenseGate> _log;
    private readonly object _lock = new();

    private LicenseStatus? _current;
    private string _statusText = "Lisenziya vəziyyəti hələ yoxlanılmayıb.";

    public LicenseGate(LicenseStatusUseCase useCase, IConfigManager config, ILogger<LicenseGate> log)
    {
        _useCase = useCase ?? throw new ArgumentNullException(nameof(useCase));
        _config = config ?? throw new ArgumentNullException(nameof(config));
        _log = log ?? throw new ArgumentNullException(nameof(log));
    }

    public LicenseStatus? Current { get { lock (_lock) return _current; } }

    public bool IsBlocked { get { lock (_lock) return _current is { IsUsable: false }; } }

    public string StatusText { get { lock (_lock) return _statusText; } }

    public event EventHandler? Changed;

    public async Task RefreshAsync(CancellationToken ct = default, bool force = false)
    {
        LicenseStatus? status = null;
        string text;

        try
        {
            var tenantId = (await _config.LoadAsync(ct).ConfigureAwait(false))?.TenantId;
            if (tenantId is not Guid t || t == Guid.Empty)
            {
                // Config-də tenant yoxdur → quraşdırma hələ tamamlanmayıb (SetupWizard axını).
                // Bloklamırıq: bloklasaq müştəri sistemi QURA da bilməzdi.
                text = "Quraşdırma tamamlanmayıb — lisenziya hələ yoxlanılmır.";
            }
            else
            {
                status = force
                    ? await _useCase.ForceRefreshAsync(t, ct).ConfigureAwait(false)
                    : await _useCase.GetStatusAsync(t, ct).ConfigureAwait(false);
                text = Describe(status);
            }
        }
        catch (InvalidOperationException ex)
        {
            // GÖZLƏNİLƏN hal, nasazlıq DEYİL: `LicenseStatusUseCase` lisenziya sətri
            // tapılmayanda və ya server vaxtı doğrulanmayanda məhz bunu atır. Stack trace
            // yazmırıq — repozitoriya səbəbi onsuz da `LICENSE_ROW_MISSING` ilə loglayıb və
            // hər 15 dəqiqədə təkrarlanan stack jurnalı REAL nasazlıqlardan ayırd edilməz edərdi.
            _log.LogInformation("LICENSE_UNDETERMINED — {Reason}", ex.Message);
            text = "Lisenziya qeydi tapılmadı — quraşdırma lisenziyasız rejimdədir.";
        }
        catch (Exception ex)
        {
            // Fail-open, lakin görünən (bax sinif başlığı).
            _log.LogWarning(ex, "LICENSE_CHECK_FAILED — lisenziya vəziyyəti oxuna bilmədi.");
            text = "Lisenziya vəziyyəti oxuna bilmədi — bax jurnal.";
        }

        bool changed;
        lock (_lock)
        {
            // ═════ NƏTİCƏSİZ YOXLAMA BLOKU AÇMIR ═════
            //
            // NƏ SINMIŞDI. `status` yalnız uğurlu oxunuşda dolur; şəbəkə/baza nasazlığında
            // və ya lisenziya sətri tapılmayanda `null` qalırdı və bu `null` OLDUĞU KİMİ
            // `_current`-ə yazılırdı. `IsBlocked` isə `_current is { IsUsable: false }`
            // deyir — yəni `null` «bloklu DEYİL» sayılır.
            //
            // Nəticə istifadəçinin gördüyü qüsurdur: «Lisenziya bitib» ekranında «Yenilə»
            // basılır, yoxlama nəticə vermir, blok AÇILIR və proqramın içi — yan menyu,
            // başlıq, bölmə adları — bir anlığa görünür. Sonrakı ürək döyüntüsü onu
            // yenidən bağlayır. Yəni ekran «keçdim» illüziyası verirdi.
            //
            // «Müəyyən edə bilmədim» ≠ «hər şey qaydasındadır». Nəticəsiz yoxlamada
            // ƏVVƏLKİ vəziyyət SAXLANILIR: bloklu idisə bloklu qalır. Bu, fail-closed-dir
            // və lisenziya qapısının yeganə doğru davranışıdır — əks halda bloku açmağın
            // ən asan yolu şəbəkəni kəsmək olardı.
            if (status is null && _current is not null)
            {
                changed = _statusText != text;
                _statusText = text;
            }
            else
            {
                changed = !Equals(_current?.State, status?.State) || _statusText != text;
                _current = status;
                _statusText = text;
            }
        }

        if (changed)
        {
            _log.LogInformation("LICENSE_STATE {State} — {Text}", status?.State.ToString() ?? "NAMƏLUM", text);
            // Kilid DIŞINDA atəşlənir: abunəçi vəziyyəti yenidən oxuyarsa kilid təkrar
            // alınmalı olardı (deadlock riski) — `CurrentActorContext` ilə eyni naxış.
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    private static string Describe(LicenseStatus s) => s.State switch
    {
        LicenseState.Active =>
            $"Lisenziya aktivdir (bitmə: {s.ExpiresAt.ToLocalTime():dd.MM.yyyy}).",
        LicenseState.Grace =>
            $"Lisenziyanın müddəti bitib — güzəşt dövrü {s.GraceExpiresAt.ToLocalTime():dd.MM.yyyy} " +
            "tarixinədək davam edir. Ödənişi tamamlayın.",
        LicenseState.Expired =>
            $"Lisenziyanın müddəti {s.ExpiresAt.ToLocalTime():dd.MM.yyyy} tarixində bitib və " +
            "güzəşt dövrü də başa çatıb.",
        LicenseState.Blocked =>
            "Lisenziya təchizatçı tərəfindən dayandırılıb.",
        _ => "Lisenziya vəziyyəti naməlumdur.",
    };
}
