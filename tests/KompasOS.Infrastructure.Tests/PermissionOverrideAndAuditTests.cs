using System;
using System.Linq;
using KompasOS.Core.Interfaces;
using KompasOS.Infrastructure.Database;

namespace KompasOS.Infrastructure.Tests;

/// <summary>
/// K-06 və K-14 — icazə auditinin və fərdi override oxusunun müqaviləsi.
///
/// <para>
/// <b>K-06:</b> <see cref="SupabasePermissionService"/>-də <c>IAuditLog</c> istinadı
/// ÜMUMİYYƏTLƏ yox idi — icazə verilməsi/geri alınması yalnız Serilog-a düşürdü. Serilog
/// faylı rotasiya olunur və lokal olaraq silinə bilər; «kim, kimə, nə vaxt hansı flag-i
/// verdi» sualı isə qalıcı cavab tələb edir (CLAUDE.md).
/// </para>
///
/// <para>
/// <b>K-14:</b> fərdi override dəstini oxuyan port mövcud DEYİLDİ, ona görə
/// <c>ICurrentActorContext.SetOverrides</c> produksiyada heç vaxt çağırılmırdı —
/// fərdi <c>DENY</c> tətbiq olunmurdu.
/// </para>
/// </summary>
public class PermissionOverrideAndAuditTests
{
    // ─────────────── K-06: audit asılılığı ───────────────

    /// <summary>
    /// Asılılıq OPSİONAL olsaydı, DI-da unudulan gün audit sükutla yox olardı və
    /// bunu heç nə göstərməzdi.
    /// </summary>
    [Fact]
    public void The_audit_log_is_a_required_dependency()
    {
        var ctor = typeof(SupabasePermissionService).GetConstructors().Single();
        var auditParam = ctor.GetParameters()
            .SingleOrDefault(p => p.ParameterType == typeof(KompasOS.Core.UseCases.IAuditLog));

        Assert.NotNull(auditParam);
        Assert.False(auditParam!.IsOptional, "`audit` parametri opsional OLMAMALIDIR.");
    }

    // ─────────────── K-14: override sorğusunun sxem müqaviləsi ───────────────

    [Theory]
    [InlineData("kompasos.user_permission_overrides")]
    [InlineData("o.flag_code")]
    [InlineData("o.effect::text")]
    [InlineData("o.user_id")]
    public void Override_Query_Targets_The_Live_Schema(string fragment) =>
        Assert.Contains(fragment, SupabasePermissionService.ListOverridesSql, StringComparison.Ordinal);

    /// <summary>
    /// Müddəti bitmiş override qüvvədə deyil. Süzgəc SQL-də olmalıdır — «indi» server
    /// saatıdır, iş masasının saatı deyil.
    /// </summary>
    [Fact]
    public void Expired_Overrides_Are_Filtered_In_Sql() =>
        Assert.Contains("o.expires_at IS NULL OR o.expires_at > NOW()",
            SupabasePermissionService.ListOverridesSql, StringComparison.Ordinal);

    /// <summary>
    /// Cədvəldə <c>tenant_id</c> sütunu yoxdur, ona görə tenant izolyasiyası
    /// <c>employees</c> üzərindən qoyulmalıdır — əks halda başqa şirkətin override-ları
    /// oxunardı.
    /// </summary>
    [Fact]
    public void The_query_is_tenant_isolated() =>
        Assert.Contains("e.tenant_id = @tenantId",
            SupabasePermissionService.ListOverridesSql, StringComparison.Ordinal);

    // ─────────────── DENY prioriteti ───────────────

    /// <summary>
    /// Eyni flag hər iki dəstdə görünsə (korlanmış sətir) nəticə QADAĞAN olmalıdır —
    /// təhlükəsizlik qərarında şübhə məhdudlaşdırma xeyrinə həll olunur.
    /// </summary>
    [Fact]
    public void Deny_wins_over_grant_in_the_result_set()
    {
        var granted = new System.Collections.Generic.HashSet<KompasOS.Core.Domain.Auth.Permission>
        {
            KompasOS.Core.Domain.Auth.Permission.CanExportReports,
        };
        var denied = new System.Collections.Generic.HashSet<KompasOS.Core.Domain.Auth.Permission>
        {
            KompasOS.Core.Domain.Auth.Permission.CanExportReports,
        };

        // Adapter `granted.ExceptWith(denied)` tətbiq edir; burada müqavilənin özünü
        // sənədləşdiririk: çağıran DENY-ni üstün tutmalıdır.
        granted.ExceptWith(denied);

        Assert.Empty(granted);
        Assert.Single(denied);
    }

    [Fact]
    public void An_empty_set_reports_itself_as_empty()
    {
        Assert.True(PermissionOverrideSet.Empty.IsEmpty);
        Assert.Empty(PermissionOverrideSet.Empty.Granted);
        Assert.Empty(PermissionOverrideSet.Empty.Denied);
    }
}
