using System;
using System.IO;
using Xunit;

namespace KompasOS.UI.Tests;

/// <summary>
/// «FİLİAL KÖÇÜRMƏ TƏSDİQİ SANKİ MƏNTİQSİZ QALIB» — mənbə-yoxlaması.
///
/// <para>
/// <b>Nə sınmışdı:</b> ekran yalnız GƏLƏN QUTU idi və o qutuya heç nə qoya bilən yox idi.
/// <c>EmployeeTransferUseCase.SubmitAsync</c> (menecer yolu) bütün <c>src/</c> ağacında
/// SIFIR dəfə çağırılırdı; yeganə mənbə kiosk-dakı <c>SubmitOwnAsync</c> idi, yəni sorğu
/// ancaq işçinin ÖZÜNDƏN gələ bilərdi. Real həyatda köçürməni menecer başladığı üçün növbə
/// praktikada həmişə boş qalırdı — ekran «məntiqsiz» görünürdü, çünki axın qapalı dövrə
/// deyildi. <c>WithdrawAsync</c>-in də sıfır çağırışı vardı.
/// </para>
///
/// <para>
/// <b>Niyə «Toplu əməliyyatlar» bunu əvəz etmirdi:</b> oradakı «Filial dəyişikliyi» işçini
/// BİRBAŞA köçürür, təsdiq mərhələsi olmadan. İkisi fərqli qərarlardır.
/// </para>
/// </summary>
public class TransferApprovalIsAClosedLoopTests
{
    private static string ViewModel() => File.ReadAllText(Path.Combine(
        RepoRoot(), "src", "KompasOS.UI", "ViewModels", "Employees", "TransferApprovalViewModel.cs"));

    private static string View() => File.ReadAllText(Path.Combine(
        RepoRoot(), "src", "KompasOS.UI", "Views", "Employees", "TransferApprovalView.xaml"));

    /// <summary><b>ƏSAS QAPI:</b> menecer sorğu yarada bilir.</summary>
    [Fact]
    public void A_manager_can_open_a_transfer_request_from_this_screen()
    {
        var src = ViewModel();
        Assert.Contains("_transfers.SubmitAsync(", src, StringComparison.Ordinal);
        Assert.Contains("{Binding CreateRequestCommand}", View(), StringComparison.Ordinal);
    }

    /// <summary>
    /// Sorğuçu AKTORdur, işçi deyil. Bu parametr səhv verilsəydi audit sətri «işçi özü
    /// istəyib» deyərdi və sorğunu yaradan menecer onu geri çəkə bilməzdi
    /// (<c>WithdrawAsync</c> <c>RequestedBy</c>-a baxır).
    /// </summary>
    [Fact]
    public void The_requester_recorded_is_the_actor()
    {
        Assert.Contains(
            "scope.TenantId, _actor.ActorId, employee.Id", ViewModel(), StringComparison.Ordinal);
    }

    /// <summary>
    /// Mənbə filial İŞÇİDƏN oxunur, istifadəçidən soruşulmur — səhv mənbə ilə yaradılan
    /// sorğu <c>StoreScope</c> yoxlamasını yan keçmə cəhdi kimi görünərdi.
    /// </summary>
    [Fact]
    public void The_source_store_comes_from_the_employee_record()
    {
        Assert.Contains("employee.StoreId is not Guid fromStoreId", ViewModel(), StringComparison.Ordinal);
    }

    /// <summary>Hədəf siyahısından mənbə filial çıxarılır — özünə köçürmə mənasızdır.</summary>
    [Fact]
    public void The_target_store_list_excludes_the_source_store()
    {
        Assert.Contains("s.Id is Guid id && id != fromStoreId", ViewModel(), StringComparison.Ordinal);
    }

    /// <summary>Geri çəkmə mövcuddur və rəddən AYRIDIR.</summary>
    [Fact]
    public void A_request_can_be_withdrawn_as_well_as_rejected()
    {
        var src = ViewModel();
        Assert.Contains("_transfers.WithdrawAsync(", src, StringComparison.Ordinal);
        Assert.Contains("_transfers.RejectAsync(", src, StringComparison.Ordinal);
    }

    /// <summary>
    /// «Geri çək» düyməsi yalnız aktorun ÖZ sorğusunda aktivdir. Domen qaydası onsuz da
    /// bloklayır, lakin istifadəçi basıb izahsız «İcazəniz yoxdur» almamalıdır.
    /// </summary>
    [Fact]
    public void Withdraw_is_only_offered_for_the_actors_own_request()
    {
        Assert.Contains("IsOwnedByActor", ViewModel(), StringComparison.Ordinal);
        Assert.Contains("SelectedRequest.IsOwnedByActor", View(), StringComparison.Ordinal);
    }

    /// <summary>Test bin qovluğundan repo kökünə qalxır — sabit yol CI-də tapılmazdı.</summary>
    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null &&
               !Directory.Exists(Path.Combine(dir.FullName, "src", "KompasOS.UI", "Views")))
            dir = dir.Parent;

        Assert.NotNull(dir);
        return dir!.FullName;
    }
}
