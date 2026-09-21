using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Employees;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using KompasOS.UI.Services;
using KompasOS.UI.Views.Positions;
using KompasOS.UI.Views.Shared;
using Microsoft.Extensions.Logging;

namespace KompasOS.UI.ViewModels.Positions;

/// <summary>
/// SPEC bölmə 3 / Faza 5 — Custom rol CRUD ekranı. Yalnız Root/CEO görür
/// (<see cref="Permission.CanManagePositions"/>, <see cref="PositionManagementUseCase"/>
/// öz-özünə iki-qat yoxlayır: flag + rol pilləsi).
/// <para>
/// <b>Flag toggle qapıları:</b> sistem rolları <see cref="RoleSummary.IsEditable"/>=<c>false</c>
/// ilə oxu-yönlü göstərilir — hardlock qorumalarını yan keçmək mümkün deyil (DiscordSTYLE toggle
/// UI-si custom rollar üçün v-2 iterasiyasında bu ekrana əlavə olunacaq; hazırda flag redaktoru
/// növbəti mərhələdədir və düymə informativ mesaj göstərir).
/// </para>
/// </summary>
public partial class PositionManagementViewModel : ObservableObject
{
    private readonly PositionManagementUseCase _positions;
    private readonly ICurrentActorContext _actor;
    private readonly ILogger<PositionManagementViewModel> _log;

    public ObservableCollection<RoleRow> Roles { get; } = new();

    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string? _statusMessage;

    /// <summary>SPEC: real ICurrentActorContext.TenantId gələnədək müvəqqəti debug scope.</summary>
    /// <summary>
    /// Rolların oxunacağı şirkət.
    ///
    /// <para>
    /// <b>QÜSUR DÜZƏLİŞİ:</b> bu sahə <c>Guid.Empty</c> ilə başlayırdı və PRODUKSİYADA HEÇ
    /// KİM onu təyin etmirdi. Nəticədə <c>TenantScope.Create(Guid.Empty)</c> hər dəfə
    /// istisna atırdı və ekran «Rol tapılmadı — Xəta: log-a baxın» göstərirdi. Yəni
    /// vəzifə/icazə matrisi HEÇ VAXT açılmırdı: səbəb isə istifadəçiyə deyilmirdi.
    /// </para>
    ///
    /// <para>
    /// İndi dəyər aktorun öz scope-undan gəlir. Vendor Root-un konkret şirkəti YOXDUR —
    /// belə halda ekran boş qalmır, şirkət seçilməli olduğunu AÇIQ deyir (eyni məsələ
    /// Root Control-da şirkət seçicisi ilə həll olunub).
    /// </para>
    /// </summary>
    private Guid? _scopeTenantIdOverride;

    /// <summary>
    /// Bu ekranin sorgularinin getdiyi tenant.
    ///
    /// <para>
    /// <b>BUG FIX &#8212; evvel sabit <c>Guid.Empty</c> idi.</b> Yeni ekran login-den asili
    /// olmayaraq BOS GUID-li &#171;sirkete&#187; sorgu gonderirdi: oxu yollari hemise bos netice
    /// qaytarir, yazi yollari ise setri hec bir sirkete aid olmayan tenant altinda
    /// yaradirdi. Sehv istifadeciye xeta kimi YOX, &#171;melumat yoxdur&#187; kimi gorunurdu &#8212;
    /// ona gore uzun muddet nezerden qacdi.
    /// </para>
    /// <para>
    /// Indi deyer login-den gelen heqiqi scope-dan oxunur. Setter yalniz test/debug
    /// ucun saxlanilib (<c>CatalogManagementViewModel</c>-deki eyni naxis).
    /// </para>
    /// </summary>
    public Guid ScopeTenantId
    {
        get => _scopeTenantIdOverride ?? _actor.ActingScope.TenantId;
        set => _scopeTenantIdOverride = value;
    }

    public PositionManagementViewModel(
        PositionManagementUseCase positions,
        ICurrentActorContext actor,
        ILogger<PositionManagementViewModel> log)
    {
        _positions = positions;
        _actor = actor;
        _log = log;
    }

