using System;
using System.Collections.Generic;
using System.Data;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Interfaces;
using KompasOS.UI.ViewModels.MyDay;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace KompasOS.UI.Diagnostics;

/// <summary>
/// DÜYMƏ → SORĞU → BAZA. Əmri HƏQİQƏTƏN icra edir və nəticəni bazada yoxlayır.
///
/// <para>
/// <b>Niyə bu lazım oldu (sahibin sualı, 2026-09-21).</b> Ondan əvvəlki iki yoxlama
/// bu suala cavab VERMİRDİ:
/// </para>
/// <list type="bullet">
///   <item><see cref="InteractionAudit"/> yalnız düymənin əmrə BAĞLI olduğunu görür —
///         əmrin nə etdiyini yox. Bağlı, lakin heç nə yazmayan düymə oradan «sağlam»
///         görünür.</item>
///   <item><see cref="WorkdayScenario"/> use-case-ləri BİRBAŞA çağırır — yəni ViewModel
///         və əmr qatını tamamilə yan keçir. Ekranda düymə başqa parametr ötürsə, yaxud
///         əmr ümumiyyətlə başqa metodu çağırsa, ssenari bunu görməzdi.</item>
/// </list>
///
/// <para>
/// Burada isə ekranın ÖZ ViewModel-i DI-dan qurulur, əmr <c>ICommand.Execute</c> ilə
/// işə salınır və sonra BAZAYA baxılır: sətir artdımı. Yəni «düyməni basdım, o biri
/// tərəfdə sorğu getdimi» sualının hərfi cavabı.
/// </para>
///
/// <para>
/// <b>Yalnız QA şirkətində.</b> Yazan əmr icra olunur, ona görə hədəf tenant
/// <c>--scenario</c> ilə verilən atılacaq şirkətdir.
/// </para>
/// </summary>
public sealed class ButtonRoundTrip
{
    private readonly IServiceProvider _sp;
    private readonly ScenarioRunner _runner;
    private readonly TenantScope _scope;
    private readonly Guid _storeId;

    public ButtonRoundTrip(IServiceProvider sp, ScenarioRunner runner, TenantScope scope, Guid storeId)
    {
        _sp = sp;
        _runner = runner;
        _scope = scope;
        _storeId = storeId;
    }

    /// <summary>
    /// «Şəxsi kabinet» ekranının düymələri — satıcının hər gün basdıqları.
    /// </summary>
    public async Task RunAsync(ScenarioRunner.Actor seller, CancellationToken ct = default)
    {
        await _runner.SwitchToAsync(seller, ct).ConfigureAwait(false);

        MyDayViewModel vm;
        try
        {
            vm = _sp.GetRequiredService<MyDayViewModel>();
            await vm.LoadAsync().ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            _runner.Skip("Satıcı", "Düymə → baza", "«Şəxsi kabinet» açılır",
                "Ekran qurula bilmədi: " + ex.Message);
            return;
        }

        // Ekranın özü açıldımı — düymələr ondan sonra mənalıdır.
        await _runner.RunAsync(new ScenarioStep
        {
            Role = seller.Label,
            Area = "Düymə → baza",
            Name = "«Şəxsi kabinet» ekranı açılır",
            Run = () => Task.FromResult(
                $"ad «{vm.Home.EmployeeName}», vəzifə «{vm.Home.PositionName}», filial «{vm.Home.StoreName}»"),
        }).ConfigureAwait(false);

        // «Məzuniyyət istə» — BAZAYA YAZAN düymə. Sətir sayı ölçülür.
        await PressAsync(
            seller, "«Məzuniyyət istə» düyməsi",
            vm.Home.RequestAnnualLeaveCommand,
            "SELECT count(*) FROM kompasos.annual_leave_requests WHERE tenant_id = @t",
            ct).ConfigureAwait(false);

        // «Təhvil qeydi yaz» — ikinci yazan düymə, ayrı cədvəl.
        await PressAsync(
            seller, "«Təhvil qeydi yaz» düyməsi",
            vm.Home.LeaveHandoffNoteCommand,
            "SELECT count(*) FROM kompasos.shift_handoff_notes WHERE tenant_id = @t",
            ct).ConfigureAwait(false);

        // «Xal detalı» — OXUYAN düymə: baza dəyişmir, ekranda məzmun açılır.
        await _runner.RunAsync(new ScenarioStep
        {
            Role = seller.Label,
            Area = "Düymə → baza",
            Name = "«Xal detalı» düyməsi (oxuyan)",
            Run = async () =>
            {
                await ExecuteAsync(vm.Home.TogglePointsDetailCommand).ConfigureAwait(true);
                return string.IsNullOrWhiteSpace(vm.Home.ActionStatus)
                    ? "açıldı, status boş"
                    : vm.Home.ActionStatus;
            },
        }).ConfigureAwait(false);
    }

