using System;
using KompasOS.Core.Domain.Offboarding;
using Xunit;

namespace KompasOS.Core.Tests;

/// <summary>SPEC v2 Faza 3.4 — <see cref="EmployeeOffboardingChecklist"/> invariantları:
/// blocks_completion = null OR false (FieldReport-dan fərqli), Complete BlockingOpen rədd edir.</summary>
public class OffboardingChecklistTests
{
    private static readonly Guid Tenant = new("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Emp = new("22222222-2222-2222-2222-222222222222");
    private static readonly Guid Hr = new("33333333-3333-3333-3333-333333333333");
    private static readonly DateTimeOffset T0 = new(2026, 3, 1, 9, 0, 0, TimeSpan.Zero);

    // ─────────────────────────── BƏND ─────────────────────────── //

    [Fact]
    public void Item_PositionNo_Cannot_Be_Zero()
    {
        Assert.Throws<InvalidOperationException>(() => new OffboardingChecklistItem(
            Guid.NewGuid(), Tenant, Guid.NewGuid(), positionNo: 0,
            category: ChecklistItemCategory.Equipment, itemText: "noutbukun geri qaytarılması",
            createdAt: T0, updatedAt: T0));
    }

    [Fact]
    public void Item_BlocksCompletion_True_For_Unanswered_Blocking()
    {
        // FieldReport-dan FƏRQ: cavabsız bənd BURADA bağlayıcıdır.
        var item = MakeBlockingItem();
        Assert.True(item.BlocksCompletion);
    }

    [Fact]
    public void Item_BlocksCompletion_True_For_Failed_Blocking()
    {
        var item = MakeBlockingItem();
        item.Answer(passed: false, now: T0.AddMinutes(1));
        Assert.True(item.BlocksCompletion);
    }

    [Fact]
    public void Item_BlocksCompletion_False_For_Passed()
    {
        var item = MakeBlockingItem();
        item.Answer(passed: true, now: T0.AddMinutes(1));
        Assert.False(item.BlocksCompletion);
    }

    [Fact]
    public void NonBlocking_Never_Blocks_Completion()
    {
        var item = new OffboardingChecklistItem(
            Guid.NewGuid(), Tenant, Guid.NewGuid(), 1, ChecklistItemCategory.ExitInterview,
            "iş çıxış müsahibəsi", T0, T0, isBlocking: false);
        Assert.False(item.BlocksCompletion);
    }

    // ─────────────────────────── CHECKLIST ─────────────────────────── //

    [Fact]
    public void AnswerItem_Blocked_When_Completed()
    {
        var c = MakeChecklist();
        foreach (var i in c.Items)
            c.AnswerItem(i.Id, passed: true, T0.AddMinutes(1));
        c.Complete(Hr, T0.AddMinutes(10));
        Assert.Throws<InvalidOperationException>(() =>
            c.AnswerItem(c.Items[0].Id, passed: false, T0.AddMinutes(15)));
    }

    [Fact]
    public void AnswerItem_Unknown_Id_Throws()
    {
        var c = MakeChecklist();
        Assert.Throws<InvalidOperationException>(() =>
            c.AnswerItem(Guid.NewGuid(), passed: true, T0.AddMinutes(5)));
    }

    [Fact]
    public void Complete_Blocked_By_Unanswered_Blocking_Items()
    {
        // «Avadanlıq geri qaytarıldı» yoxlanmadan checklist tamamlanmır — bax modul başlığı.
        var c = MakeChecklist();
        Assert.False(c.IsCompletable);
        Assert.Throws<ChecklistNotCompletableException>(() =>
            c.Complete(Hr, T0.AddMinutes(5)));
    }

    [Fact]
    public void Complete_Succeeds_When_All_Blocking_Passed()
    {
        var c = MakeChecklist();
        foreach (var i in c.Items)
            c.AnswerItem(i.Id, passed: true, T0.AddMinutes(1));
        c.Complete(Hr, T0.AddMinutes(10));
        Assert.Equal(OffboardingStatus.Completed, c.Status);
        Assert.Equal(Hr, c.CompletedBy);
    }

    [Fact]
    public void Complete_Idempotent_Blocked()
    {
        var c = MakeChecklist();
        foreach (var i in c.Items)
            c.AnswerItem(i.Id, passed: true, T0.AddMinutes(1));
        c.Complete(Hr, T0.AddMinutes(10));
        Assert.Throws<InvalidOperationException>(() => c.Complete(Hr, T0.AddMinutes(15)));
    }

    // ─────────────────────────── köməkçilər ─────────────────────────── //

    private static OffboardingChecklistItem MakeBlockingItem() =>
        new(Guid.NewGuid(), Tenant, Guid.NewGuid(), 1,
            ChecklistItemCategory.Equipment, "noutbukun geri qaytarılması",
            T0, T0, isBlocking: true);

    private static EmployeeOffboardingChecklist MakeChecklist()
    {
        var checklistId = Guid.NewGuid();
        var items = new[]
        {
            new OffboardingChecklistItem(Guid.NewGuid(), Tenant, checklistId, 1,
                ChecklistItemCategory.Equipment, "noutbuk geri", T0, T0, isBlocking: true),
            new OffboardingChecklistItem(Guid.NewGuid(), Tenant, checklistId, 2,
                ChecklistItemCategory.Settlement, "haqq-hesab bağlandı", T0, T0, isBlocking: true),
        };
        return new EmployeeOffboardingChecklist(
            checklistId, Tenant, Emp, Hr, T0, T0, items: items);
    }
}
