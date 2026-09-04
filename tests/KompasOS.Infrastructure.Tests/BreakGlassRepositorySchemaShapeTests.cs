using System;
using System.Linq;
using System.Reflection;
using KompasOS.Core.Domain.BreakGlass;
using KompasOS.Infrastructure.Database;

namespace KompasOS.Infrastructure.Tests;

/// <summary>
/// <see cref="SupabaseBreakGlassRepository"/> — sxem müqaviləsi.
///
/// <para>
/// <b>NİYƏ BU TESTLƏR VAR:</b> bu portun əvvəl <b>heç bir produksiya implementasiyası
/// yox idi</b> (yalnız iki test double-ı), <c>BreakGlassUseCase</c> isə DI-da ümumiyyətlə
/// qeydiyyatdan keçməmişdi — «bütün adminlər kilidlənəndə fövqəladə giriş» mexanizmi
/// tamamilə işləməz idi. Yeni adapter canlı sxemə qarşı yazılıb; aşağıdakı testlər cədvəl
/// və sütun adlarını KİLİDLƏYİR ki, səhv ad runtime-da <c>42703</c> kimi üzə çıxmasın
/// (məhz belə bir səhv RBAC servisini aylarla sınıq saxlamışdı).
/// </para>
/// </summary>
public class BreakGlassRepositorySchemaShapeTests
{
    // ─────────────── cədvəl / sütun adları ───────────────

    [Theory]
    [InlineData("kompasos.break_glass_grants")]
    [InlineData("g.requested_by")]
    [InlineData("g.approval_expires_at")]
    [InlineData("g.vendor_synced_at")]
    public void Grant_Select_Targets_The_Live_Schema(string fragment) =>
        Assert.Contains(fragment, SupabaseBreakGlassRepository.GrantColumns, StringComparison.Ordinal);

    [Theory]
    [InlineData("kompasos.break_glass_trustees")]
    [InlineData("t.designated_by")]
    [InlineData("t.is_active")]
    public void Trustee_Select_Targets_The_Live_Schema(string fragment) =>
        Assert.Contains(fragment, SupabaseBreakGlassRepository.TrusteeColumns, StringComparison.Ordinal);

    /// <summary>
    /// Oxu sırası mapper-in ordinal gözləntisi ilə bağlıdır — sütun ƏLAVƏ/SİLİNSƏ
    /// `ReadGrant` səhv sahəni oxuyar və bu, HEÇ BİR xəta vermədən yanlış data verər.
    /// </summary>
    [Fact]
    public void Grant_Select_Has_Exactly_Thirteen_Columns()
    {
        var selectList = SupabaseBreakGlassRepository.GrantColumns
            .Split("FROM", StringSplitOptions.None)[0]
            .Replace("SELECT", string.Empty, StringComparison.Ordinal);
        Assert.Equal(13, selectList.Split(',').Length);
    }

    [Fact]
    public void Trustee_Select_Has_Exactly_Eight_Columns()
    {
        var selectList = SupabaseBreakGlassRepository.TrusteeColumns
            .Split("FROM", StringSplitOptions.None)[0]
            .Replace("SELECT", string.Empty, StringComparison.Ordinal);
        Assert.Equal(8, selectList.Split(',').Length);
    }

    // ─────────────── dəyişməzlik zəmanəti ───────────────