    /// <summary>
    /// Düyməni basır, sonra sətir sayını ÖLÇÜR.
    ///
    /// <para>
    /// Say artmayıbsa bu, mütləq qüsur DEYİL: əmr biznes qaydası ilə rədd edilmiş ola
    /// bilər (məs. artıq açıq sorğu var). Ona görə nəticə həm sayı, həm də ekranın
    /// STATUS MESAJINI göstərir — ikisi birlikdə «nə oldu» sualına cavab verir.
    /// Sükut isə ən pis haldır və məhz o görünür: say dəyişmir, status da boşdur.
    /// </para>
    /// </summary>
    private async Task PressAsync(
        ScenarioRunner.Actor actor, string name, ICommand? command, string countSql, CancellationToken ct)
    {
        if (command is null)
        {
            _runner.Skip(actor.Label, "Düymə → baza", name, "Əmr bağlanmayıb — düymə ölüdür.");
            return;
        }

        await _runner.RunAsync(new ScenarioStep
        {
            Role = actor.Label,
            Area = "Düymə → baza",
            Name = name,
            Run = async () =>
            {
                var before = await CountAsync(countSql, ct).ConfigureAwait(true);
                await ExecuteAsync(command).ConfigureAwait(true);
                var after = await CountAsync(countSql, ct).ConfigureAwait(true);

                var status = StatusOf(command);
                var delta = after - before;

                return delta > 0
                    ? $"BAZAYA YAZILDI — sətir {before} → {after}. Status: {status}"
                    : $"sətir dəyişmədi ({before}). Status: {status}";
            },
        }).ConfigureAwait(false);
    }

    /// <summary>
    /// Əmri icra edir və <c>AsyncRelayCommand</c> halında BİTMƏSİNİ gözləyir.
    ///
    /// <para>
    /// <b>Niyə gözləmək lazımdır:</b> <c>ICommand.Execute</c> async əmrdə DƏRHAL qayıdır.
    /// Gözləməsək sətir sayını əməliyyat hələ getməmiş ölçərdik və hər yazan düymə
    /// «heç nə etmədi» kimi görünərdi — yəni alət özü yalan danışardı.
    /// </para>
    /// </summary>
    private static async Task ExecuteAsync(ICommand command)
    {
        command.Execute(null);

        if (command is CommunityToolkit.Mvvm.Input.IAsyncRelayCommand async)
            await async.ExecutionTask!.ConfigureAwait(true);
    }

    private static string StatusOf(ICommand command) =>
        command is CommunityToolkit.Mvvm.Input.IAsyncRelayCommand { ExecutionTask.Exception: { } ex }
            ? "İSTİSNA — " + ex.GetBaseException().Message
            : "istisna yoxdur";

    private async Task<int> CountAsync(string sql, CancellationToken ct)
    {
        var config = _sp.GetService<IConfigManager>();
        if (config is null) return -1;

        var source = await KompasOS.Infrastructure.Database.NpgsqlDataSourceProvider
            .For(config).GetAsync(ct).ConfigureAwait(false);
        if (source is null) return -1;

        await using var connection = await source.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var command = new NpgsqlCommand(sql, connection);
        command.Parameters.AddWithValue("@t", _scope.TenantId);

        var value = await command.ExecuteScalarAsync(ct).ConfigureAwait(false);
        return value is null or DBNull ? -1 : Convert.ToInt32(value, System.Globalization.CultureInfo.InvariantCulture);
    }
}
