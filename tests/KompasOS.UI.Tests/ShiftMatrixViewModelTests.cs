using System;
using System.Collections.Generic;
using System.Linq;
using KompasOS.Core.Domain.Shifts;
using KompasOS.UI.Services;
using KompasOS.UI.ViewModels.Shifts;
using Xunit;

namespace KompasOS.UI.Tests;

/// <summary>
/// BLOCKER #8 — <b>növbə planlaşdırmasının ekranı yox idi.</b>
///
/// <para>
/// <b>Nə sınmışdı:</b> <c>ShiftPlanningUseCase</c> tam yazılmışdı (matris oxuma, iş
/// günü/istirahət təyini, gün silmə, həftəlik toplu təyinat, münaqişə aşkarlanması) və REAL
/// Postgres repozitoriyası DI-da qoşulmuşdu — lakin bütün UI ağacında onu çağıran BİR fayl
/// belə yox idi. Menyudakı yeganə <c>CanManageShifts</c> elementi analitik «Kadr Şablonu»
/// ekranını açırdı. Yəni növbə planı yalnız bazaya əl ilə SQL yazmaqla qurula bilirdi.
/// </para>
///
/// <para>
/// <b>Niyə bu, sadəcə «çatışmayan ekran» deyil:</b> plansız gün istirahət günü SAYILMIR —
/// həmin gün üçün check-in olmasa «İcazəsiz Qayıb» yazılır. Ekranın olmaması sükutla
/// cərimə doğururdu.
/// </para>
///
/// <para>
/// Burada ViewModel-in DB-siz yoxlana bilən hissəsi qorunur: həftə sərhədi, xana
/// vəziyyətlərinin ÜÇ ayrı mənası və başlıq formatı. Yazma yolu use-case-in öz testlərindədir.
/// </para>
/// </summary>
public class ShiftMatrixViewModelTests
{
    private static readonly Guid Employee = new("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Store = new("22222222-2222-2222-2222-222222222222");
    private static readonly Guid Tenant = new("33333333-3333-3333-3333-333333333333");

    // ─────────────── həftə sərhədi ───────────────

    /// <summary>
    /// Həftə BAZAR ERTƏSİ başlayır. Bazar günü .NET-də <c>DayOfWeek = 0</c>-dır və sadə
    /// çıxma ilə hesablasaydıq, bazar günü açılan matris NÖVBƏTİ həftəni göstərərdi —
    /// planlayıcı üçün ən pis gün, ən pis səhv.
    /// </summary>
    [Theory]
    [InlineData("2026-09-07", "2026-09-07")]   // bazar ertəsi → özü
    [InlineData("2026-09-09", "2026-09-07")]   // çərşənbə
    [InlineData("2026-09-13", "2026-09-07")]   // BAZAR → EYNİ həftə, növbəti yox
    public void The_week_always_starts_on_monday(string day, string expected) =>
        Assert.Equal(DateTime.Parse(expected), ShiftMatrixViewModel.StartOfWeek(DateTime.Parse(day)));

    /// <summary>Matris tam həftədir — 7 gün, nə az, nə çox.</summary>
    [Fact]
    public void A_week_is_seven_days() => Assert.Equal(7, ShiftMatrixViewModel.DaysInWeek);

    // ─────────────── xananın ÜÇ vəziyyəti ───────────────

    /// <summary>
    /// <b>Ən vacib fərq.</b> «Plansız» ilə «istirahət» EYNİ ŞEY DEYİL: birincisi üçün
    /// check-in olmasa «İcazəsiz Qayıb» yazılır, ikincisi rəsmi istirahətdir. Xana hər ikisini
    /// AYRI göstərməlidir — əks halda planlayıcı «boş buraxdım, istirahətdir» sanar və işçi
    /// səbəbsiz cərimə alar.
    /// </summary>
    [Fact]
    public void An_unplanned_day_is_not_an_off_day()
    {
        var unplanned = NewCell(assignment: null);
        var offDay = NewCell(Assignment(isOffDay: true));

        Assert.False(unplanned.IsPlanned);
        Assert.False(unplanned.IsOffDay);      // ← plansız ≠ istirahət
        Assert.Equal("—", unplanned.Label);

        Assert.True(offDay.IsPlanned);
        Assert.True(offDay.IsOffDay);
        Assert.Equal("İ", offDay.Label);
    }

    /// <summary>İş günü üçüncü, aydın fərqlənən vəziyyətdir.</summary>
    [Fact]
    public void A_working_day_is_its_own_state()
    {
        var cell = NewCell(Assignment(isOffDay: false));

        Assert.True(cell.IsPlanned);
        Assert.True(cell.IsWorking);
        Assert.False(cell.IsOffDay);
        Assert.Equal("İŞ", cell.Label);
    }

    /// <summary>Üç vəziyyətin etiketi FƏRQLİ olmalıdır — eyni olsa matris oxunmaz olardı.</summary>
    [Fact]
    public void The_three_states_never_share_a_label()
    {
        var labels = new[]
        {
            NewCell(null).Label,
            NewCell(Assignment(isOffDay: true)).Label,
            NewCell(Assignment(isOffDay: false)).Label,
        };

        Assert.Equal(3, labels.Distinct(StringComparer.Ordinal).Count());
    }

    // ─────────────── sətir ───────────────

    /// <summary>Sətir hər gün üçün bir xana daşıyır — sütun sayı başlıqlarla üst-üstə düşür.</summary>
    [Fact]
    public void A_row_carries_one_cell_per_day()
    {
        var cells = Enumerable.Range(0, ShiftMatrixViewModel.DaysInWeek)
            .Select(i => NewCell(null, new DateOnly(2026, 9, 7).AddDays(i)))
            .ToList();

        var row = new ShiftRowViewModel(Employee, "Aygün Məmmədova", "Satıcı", cells);

        Assert.Equal(ShiftMatrixViewModel.DaysInWeek, row.Cells.Count);
        Assert.Equal("Aygün Məmmədova", row.FullName);
        Assert.Equal("Satıcı", row.Position);
    }

    /// <summary>Vəzifə boş ola bilər — <c>null</c> ekrana «null» kimi düşməməlidir.</summary>
    [Fact]
    public void A_missing_position_renders_as_empty_not_null()
    {
        var row = new ShiftRowViewModel(Employee, "Ad Soyad", null, Array.Empty<ShiftCellViewModel>());

        Assert.Equal(string.Empty, row.Position);
    }

    // ─────────────── köməkçilər ───────────────

    private static ShiftCellViewModel NewCell(ShiftAssignment? assignment, DateOnly? day = null) =>
        new(Employee, Store, day ?? new DateOnly(2026, 9, 7), assignment);

    private static ShiftAssignment Assignment(bool isOffDay) =>
        new(Guid.NewGuid(), Tenant, Employee, new DateOnly(2026, 9, 7),
            isOffDay, isOffDay ? null : Guid.NewGuid(), null, ShiftSource.AdminMatrix);
}
