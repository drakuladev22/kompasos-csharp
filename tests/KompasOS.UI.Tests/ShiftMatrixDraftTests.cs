using System;
using KompasOS.UI.ViewModels.Shifts;
using Xunit;

namespace KompasOS.UI.Tests;

/// <summary>
/// NÖVBƏ MATRİSİ — QARALAMA MODELİ («proqram çox düşünməsin»).
///
/// <para>
/// <b>Nə dəyişdi:</b> əvvəl hər xana klikindən sonra DƏRHAL bazaya yazılır və matris
/// TAM yenidən yüklənirdi. Bir həftəni yeddi işçiyə qurmaq 49 ardıcıl şəbəkə gedişi +
/// 49 tam yenilənmə demək idi — ekran hər addımda donurdu. İndi klik yalnız xanada
/// niyyəti saxlayır, yazma isə «YADDA SAXLA» ilə bir gedişdə olur.
/// </para>
///
/// <para>
/// Bu testlər qaralama vəziyyətinin özünü qoruyur: hansı niyyət saxlanılır, ekranda
/// necə görünür və təmizləmə onu həqiqətən sıfırlayır. Yazma axınının özü WPF
/// dispatcher-i tələb etdiyi üçün burada deyil.
/// </para>
/// </summary>
public class ShiftMatrixDraftTests
{
    private static ShiftCellViewModel Cell(bool planned = false, bool offDay = false)
        => new(Guid.NewGuid(), Guid.NewGuid(), new DateOnly(2026, 9, 21), assignment: null);

    /// <summary>Təzə xanada qaralama YOXDUR — yalnız bazadakı vəziyyət görünür.</summary>
    [Fact]
    public void A_fresh_cell_has_no_draft()
    {
        var cell = Cell();
        Assert.False(cell.HasDraft);
        Assert.Equal(ShiftCellDraft.None, cell.Draft);
        Assert.Equal("—", cell.Label);
    }

    /// <summary>
    /// İş günü qaralaması SEÇİLMİŞ REJİMİ xanaya yapışdırır — bir həftədə fərqli
    /// günlərə fərqli növbə qoymaq məhz buna görə mümkündür.
    /// </summary>
    [Fact]
    public void Marking_work_pins_the_chosen_work_mode_to_that_cell()
    {
        var cell = Cell();
        var modeId = Guid.NewGuid();

        cell.MarkWork(modeId, "Səhər növbəsi");

        Assert.True(cell.HasDraft);
        Assert.Equal(ShiftCellDraft.Work, cell.Draft);
        Assert.Equal(modeId, cell.DraftWorkModeId);
        Assert.Equal("Səhər növbəsi", cell.DraftWorkModeName);
    }

    /// <summary>
    /// İki xana FƏRQLİ rejim daşıya bilir. Rejim ViewModel-də «cari seçim» kimi
    /// saxlanılsaydı, yadda saxlama anında hamısı SONUNCU seçimlə yazılardı.
    /// </summary>
    [Fact]
    public void Two_cells_can_hold_different_shifts_in_the_same_batch()
    {
        var morning = Cell();
        var noon = Cell();

        morning.MarkWork(Guid.NewGuid(), "Səhər növbəsi");
        noon.MarkWork(Guid.NewGuid(), "Günorta növbəsi");

        Assert.NotEqual(morning.DraftWorkModeId, noon.DraftWorkModeId);
        Assert.Equal("S•", morning.Label);
        Assert.Equal("G•", noon.Label);
    }

    /// <summary>
    /// Qaralama ekranda AYIRD EDİLİR: nöqtə «hələ yazılmayıb» deməkdir. Olmasaydı
    /// istifadəçi nəyin saxlanıldığını, nəyin gözlədiyini bilməzdi.
    /// </summary>
    [Theory]
    [InlineData(ShiftCellDraft.Off, "İ•")]
    [InlineData(ShiftCellDraft.Clear, "—•")]
    public void A_pending_cell_is_visually_distinct(ShiftCellDraft kind, string expected)
    {
        var cell = Cell();
        if (kind == ShiftCellDraft.Off) cell.MarkOff(); else cell.MarkClear();
        Assert.Equal(expected, cell.Label);
    }

    /// <summary>
    /// «İstirahət» və «planı sil» qaralamaları rejim saxlamır — plansız gün istirahət
    /// SAYILMIR, ona görə ikisi ayrı niyyətdir və ikisi də iş rejimi tələb etmir.
    /// </summary>
    [Fact]
    public void Off_and_clear_drafts_carry_no_work_mode()
    {
        var cell = Cell();
        cell.MarkWork(Guid.NewGuid(), "Səhər növbəsi");

        cell.MarkOff();
        Assert.Null(cell.DraftWorkModeId);

        cell.MarkClear();
        Assert.Null(cell.DraftWorkModeId);
        Assert.Equal(ShiftCellDraft.Clear, cell.Draft);
    }

    /// <summary>Təmizləmə xananı bazadakı vəziyyətinə qaytarır.</summary>
    [Fact]
    public void Discarding_a_draft_restores_the_saved_view()
    {
        var cell = Cell();
        cell.MarkWork(Guid.NewGuid(), "Axşam növbəsi");

        cell.ClearDraft();

        Assert.False(cell.HasDraft);
        Assert.Null(cell.DraftWorkModeName);
        Assert.Equal("—", cell.Label);
    }

    /// <summary>
    /// Adsız rejim gəlsə etiket BOŞ qalmır — xana onda tamamilə görünməz olardı.
    /// </summary>
    [Fact]
    public void A_nameless_work_mode_still_produces_a_readable_label()
    {
        var cell = Cell();
        cell.MarkWork(Guid.NewGuid(), "   ");
        Assert.Equal("İŞ•", cell.Label);
    }
}