    public async Task LoadAsync()
    {
        try
        {
            IsBusy = true;
            StatusMessage = "Rollar yüklənir…";

            // Şirkət konteksti `ActingScope`-dan gəlir (bax `ICurrentActorContext.ActingScope`):
            // adi sessiyada öz şirkəti, vendor Root sessiyasında isə başlıqdan SEÇİLMİŞ şirkət.
            //
            // ⚠ Yoxlama `Guid.Empty` ilə DEYİL, `IsRoot` ilədir. Root sessiyada şirkət
            // seçilməyibsə `ActingScope` cross-tenant Root qalır və onun `TenantId`-si boş
            // GUID deyil, Root sentineli olur — köhnə `== Guid.Empty` şərti heç vaxt
            // tutmaz, sorğu isə repozitoriyada fail-closed istisna ilə dayanardı və
            // istifadəçi izahsız xəta görərdi.
            if (_actor.ActingScope.IsRoot)
            {
                // Fail-loud, lakin İSTİFADƏÇİ DİLİNDƏ: nə etmək lazım olduğu yazılır.
                Roles.Clear();
                StatusMessage = "Vəzifələr hər şirkət üçün ayrıdır — yuxarıdakı «Şirkət» " +
                                "seçicisindən şirkəti seçin.";
                return;
            }

            var actor = SynthActor();
            var list = await _positions.ListRolesAsync(ScopeTenantId, actor);

            Roles.Clear();
            foreach (var r in list.OrderBy(r => r.Position.Priority).ThenBy(r => r.Position.NameAz))
                Roles.Add(new RoleRow(r));

            StatusMessage = Roles.Count > 0
                ? $"{Roles.Count} rol (sistem + xüsusi)."
                : "Hələ heç bir rol qeydiyyatda deyil (in-memory fallback boşdur).";
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Rol siyahısı yüklənmədi");
            // «Log-a baxın» istifadəçiyə heç nə demir — səbəb mətni göstərilir.
            StatusMessage = UserFacingError.Describe(ex, "Rollar yüklənmədi");
        }
        finally { IsBusy = false; }
    }

    [RelayCommand]
    private Task RefreshAsync() => LoadAsync();

    private bool CanManage() =>
        (_actor.ActorRole == SystemRole.Root || _actor.ActorRole == SystemRole.Ceo)
        && _actor.HasPermission(Permission.CanManagePositions);

    [RelayCommand(CanExecute = nameof(CanManage))]
    private async Task CreateRole()
    {
        // Y-56 — bunlar SƏBƏB deyil: hər sahə öz hintini və tək-sətir rejimini alır.
        var code = ReasonInputWindow.Prompt(
            "Yeni rol kodu",
            "İngilis hərfləri ilə qısa kod (məsələn KASSIR_SR). Sistem rol adları qadağandır.",
            PositionManagementUseCase.MinRoleNameLength,
            hint: "Rol kodu",
            multiline: false);
        if (code is null) return;

        var name = ReasonInputWindow.Prompt(
            "Rol adı (AZ)",
            "İstifadəçiyə göstəriləcək ad. 2..80 simvol.",
            PositionManagementUseCase.MinRoleNameLength,
            hint: "Rol adı",
            multiline: false);
        if (name is null) return;

        // Baza pilləsi AÇILAN SİYAHIDAN seçilir. Əvvəl `SystemRole.Seller`-ə HARDCODE idi:
        // yaradılan hər custom rol Satıcı pilləsində doğulurdu və onu qaldırmağın yolu
        // yox idi — nəticədə «Baş Kassir» kimi rol Satıcıdan yuxarı heç kimə təsir edə
        // bilmirdi. Pillə rolun səlahiyyət iyerarxiyasındakı YERİDİR, sonradan flag
        // verməklə əvəz olunmur (bax `RoleGuard.CanActOn`).
        var tier = PromptForBaseTier();
        if (tier is null) return;

        try
        {
            IsBusy = true;
            var actor = SynthActor();
            var draft = new RoleDraft(code, name, tier.Value);
            var created = await _positions.CreateRoleAsync(ScopeTenantId, actor, draft);
            StatusMessage = $"Yaradıldı: {created.NameAz} ({created.Code}).";
            await LoadAsync();
        }
        catch (Exception ex) { Warn(ex, "Rol yaradılması uğursuz oldu"); }
        finally { IsBusy = false; }
    }

