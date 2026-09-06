using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Interfaces;
using Microsoft.Extensions.Logging;
using Npgsql;
using NpgsqlTypes;

namespace KompasOS.Infrastructure.Security;

/// <summary>
/// Python `PinHandshakeUseCase.authenticate` portu — kiosk terminal PIN yoxlaması.
/// Verilmiş store-un aktiv işçilərini gətirir, hər birinin `pin_hash`-ini Argon2id verify edir.
///
/// Axın (Python səviyyə üzrə):
/// 1) PinThrottle.CheckAsync — terminal lock?
/// 2) SELECT candidates: employees WHERE store_id=@s AND is_active AND pin_hash NOT NULL
/// 3) Hər candidate üçün Argon2.Verify(hash, pin + pepper)
/// 4) Uğur → PinThrottle.RegisterAttempt(success:true) + return metadata
/// 5) Uğursuz → PinThrottle.RegisterAttempt(false) + InvalidPin
///
/// **SEC**: uğur sayğacı sıfırlamır (SEC-01 dövrə 3); hər namizəd Argon2 hesablaması
/// mağaza başına onlarla işçi üçün qəbul edilə həddədir (~100-200 ms).
/// </summary>
public sealed class Argon2KioskPinAuthenticator : IKioskPinAuthenticator
{
    private readonly IConfigManager _config;
    private readonly IPinThrottle _throttle;
    private readonly IMachineIdentity _machine;
    private readonly ILogger<Argon2KioskPinAuthenticator> _log;

    public Argon2KioskPinAuthenticator(
        IConfigManager config,
        IPinThrottle throttle,
        IMachineIdentity machine,
        ILogger<Argon2KioskPinAuthenticator> log)
    {
        _config = config;
        _throttle = throttle;
        _machine = machine;
        _log = log;
    }

