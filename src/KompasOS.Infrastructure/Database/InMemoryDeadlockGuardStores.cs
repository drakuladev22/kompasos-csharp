using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.UseCases;

namespace KompasOS.Infrastructure.Database;

// Bu fayl Dual-Control Deadlock Guard üçün **in-memory fallback impl-lərini** saxlayır.
// Real impl-lər (Postgres `COUNT(*)`, bildiriş kanalı, `security_events` cədvəli) sonra
// Supabase* fayllarında yazılacaq. Bunlar DSN olmadan da app boot etsin deyə hazırdır və
// test-lərdə deterministik simulyasiya üçün istifadə edilir (ConcurrentDictionary →
// thread-safe read/write, Python-era freeze-lərini geri gətirməmək üçün lock yoxdur).

/// <summary><c>kompasos.employees</c> + <c>employee_permissions</c> üzərindəki
/// <c>COUNT(*)</c>-un in-memory qarşılığı — tenant başına flag daşıyıcı sayğacı.
/// <para>
/// Sayğac AÇIQ şəkildə qoyulur (<see cref="SetHolderCount"/>): guard üçün əhəmiyyətli olan
/// yeganə fakt «neçə aktiv daşıyıcı var»dır — bütöv işçi qrafını simulyasiya etmək testi
/// oxunmaz edərdi.
/// </para></summary>
public sealed class InMemoryFlagHolderCounter : IFlagHolderCounter
{
    private readonly ConcurrentDictionary<(Guid TenantId, string FlagCode), int> _counts = new();

    /// <summary>Verilmiş tenant/flag üçün aktiv daşıyıcı sayını təyin edir.</summary>
    public void SetHolderCount(TenantScope tenantScope, string flagCode, int count)
    {
        if (tenantScope is null) throw new ArgumentNullException(nameof(tenantScope));
        if (count < 0) throw new ArgumentOutOfRangeException(nameof(count), "Daşıyıcı sayı mənfi ola bilməz.");
        _counts[(tenantScope.TenantId, flagCode)] = count;
    }

    /// <summary>Bütün kritik flaglara eyni sayğac verir — «sağlam tenant» quraşdırması üçün.</summary>
    public void SetAllCriticalFlags(TenantScope tenantScope, int count)
    {
        foreach (var flag in DeadlockCriticalFlags.Ordered)
            SetHolderCount(tenantScope, flag.FlagCode, count);
    }

    /// <summary>Qeyd olunmamış flag → 0 (fail-closed: «bilmirəm» = «daşıyıcı yoxdur» → xəbərdarlıq).</summary>
    public Task<int> CountActiveWithFlagAsync(
        TenantScope tenantScope, string flagCode, CancellationToken cancellationToken = default)
    {
        if (tenantScope is null) throw new ArgumentNullException(nameof(tenantScope));
        return Task.FromResult(_counts.TryGetValue((tenantScope.TenantId, flagCode), out var v) ? v : 0);
    }
}

/// <summary>Göndərilmiş bildiriş sətri (in-memory kanal üçün).</summary>
public sealed record DeadlockGuardNotification(
    Guid TenantId,
    Guid? RecipientId,
    string Category,
    string TitleAz,
    string BodyAz,
    bool IsCritical);

/// <summary>Bildirişləri yaddaşda toplayan kanal — panel/e-poçt kanalı bağlanana qədər fallback.
/// <para>Guard BLOKLAMIR, xəbərdarlıq verir — bildirişin ATILMASI (no-op) xəbərdarlığı sükuta
/// çevirərdi, ona görə burada ən azı toplanır və oxuna bilir.</para></summary>
public sealed class InMemoryDeadlockGuardNotifier : IDeadlockGuardNotifier
{
    private readonly ConcurrentQueue<DeadlockGuardNotification> _sent = new();

    /// <summary>Göndərilmə SIRASI ilə bildirişlər (guard sıra sabitliyinə söykənir).</summary>
    public IReadOnlyList<DeadlockGuardNotification> Sent => _sent.ToList();

    public Task NotifyAsync(
        TenantScope tenantScope,
        Guid? recipientId,
        string category,
        string titleAz,
        string bodyAz,
        bool isCritical,
        CancellationToken cancellationToken = default)
    {
        if (tenantScope is null) throw new ArgumentNullException(nameof(tenantScope));
        _sent.Enqueue(new DeadlockGuardNotification(
            tenantScope.TenantId, recipientId, category, titleAz, bodyAz, isCritical));
        return Task.CompletedTask;
    }
}

/// <summary>Yazılmış <c>security_events</c> sətri (in-memory).</summary>
public sealed record RecordedSecurityEvent(
    Guid TenantId,
    string EventType,
    IReadOnlyDictionary<string, object?> Details);

/// <summary><c>kompasos.security_events</c> cədvəlinin in-memory fallback-ı — append-only.
/// <para>FAIL-SOFT: yazma heç vaxt istisna atmır (port müqaviləsi) — bu sink-in uğursuzluğu
/// əməliyyatı geri qaytarmamalıdır (<see cref="ISecurityEventRecorder"/> başlığı).</para></summary>
public sealed class InMemorySecurityEventRecorder : ISecurityEventRecorder
{
    private readonly ConcurrentQueue<RecordedSecurityEvent> _events = new();

    /// <summary>Yazılma SIRASI ilə hadisələr.</summary>
    public IReadOnlyList<RecordedSecurityEvent> Events => _events.ToList();

    public Task RecordAsync(
        TenantScope tenantScope,
        string eventType,
        IReadOnlyDictionary<string, object?> details,
        CancellationToken cancellationToken = default)
    {
        if (tenantScope is null) return Task.CompletedTask;
        _events.Enqueue(new RecordedSecurityEvent(
            tenantScope.TenantId,
            eventType,
            new Dictionary<string, object?>(details ?? new Dictionary<string, object?>())));
        return Task.CompletedTask;
    }
}
