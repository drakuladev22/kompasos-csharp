using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Employees;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using KompasOS.UI.Views.Shared;

namespace KompasOS.UI.Views.Users;

/// <summary>
/// SPEC bölmə 3 / Faza 6 — Yeni işçi yaratma dialoqu. Validation client-side
/// (görsəl geri əlaqə üçün) — HƏQİQİ QAPI <see cref="UserManagementUseCase.CreateEmployeeAsync"/>
/// və <see cref="Employee"/> invariantlarındadır.
/// </summary>
public partial class NewEmployeeWindow : Window
{
    private static readonly Regex PhoneRegex =
        new(@"^\+?\d[\d\s\-]{6,}$", RegexOptions.Compiled);
    private static readonly Regex EmailRegex =
        new(@"^[^@\s]+@[^@\s]+\.[^@\s]+$", RegexOptions.Compiled);

    private readonly UserManagementUseCase _users;
    private readonly IPinHasher _hasher;
    private readonly Guid _tenantId;
    private readonly Employee _actor;

    public Employee? CreatedEmployee { get; private set; }
    public string? GeneratedPin { get; private set; }

    public NewEmployeeWindow(
        UserManagementUseCase users,
        IPinHasher hasher,
        Guid tenantId,
        Employee actor,
        IReadOnlyList<Position> positions,
        IReadOnlyList<StoreChoice> stores)
    {
        InitializeComponent();
        _users = users;
        _hasher = hasher;
        _tenantId = tenantId;
        _actor = actor;

        // Aktordan aşağı sistem rolları + custom rollar (Root-un istisnası ilə).
        var actorRole = actor.Position.EffectiveSystemRole;
        foreach (var p in positions.OrderBy(p => p.Priority).ThenBy(p => p.NameAz))
        {
            if (actorRole != SystemRole.Root && !actor.Position.Outranks(p)) continue;
            // Ad bazadakı xam dəyər deyil («HR_Admin»), oxunaqlı etiketdir — «Vəzifə dəyişdir»
            // ilə eyni mənbə (canlı QA, 2026-09-26).
            PositionBox.Items.Add(new PositionChoice(p, KompasOS.UI.Services.Employees.AssignablePositions.Label(p)));
        }
        foreach (var s in stores) StoreBox.Items.Add(s);
        HirePicker.SelectedDate = DateTime.Today;

        KompasOS.UI.Services.WindowOwnerHelper.SetOwnerToMainWindow(this);
    }

    private void OnFieldChanged(object sender, EventArgs e) => Revalidate();
    private void OnPositionChanged(object sender, EventArgs e) => Revalidate();

    private (bool Ok, string? Error) Validate()
    {
        var first = FirstNameBox.Text?.Trim() ?? string.Empty;
        var last = LastNameBox.Text?.Trim() ?? string.Empty;
        if (first.Length < 2 || last.Length < 2)
            return (false, "Ad və soyad ən azı 2 simvol olmalıdır.");

        var phone = PhoneBox.Text?.Trim() ?? string.Empty;
        if (phone.Length > 0 && !PhoneRegex.IsMatch(phone))
            return (false, "Telefon formatı yanlışdır (məs. +994551234567).");

        var email = EmailBox.Text?.Trim();
        if (!string.IsNullOrEmpty(email) && !EmailRegex.IsMatch(email))
            return (false, "E-poçt formatı yanlışdır.");

        if (PositionBox.SelectedItem is not PositionChoice)
            return (false, "Vəzifə seçilməlidir.");

        return (true, null);
    }

    private void Revalidate()
    {
        var (ok, err) = Validate();
        CreateButton.IsEnabled = ok;
        ValidationText.Text = err ?? string.Empty;
    }

    private async void Create_Click(object sender, RoutedEventArgs e)
    {
        // Y-17 sinfi: `async void` handler-i tam əhatə olunur. `Validate()` və `DialogResult`
        // setter-i əvvəl mövcud `try`-dan KƏNARDA idi; `DialogResult` pəncərə `ShowDialog`
        // ilə açılmayıbsa istisna atır və bu, prosesi öldürərdi.
        try
        {
            await CreateAsync();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Trace.WriteLine($"[NewEmployeeWindow.Create_Click] {ex}");
            try { ValidationText.Text = "Yaratma gözlənilmədən dayandı."; } catch { /* vizual ağac söküldü */ }
        }
    }