    /// <summary>
    /// Yeni custom rolun BAZA PİLLƏSİNİ seçdirir.
    ///
    /// <para>
    /// Siyahıya yalnız aktordan AŞAĞI pillələr düşür — özündən güclü (və ya bərabər) rol
    /// yaratmaq səlahiyyət qazanmağın ən sadə yolu olardı. Bu, <c>RoleGuard.CanActOn</c>
    /// STRICT qaydasının UI güzgüsüdür; həqiqi qapı use-case-dədir.
    /// </para>
    ///
    /// <para>
    /// <b>Root siyahıda yoxdur:</b> Root təchizatçı pilləsidir və custom rol kimi
    /// təkrarlanmır — hətta Root-un özü üçün də.
    /// </para>
    /// </summary>
    private SystemRole? PromptForBaseTier()
    {
        var candidates = Enum.GetValues<SystemRole>()
            .Where(r => r != SystemRole.Root && (int)r > (int)_actor.ActorRole)
            .ToList();
        if (candidates.Count == 0)
        {
            KompasDialog.Show(
                "Sizdən aşağı pillə yoxdur — bu aktor yeni rol yarada bilməz.",
                "Rol yaradılması", MessageBoxButton.OK, MessageBoxImage.Information);
            return null;
        }

        // Açar sətirdir, `SystemRole` deyil: ləğv halında dialoq `default(TKey)` qaytarır
        // və `default(SystemRole)` = `Root` (0) olduğundan iki hal qarışardı.
        var chosen = ChoiceInputWindow.Prompt(
            "Baza pilləsi",
            "Yeni rol hansı pillədə olsun? Pillə rolun iyerarxiyadakı yeridir — kimə "
            + "təsir edə biləcəyini müəyyən edir və sonradan flag verməklə əvəz olunmur.",
            RoleDisplayName.OptionsFor(candidates)
                .Select(o => (Key: RoleCodeParser.ToDbCode(o.Role), o.Label))
                .ToList());
        if (chosen is null) return null;

        return RoleCodeParser.TryParse(chosen, out var role) && candidates.Contains(role)
            ? role
            : null;
    }

    [RelayCommand(CanExecute = nameof(CanManage))]
    private async Task Deactivate(RoleRow row)
    {
        if (row is null) return;
        if (!row.IsEditable)
        {
            KompasDialog.Show("Sistem rolu deaktiv edilə bilməz.", "İcazə verilmir",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        var confirm = KompasDialog.Show(
            $"«{row.NameAz}» rolu deaktiv edilsin? Bu rolda olan işçilər yenidən təyin olunmalıdır.",
            "Rolu deaktiv et", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No);
        if (confirm != MessageBoxResult.Yes) return;

        try
        {
            IsBusy = true;
            var actor = SynthActor();
            await _positions.DeactivateRoleAsync(ScopeTenantId, actor, row.Id);
            StatusMessage = $"Deaktiv edildi: {row.NameAz}.";
            await LoadAsync();
        }
        catch (Exception ex) { Warn(ex, "Rol deaktivasiyası uğursuz oldu"); }
        finally { IsBusy = false; }
    }

    [RelayCommand]
    private async Task EditFlagsAsync(RoleRow row)
    {
        if (row is null) return;
        try
        {
            IsBusy = true;
            var actor = SynthActor();
            var target = row.Position;
            var changed = FlagGridWindow.ShowFor(_positions, ScopeTenantId, target, actor, actor.Position);
            if (changed)
            {
                StatusMessage = $"«{row.NameAz}» üçün flag matrisi yeniləndi.";
                await LoadAsync();
            }
        }
        catch (Exception ex) { Warn(ex, "Flag matrisi açıla bilmədi"); }
        finally { IsBusy = false; }
    }

    private Employee SynthActor()
    {
        var position = Position.CreateSystemRole(_actor.ActorRole);
        // Employee ctor "ən azı bir autentifikasiya vasitəsi" tələb edir
        // (hasPin, VEYA username+hasPassword). Synth actor UI transient-dir —
        // parol/PIN yoxdur, sadəcə səlahiyyət yoxlaması üçün. `hasPin: true`
        // vermək invariantı sxematik təmin edir (real DB-yə yazılmır).
        return new Employee(
            employeeId: _actor.ActorId,
            tenantId: ScopeTenantId,
            position: position,
            name: new EmployeeName("Aktor", "Sessiya"),
            hasPin: true);
    }

    private void Warn(Exception ex, string title)
    {
        _log.LogWarning(ex, title);
        KompasDialog.Show(UserFacingError.Describe(ex), title, MessageBoxButton.OK, MessageBoxImage.Warning);
    }
}

public sealed class RoleRow
{
    public RoleRow(RoleSummary s)
    {
        Position = s.Position;
        Id = s.Position.Id;
        Code = s.Position.Code;
        NameAz = s.Position.NameAz;
        Effective = RoleDisplayName.For(s.Position.EffectiveSystemRole);
        IsSystem = s.Position.IsSystem;
        IsEditable = s.IsEditable;
        FlagCount = s.FlagCount;
        BadgeText = s.Position.IsSystem ? "Sistem" : "Custom";
    }
    public Position Position { get; }
    public Guid Id { get; }
    public string Code { get; }
    public string NameAz { get; }
    public string Effective { get; }
    public bool IsSystem { get; }
    public bool IsEditable { get; }
    public int FlagCount { get; }
    public string BadgeText { get; }
}