    /// <summary>
    /// <c>requested_by</c>, <c>reason</c>, <c>requested_at</c>, <c>approval_expires_at</c>
    /// sorğunun DƏYİŞMƏZ faktlarıdır: «kim, nə üçün, nə vaxt istədi». <c>ON CONFLICT</c>
    /// onları yenidən yazsaydı, audit sətri sonradan saxtalaşdırıla bilərdi.
    /// </summary>
    [Theory]
    [InlineData("requested_by")]
    [InlineData("reason")]
    [InlineData("requested_at")]
    [InlineData("approval_expires_at")]
    public void Immutable_Request_Facts_Are_Not_Updated_On_Conflict(string column)
    {
        var updateClause = SupabaseBreakGlassRepository.SaveGrantSql
            .Split("DO UPDATE SET", StringSplitOptions.None)[1];
        Assert.DoesNotContain(column, updateClause, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("designated_by")]
    [InlineData("designated_at")]
    public void Trustee_Designation_Facts_Are_Not_Updated_On_Conflict(string column)
    {
        var updateClause = SupabaseBreakGlassRepository.SaveTrusteeSql
            .Split("DO UPDATE SET", StringSplitOptions.None)[1];
        Assert.DoesNotContain(column, updateClause, StringComparison.Ordinal);
    }

    /// <summary>Sətir SİLİNMİR — fövqəladə giriş izi əbədidir (CLAUDE.md audit qaydası).</summary>
    [Fact]
    public void Repository_Has_No_Delete_Path()
    {
        foreach (var sql in AllSql())
        {
            Assert.DoesNotContain("DELETE", sql, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("TRUNCATE", sql, StringComparison.OrdinalIgnoreCase);
        }
    }

    // ─────────────── status çevirməsi ───────────────

    /// <summary>
    /// DB CHECK yalnız beş dəyəri qəbul edir. Enum ↔ mətn çevirməsi HƏR İKİ istiqamətdə
    /// dövrəni bağlamalıdır — əks halda sətir yazılır, amma geri oxunanda partlayır.
    /// </summary>
    [Theory]
    [InlineData(BreakGlassStatus.PendingApproval, "PENDING_APPROVAL")]
    [InlineData(BreakGlassStatus.Active, "ACTIVE")]
    [InlineData(BreakGlassStatus.Expired, "EXPIRED")]
    [InlineData(BreakGlassStatus.Rejected, "REJECTED")]
    [InlineData(BreakGlassStatus.Revoked, "REVOKED")]
    public void Status_Round_Trips_Through_The_Db_Representation(BreakGlassStatus status, string dbValue)
    {
        Assert.Equal(dbValue, SupabaseBreakGlassRepository.ToDbStatus(status));
        Assert.Equal(status, SupabaseBreakGlassRepository.FromDbStatus(dbValue));
    }

    [Fact]
    public void Every_Enum_Member_Has_A_Db_Value()
    {
        // Yeni status əlavə edilsə və çevirmə unudulsa bu test dərhal düşür —
        // əks halda ilk yazı cəhdində anlaşılmaz CHECK pozuntusu alınardı.
        foreach (var status in Enum.GetValues<BreakGlassStatus>())
            Assert.False(string.IsNullOrWhiteSpace(SupabaseBreakGlassRepository.ToDbStatus(status)));
    }

    [Fact]
    public void Unknown_Db_Status_Fails_Loudly()
    {
        // Sükutla `PendingApproval`-a düşmək təhlükəsizlik qüsuru olardı: müddəti bitmiş
        // səlahiyyət «təsdiq gözləyir» kimi görünüb yenidən təsdiqlənə bilərdi.
        var ex = Assert.Throws<InvalidOperationException>(
            () => SupabaseBreakGlassRepository.FromDbStatus("SOMETHING_ELSE"));
        Assert.Contains("SOMETHING_ELSE", ex.Message, StringComparison.Ordinal);
    }

    // ─────────────── bərpa (Reconstitute) ───────────────

    /// <summary>
    /// Bərpa YENİ hadisə yaymamalıdır — əks halda tətbiq hər açılışda köhnə sorğuları
    /// «yeni fövqəladə giriş» kimi vendor bazasına göndərərdi.
    /// </summary>
    [Fact]
    public void Reconstitute_Emits_No_Domain_Events()
    {
        var grant = BreakGlassGrant.Reconstitute(
            Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
            reason: "Bütün adminlər kilidlənib — təcili giriş",
            requestedAt: DateTimeOffset.UtcNow.AddHours(-2),
            approvalExpiresAt: DateTimeOffset.UtcNow.AddHours(-1),
            status: BreakGlassStatus.Expired,
            approvedBy: Guid.NewGuid(), approvedAt: DateTimeOffset.UtcNow.AddHours(-2),
            expiresAt: DateTimeOffset.UtcNow.AddHours(-1),
            revokedBy: null, revokedAt: null, vendorSyncedAt: null);

        Assert.Empty(grant.CollectEvents());
        Assert.Equal(BreakGlassStatus.Expired, grant.Status);
    }

    /// <summary>
    /// Köhnə (miqrasiyadan əvvəlki) qısa səbəbli sətir OXUNA BİLMƏLİDİR — bərpada
    /// uzunluq yoxlaması tətbiq edilsəydi həmin sətirlər əbədi əlçatmaz qalardı.
    /// </summary>
    [Fact]
    public void Reconstitute_Accepts_A_Short_Legacy_Reason()
    {
        var grant = BreakGlassGrant.Reconstitute(
            Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
            reason: "qısa",
            requestedAt: DateTimeOffset.UtcNow, approvalExpiresAt: DateTimeOffset.UtcNow.AddMinutes(30),
            status: BreakGlassStatus.PendingApproval,
            approvedBy: null, approvedAt: null, expiresAt: null,
            revokedBy: null, revokedAt: null, vendorSyncedAt: null);

        Assert.Equal("qısa", grant.Reason);
    }

    // ─────────────── köməkçi ───────────────

    private static string[] AllSql() => typeof(SupabaseBreakGlassRepository)
        .GetFields(BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Public | BindingFlags.FlattenHierarchy)
        .Where(f => f.IsLiteral && f.FieldType == typeof(string))
        .Select(f => (string)f.GetRawConstantValue()!)
        .ToArray();
}