    private async Task CreateAsync()
    {
        var (ok, err) = Validate();
        if (!ok)
        {
            ValidationText.Text = err;
            return;
        }

        CreateButton.IsEnabled = false;
        try
        {
            var position = ((PositionChoice)PositionBox.SelectedItem!).Position;
            var storeId = (StoreBox.SelectedItem as StoreChoice)?.Id;
            var name = new EmployeeName(FirstNameBox.Text!.Trim(), LastNameBox.Text!.Trim());
            var pin = GenerateSecurePin();
            // Auth #1 fix: Hash artıq sinxron config yükləmir — pepper-in yüklü olduğuna
            // əmin ol (idempotent, adətən açılışda onsuz da tamamlanıb).
            await _hasher.PreloadAsync();
            var pinHash = _hasher.Hash(pin);

            var draft = new EmployeeDraft(
                EmployeeId: Guid.NewGuid(),
                Position: position,
                Name: name,
                StoreId: storeId,
                Username: null,
                NotificationEmail: string.IsNullOrWhiteSpace(EmailBox.Text) ? null : EmailBox.Text.Trim(),
                HireDate: HirePicker.SelectedDate is { } h ? DateOnly.FromDateTime(h) : null,
                DateOfBirth: DobPicker.SelectedDate is { } d ? DateOnly.FromDateTime(d) : null);

            CreatedEmployee = await _users.CreateEmployeeAsync(
                _tenantId, _actor, draft, initialPasswordHash: null, initialPinHash: pinHash);
            GeneratedPin = pin;

            KompasDialog.Show(
                $"«{CreatedEmployee.FullName}» yaradıldı.\n\n" +
                $"Müvəqqəti PIN: {pin}\n\n" +
                "Bu PIN yalnız BİR DƏFƏ göstərilir. İşçiyə şifahi/etibarlı kanal ilə çatdırın; " +
                "işçi ilk girişdə dəyişməlidir.",
                "İşçi yaradıldı — PIN-i qeyd edin",
                MessageBoxButton.OK, MessageBoxImage.Information);

            DialogResult = true;
        }
        catch (Exception ex)
        {
            // PENTEST FIX F-1: exception mətni birbaşa MessageBox-a atılırdı — SQL/stack izləri
            // aşağı-icazəli operator ekranında görünürdü. İndi ümumi mesaj göstərilir; texniki
            // detal Serilog-a düşür (log fayla operator əli çatmır).
            System.Diagnostics.Trace.WriteLine($"[NewEmployeeWindow.Create] {ex}");
            ValidationText.Text = "Yaratma uğursuz oldu. Ətraflı üçün texniki loga bax.";
            KompasDialog.Show("Yaratma uğursuz oldu. Sistem administratoru ilə əlaqə saxla.",
                "Yaratma uğursuz oldu",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            CreateButton.IsEnabled = true;
        }
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;

    private static string GenerateSecurePin()
    {
        // 4 rəqəmli PIN — kriptoqrafik təsadüfi (System.Random deyil).
        var buf = new byte[4];
        System.Security.Cryptography.RandomNumberGenerator.Fill(buf);
        var value = (BitConverter.ToUInt32(buf, 0)) % 10000u;
        return value.ToString("D4");
    }

    public static async Task<(Employee? Employee, string? Pin)> PromptAsync(
        UserManagementUseCase users,
        IPinHasher hasher,
        IPositionRepository positions,
        IStoreRepository storeRepository,
        Guid tenantId,
        Employee actor)
    {
        var scope = KompasOS.Core.Domain.Auth.TenantScope.Create(tenantId);
        var positionList = await positions.ListForTenantAsync(scope);
        // Filiallar REYESTRDƏN, adları ilə. Əvvəl siyahı mövcud işçilərin store_id-lərindən
        // qurulurdu: GUID parçası görünür («DFE1B31D»), işçisi olmayan yeni filial isə
        // ümumiyyətlə seçilə bilmirdi — yəni yeni filiala ilk işçini yazmaq mümkün deyildi
        // (canlı QA, 2026-09-26). Yalnız aktiv filiallar: bağlanmış filiala işçi yazılmır.
        var stores = (await storeRepository.ListAsync(scope, includeInactive: false))
            .Select(s => new StoreChoice(s.Id, s.Name))
            .OrderBy(s => s.Label, StringComparer.CurrentCultureIgnoreCase)
            .ToList();

        var win = new NewEmployeeWindow(users, hasher, tenantId, actor, positionList, stores);
        if (win.ShowDialog() == true)
            return (win.CreatedEmployee, win.GeneratedPin);
        return (null, null);
    }
}

/// <summary>Mağaza seçimi — filial reyestrindən (<see cref="IStoreRepository"/>), adı ilə.</summary>
public sealed record StoreChoice(Guid Id, string Label)
{
    public override string ToString() => Label;
}

/// <summary>Vəzifə seçimi — oxunaqlı etiketlə (<c>AssignablePositions.Label</c>).</summary>
public sealed record PositionChoice(Position Position, string Label)
{
    public override string ToString() => Label;
}
