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
    Task RefreshAsync(CancellationToken ct = default);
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

    public async Task RefreshAsync(CancellationToken ct = default)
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
                status = await _useCase.GetStatusAsync(t, ct).ConfigureAwait(false);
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
            changed = !Equals(_current?.State, status?.State) || _statusText != text;
            _current = status;
            _statusText = text;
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