    public async Task<KioskAuthResult> AuthenticateAsync(
        Guid tenantId, Guid? storeId, string pin, CancellationToken ct = default)
    {
        if (string.IsNullOrEmpty(pin) || pin.Length < 4)
            return new(KioskAuthOutcome.InvalidPin, DiagnosticMessage: "PIN 4 rəqəm olmalıdır.");

        // 1) Terminal throttle — cəhddən ƏVVƏL
        var throttleState = await _throttle.CheckAsync(tenantId, _machine.MachineHash, ct).ConfigureAwait(false);
        if (throttleState.IsLocked)
        {
            var remaining = throttleState.LockedUntilUtc is DateTimeOffset until
                ? until - DateTimeOffset.UtcNow
                : TimeSpan.FromMinutes(15);
            return new(KioskAuthOutcome.TerminalLocked, LockoutRemaining: remaining,
                DiagnosticMessage: $"Terminal kilidlənib. {remaining.TotalMinutes:F0} dəqiqə gözlə.");
        }

        // 2) Config-dən DSN + Pepper
        var cfg = await _config.LoadAsync(ct).ConfigureAwait(false);
        if (cfg is null || string.IsNullOrWhiteSpace(cfg.PostgresDsn))
            return new(KioskAuthOutcome.InternalError, DiagnosticMessage: "Config yoxdur.");
        var pepper = cfg.HashPepper ?? string.Empty;
        // SEC-005 MİQRASİYASI: bu yolda əvvəllər HEÇ BİR əvvəlki-pepper geriyə uyğunluğu yox idi.
        // PIN hash-larını `Argon2PinHasher`-dan KƏNAR yazan yollar var (`--seed-root`,
        // `--provision-tenant` — hər ikisi `cfg.HashPepper ?? ""` işlədir), ona görə pepper-siz
        // dövrdə yaradılmış Root PIN-ləri məhz burada yoxlanılır. Fallback olmasaydı, config-ə
        // ilk dəfə pepper təyin edilən anda həmin PIN-lər səssizcə işləməz olardı.
        // `null` = əvvəlki yoxdur, `""` = əvvəlki boş idi (bax HashPepperFactory.Decide).
        var pepperPrevious = cfg.HashPepperPrevious;

        try
        {
            var source = await Database.NpgsqlDataSourceProvider.For(_config).RequireAsync(ct).ConfigureAwait(false);
            await using var conn = await source.OpenConnectionAsync(ct).ConfigureAwait(false);
            var conn0 = conn; // eyni bağlantı — position schema discovery + candidate lookup
            // Positions sxem-adaptiv rol/vəzifə ifadəsi (SupabaseEmployeeDirectory ilə eyni pattern)
            var roleExpr = await Database.PositionSchemaResolver.GetRoleColumnExpressionAsync(conn0, ct).ConfigureAwait(false);
            var posNameExpr = await Database.PositionSchemaResolver.GetPositionNameExpressionAsync(conn0, ct).ConfigureAwait(false);

            // 3) Namizədləri gətir. Rol positions cədvəli ilə join.
            //    Store filter opsional (null → tenant-in bütün mağazaları — dev/single-store)
            var sql = $@"
                SELECT e.id, e.tenant_id, e.store_id,
                       e.pin_hash, e.pin_failed_attempts, e.pin_locked_until,
                       COALESCE(NULLIF(TRIM(BOTH FROM e.first_name || ' ' || e.last_name), ''), e.username, e.id::text) AS full_name,
                       COALESCE({roleExpr}, 'SELLER') AS role_code,
                       {posNameExpr} AS position_name,
                       -- Fərdi (custom) vəzifə üçün rol həlli üçüncü mənbədir — bax
                       -- `SupabasePositionRepository.ResolveRole`. Kanonik kod tapılmayanda
                       -- prioritet + iki bayraq effektiv sistem rolunu verir.
                       COALESCE(p.priority, 4)           AS role_priority,
                       COALESCE(p.is_camera_type, FALSE) AS role_is_camera,
                       COALESCE(p.is_store_tier, FALSE)  AS role_is_store_tier
                FROM kompasos.employees e
                LEFT JOIN kompasos.positions p ON p.id = e.position_id
                WHERE e.is_active = TRUE
                  AND e.pin_hash IS NOT NULL
                  AND e.tenant_id = @t
                  AND (@s::uuid IS NULL OR e.store_id = @s)";
            await using var cmd = new NpgsqlCommand(sql, conn);
            cmd.Parameters.Add("@t", NpgsqlDbType.Uuid).Value = tenantId;
            cmd.Parameters.Add("@s", NpgsqlDbType.Uuid).Value = storeId is Guid sid ? sid : (object)DBNull.Value;

            var candidates = new List<Candidate>();
            await using (var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false))
            {
                while (await r.ReadAsync(ct).ConfigureAwait(false))
                {
                    candidates.Add(new Candidate(
                        Id: r.GetGuid(0),
                        TenantId: r.GetGuid(1),
                        StoreId: r.IsDBNull(2) ? null : r.GetGuid(2),
                        PinHash: r.GetString(3),
                        FailedAttempts: r.IsDBNull(4) ? 0 : r.GetInt32(4),
                        LockedUntilUtc: r.IsDBNull(5) ? null : r.GetFieldValue<DateTimeOffset>(5),
                        FullName: r.IsDBNull(6) ? "—" : r.GetString(6),
                        RoleCode: r.IsDBNull(7) ? "SELLER" : r.GetString(7),
                        PositionName: r.IsDBNull(8) ? null : r.GetString(8),
                        RolePriority: r.IsDBNull(9) ? (short)4 : r.GetInt16(9),
                        RoleIsCamera: !r.IsDBNull(10) && r.GetBoolean(10),
                        RoleIsStoreTier: !r.IsDBNull(11) && r.GetBoolean(11)));
                }
            }
            _log.LogInformation("KIOSK_PIN_CANDIDATES tenant={T} store={S} count={C}",
                tenantId, storeId, candidates.Count);

            // 4) Hər namizəd üçün Argon2 verify.
            //
            // TƏHLÜKƏSİZLİK FIX (PIN KOLLİZİYASI): əvvəl bu döngə İLK uyğun gələni
            // qaytarırdı və `ORDER BY` olmadığı üçün seçim Postgres-in heap sırasından
            // asılı idi. 4 rəqəmli PIN = 10 000 variant; 30 işçili mağazada iki nəfərin
            // eyni PIN-i seçmə ehtimalı ~%35. Nəticədə B-nin girişi A-nın adına yazıla,
            // ertəsi gün cərimə səhv işçiyə düşə, hətta A B-nin rol səlahiyyətini ala
            // bilərdi. İndi BÜTÜN uyğunluqlar toplanır və birdən çox olduqda giriş
            // fail-closed rədd olunur.
            var now = DateTimeOffset.UtcNow;
            var matches = new List<Candidate>();
            foreach (var c in candidates)
            {
                bool ok;
                try
                {
                    ok = Isopoh.Cryptography.Argon2.Argon2.Verify(c.PinHash, pin + pepper);
                    // Short-circuit YOX: `pepperPrevious` konfiqurasiya olunubsa hər namizəd
                    // üçün EYNİ sayda Argon2 hesablanır, uyğunluqdan asılı olmayaraq. Əks halda
                    // döngənin müddəti uyğunluğun döngənin harasında baş verdiyini sızdırardı.
                    if (pepperPrevious is not null)
                        ok |= Isopoh.Cryptography.Argon2.Argon2.Verify(c.PinHash, pin + pepperPrevious);
                }
                catch { ok = false; }
                if (ok) matches.Add(c);
            }

            if (matches.Count > 1)
            {
                await _throttle.RegisterAttemptAsync(tenantId, _machine.MachineHash, success: false, ct).ConfigureAwait(false);
                _log.LogError(
                    "KIOSK_PIN_AMBIGUOUS tenant={T} store={S} matchCount={N} employees={Emps} — " +
                    "eyni PIN birdən çox işçiyə uyğun gəldi; giriş rədd edildi. PIN-lər dəyişdirilməlidir.",
                    tenantId, storeId, matches.Count, string.Join(",", matches.Select(m => m.Id)));
                return new(KioskAuthOutcome.AmbiguousPin,
                    DiagnosticMessage: "Bu PIN birdən çox işçiyə aiddir. Rəhbərliyə müraciət edin — PIN dəyişdirilməlidir.");
            }

            if (matches.Count == 1)
            {
                var c = matches[0];

                // Employee-level lockout
                if (c.LockedUntilUtc is DateTimeOffset until && until > now)
                {
                    await _throttle.RegisterAttemptAsync(tenantId, _machine.MachineHash, success: false, ct).ConfigureAwait(false);
                    return new(KioskAuthOutcome.AccountLocked, EmployeeId: c.Id,
                        LockoutRemaining: until - now,
                        DiagnosticMessage: "Hesab müvəqqəti kilidlənib.");
                }

                // Rol həlli TƏK mənbədən: kanonik kod → prioritet + iki bayraq.
                // BUG FIX: əvvəl yalnız `RoleCodeParser` (7 kanonik kod) çağırılırdı, yəni
                // fərdi vəzifəyə (KASSIR, ANBARDAR…) təyin olunmuş işçi kioska DA girə
                // bilmirdi — məhsulun özü isə məhz belə vəzifələr yaratmağı təklif edir.
                // Fail-closed davranış qalır: diapazondan kənar prioritet girişi rədd edir —
                // kiosk axını cərimə/qayıdış təsdiqinə bağlıdır, səhv rol maliyyə nəticəsi verir.
                SystemRole parsedRole;
                try
                {
                    parsedRole = Database.SupabasePositionRepository.ResolveRole(
                        c.RoleCode, c.RolePriority, c.RoleIsCamera, c.RoleIsStoreTier);
                }
                catch (NotSupportedException ex)
                {
                    await _throttle.RegisterAttemptAsync(tenantId, _machine.MachineHash, success: false, ct).ConfigureAwait(false);
                    _log.LogCritical(ex,
                        "UNKNOWN_ROLE '{Code}' priority={Priority} emp={Emp} — kiosk girişi rədd edildi. " +
                        "kompasos.positions sətrində prioritet 0..4 aralığında olmalıdır.",
                        c.RoleCode, c.RolePriority, c.Id);
                    return new(KioskAuthOutcome.InternalError, EmployeeId: c.Id,
                        DiagnosticMessage: "Hesabın rolu tanınmadı. Rəhbərliyə müraciət edin.");
                }

                // Uğur
                await _throttle.RegisterAttemptAsync(tenantId, _machine.MachineHash, success: true, ct).ConfigureAwait(false);
                _log.LogInformation("KIOSK_PIN_OK emp={Emp} role={Role}", c.Id, c.RoleCode);
                return new(KioskAuthOutcome.Success,
                    EmployeeId: c.Id, TenantId: c.TenantId, StoreId: c.StoreId,
                    Role: parsedRole,
                    FullName: c.FullName, PositionName: c.PositionName);
            }

            // 5) Heç bir namizəd uyğun gəlmədi
            await _throttle.RegisterAttemptAsync(tenantId, _machine.MachineHash, success: false, ct).ConfigureAwait(false);
            _log.LogWarning("KIOSK_PIN_INVALID tenant={T} store={S}", tenantId, storeId);
            return new(KioskAuthOutcome.InvalidPin, DiagnosticMessage: "PIN səhvdir.");
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "KIOSK_PIN_ERROR");
            return new(KioskAuthOutcome.InternalError, DiagnosticMessage: "Xəta baş verdi.");
        }
    }

    // Y-15: EnsureSourceAsync SİLİNDİ — hovuz mərkəzi NpgsqlDataSourceProvider-dədir.

    // ParseRole SİLİNDİ — vahid mənbə: KompasOS.Core.Domain.Auth.RoleCodeParser (review #1).

    private sealed record Candidate(
        Guid Id, Guid TenantId, Guid? StoreId,
        string PinHash, int FailedAttempts, DateTimeOffset? LockedUntilUtc,
        string FullName, string RoleCode, string? PositionName,
        short RolePriority, bool RoleIsCamera, bool RoleIsStoreTier);
}
