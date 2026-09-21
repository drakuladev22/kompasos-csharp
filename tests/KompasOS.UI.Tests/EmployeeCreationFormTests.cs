using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Benchmarks;
using KompasOS.Core.Domain.Employees;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using KompasOS.UI.Services;
using KompasOS.UI.Services.Employees;
using KompasOS.UI.ViewModels;
using KompasOS.UI.ViewModels.Employees;
using Microsoft.Extensions.Logging.Abstractions;

namespace KompasOS.UI.Tests;

/// <summary>
/// «Yeni işçi» forması.
///
/// <para>
/// <b>NİYƏ BU TESTLƏR VAR:</b> düymə VARDI, forma YOX — <c>CreateEmployee</c> yalnız
/// «hələ hazır deyil» mesajı göstərirdi, yəni vendor sistemə işçi ƏLAVƏ EDƏ BİLMİRDİ.
/// İndi forma real <c>UserManagementUseCase.CreateEmployeeAsync</c>-ə gedir; aşağıdakılar
/// məhz UI-ın öz öhdəliyini qoruyur:
/// </para>
/// <list type="bullet">
/// <item>səhv doldurulmuş forma istifadəçiyə SƏBƏBİ deyir (sükutla heç nə etməyən düymə yox);</item>
/// <item>ləğv HEÇ NƏ yaratmır və siyahını yeniləmir;</item>
/// <item>açıq mətn PIN/şifrə use case sərhədini KEÇMİR — yalnız hash ötürülür;</item>
/// <item>domen rəddi (Azərbaycan dilində) olduğu kimi görünür, texniki istisna isə
///       SQL/stack sızdırmır (pentest tapıntısı F-1).</item>
/// </list>
/// </summary>
public class EmployeeCreationFormTests
{
    private static readonly Guid TenantId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid StoreId = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid ReferrerId = Guid.Parse("55555555-5555-5555-5555-555555555555");

    // ─────────────── validasiya ───────────────

    [Fact]
    public async Task A_missing_name_is_explained_and_nothing_is_created()
    {
        var vm = await NewFormAsync(out var port);
        vm.FirstName = "A";
        vm.LastName = "Məmmədov";

        await vm.SaveCommand.ExecuteAsync(null);

        Assert.Contains("ən azı 2 simvol", vm.ErrorMessage, StringComparison.Ordinal);
        Assert.Empty(port.Created);
    }

    [Fact]
    public async Task A_missing_position_is_explained()
    {
        var vm = await NewFormAsync(out var port);
        vm.SelectedPosition = null;

        await vm.SaveCommand.ExecuteAsync(null);

        Assert.Contains("Vəzifə seçilməlidir", vm.ErrorMessage, StringComparison.Ordinal);
        Assert.Empty(port.Created);
    }

    /// <summary>
    /// <c>Employee.AssertHasAuthenticationMethod</c> (DB: <c>chk_employee_auth</c>) — kredensialsız
    /// işçi YARADILA BİLMƏZ. İstifadəçi bunu server rəddindən yox, DƏRHAL öyrənməlidir.
    /// </summary>
    [Fact]
    public async Task Without_any_credential_the_domain_invariant_is_explained_before_the_call()
    {
        var vm = await NewFormAsync(out var port);
        vm.PinProvider = () => string.Empty;
        vm.PasswordProvider = () => string.Empty;

        await vm.SaveCommand.ExecuteAsync(null);

        Assert.Contains("ən azı bir autentifikasiya vasitəsi", vm.ErrorMessage, StringComparison.Ordinal);
        Assert.Empty(port.Created);
    }

    [Fact]
    public async Task A_password_without_a_username_is_refused()
    {
        var vm = await NewFormAsync(out var port);
        vm.PinProvider = () => string.Empty;
        vm.PasswordProvider = () => "Güclü1!parol";
        vm.Username = "   ";

        await vm.SaveCommand.ExecuteAsync(null);

        Assert.Contains("istifadəçi adı", vm.ErrorMessage, StringComparison.Ordinal);
        Assert.Empty(port.Created);
    }

    [Fact]
    public async Task A_non_numeric_pin_is_refused()
    {
        var vm = await NewFormAsync(out var port);
        vm.PinProvider = () => "12a4";

        await vm.SaveCommand.ExecuteAsync(null);

        Assert.Contains("rəqəm", vm.ErrorMessage, StringComparison.Ordinal);
        Assert.Empty(port.Created);
    }

    [Fact]
    public async Task A_too_short_pin_is_refused()
    {
        var vm = await NewFormAsync(out var port);
        vm.PinProvider = () => "12";

        await vm.SaveCommand.ExecuteAsync(null);

        Assert.Contains("rəqəm", vm.ErrorMessage, StringComparison.Ordinal);
        Assert.Empty(port.Created);
    }

    /// <summary>Şifrə siyasəti mətnini istifadəçi GÖRÜR (hansı tələb pozulub).</summary>
    [Fact]
    public async Task A_weak_password_is_refused_with_the_policy_text()
    {
        var vm = await NewFormAsync(out var port);
        vm.PinProvider = () => string.Empty;
        vm.PasswordProvider = () => "qisa";
        vm.Username = "aysel";

        await vm.SaveCommand.ExecuteAsync(null);

        Assert.Contains("Şifrə tələblərə cavab vermir", vm.ErrorMessage, StringComparison.Ordinal);
        Assert.Empty(port.Created);
    }

    [Fact]
    public async Task An_invalid_notification_email_is_refused()
    {
        var vm = await NewFormAsync(out var port);
        vm.NotificationEmail = "ad-sirket.az";

        await vm.SaveCommand.ExecuteAsync(null);

        Assert.Contains("E-poçt formatı", vm.ErrorMessage, StringComparison.Ordinal);
        Assert.Empty(port.Created);
    }

    // ─────────────── uğurlu yol ───────────────

    /// <summary>
    /// Vəzifə və mağaza SİYAHIDAN gəlir — sərbəst mətn yoxdur. Draft məhz seçilmiş
    /// obyektlərin identifikatorlarını daşımalıdır.
    /// </summary>
    [Fact]
    public async Task A_valid_form_builds_a_draft_from_the_selected_list_items()
    {
        var vm = await NewFormAsync(out var port);
        vm.FirstName = "  Aysel ";
        vm.LastName = "Məmmədova";
        vm.SelectedStore = vm.Stores.Single(s => s.Id == StoreId);
        vm.SelectedReferrer = vm.Referrers.Single(r => r.Id == ReferrerId);
        vm.NotificationEmail = " aysel@sirket.az ";
        vm.HireDate = new DateTime(2026, 9, 1);
        vm.DateOfBirth = new DateTime(2000, 3, 14);

        await vm.SaveCommand.ExecuteAsync(null);

        Assert.Null(vm.ErrorMessage);
        var draft = Assert.Single(port.Created).Draft;
        Assert.Equal("Aysel", draft.Name.FirstName);
        Assert.Equal("Məmmədova", draft.Name.LastName);
        Assert.Equal(vm.SelectedPosition!.Position.Id, draft.Position.Id);
        Assert.Equal(StoreId, draft.StoreId);
        Assert.Equal(ReferrerId, draft.ReferredByEmployeeId);
        Assert.Equal("aysel@sirket.az", draft.NotificationEmail);
        Assert.Equal(new DateOnly(2026, 9, 1), draft.HireDate);
        Assert.Equal(new DateOnly(2000, 3, 14), draft.DateOfBirth);
    }

    /// <summary>Boş opsional sahələr <c>""</c> deyil <c>null</c> getməlidir — DB-də boş sətir
    /// «dəyər var» kimi görünərdi (unikal indeks/validasiya üçün fərqi var).</summary>
    [Fact]
    public async Task Blank_optional_fields_are_sent_as_null_not_empty_text()
    {
        var vm = await NewFormAsync(out var port);
        vm.Username = "   ";
        vm.NotificationEmail = "";
        vm.SelectedStore = null;
        vm.SelectedReferrer = null;
        vm.ScheduledDeactivationDate = null;

        await vm.SaveCommand.ExecuteAsync(null);

        var draft = Assert.Single(port.Created).Draft;
        Assert.Null(draft.Username);
        Assert.Null(draft.NotificationEmail);
        Assert.Null(draft.StoreId);
        Assert.Null(draft.ReferredByEmployeeId);
        Assert.Null(draft.ScheduledDeactivationDate);
    }

    // ─────────────── kredensial ───────────────

    /// <summary>
    /// AÇIQ MƏTN PIN use case sərhədini KEÇMİR. Bu, formanın ən həssas öhdəliyidir:
    /// draft DB-yə gedir, hash isə ayrıca sütuna — açıq PIN heç birində olmamalıdır.
    /// </summary>
    [Fact]
    public async Task The_plaintext_pin_never_crosses_the_use_case_boundary()
    {
        var vm = await NewFormAsync(out var port);
        vm.PinProvider = () => "4731";

        await vm.SaveCommand.ExecuteAsync(null);

        var call = Assert.Single(port.Created);
        Assert.NotNull(call.PinHash);
        Assert.NotEqual("4731", call.PinHash);
        Assert.StartsWith(FakePinHasher.Prefix, call.PinHash, StringComparison.Ordinal);
        Assert.DoesNotContain("4731", call.PinHash, StringComparison.Ordinal);
        // Ekranda qalan mətnlərdə də olmamalıdır.
        Assert.DoesNotContain("4731", vm.StatusMessage ?? string.Empty, StringComparison.Ordinal);
        Assert.DoesNotContain("4731", vm.ErrorMessage ?? string.Empty, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_plaintext_password_never_crosses_the_use_case_boundary()
    {
        var vm = await NewFormAsync(out var port);
        vm.PinProvider = () => string.Empty;
        vm.PasswordProvider = () => "Güclü1!parol";
        vm.Username = "aysel";

        await vm.SaveCommand.ExecuteAsync(null);

        var call = Assert.Single(port.Created);
        Assert.Null(call.PinHash);
        Assert.NotNull(call.PasswordHash);
        Assert.DoesNotContain("Güclü1!parol", call.PasswordHash, StringComparison.Ordinal);
        Assert.StartsWith(FakePinHasher.Prefix, call.PasswordHash, StringComparison.Ordinal);
    }

    /// <summary>
    /// Pepper açılışda yüklənir; <c>Hash</c> sinxrondur. Preload çağırılmasa
    /// sinxron metodun içində sync-over-async blok yaranır (Python-era donma sinfi).
    /// </summary>
    [Fact]
    public async Task The_pepper_is_preloaded_before_hashing()
    {
        var vm = await NewFormAsync(out _, out var hasher);

        await vm.SaveCommand.ExecuteAsync(null);

        Assert.True(hasher.PreloadedBeforeFirstHash);
    }

    // ─────────────── ləğv ───────────────

    [Fact]
    public async Task Cancelling_creates_nothing_and_asks_the_dialog_to_close()
    {
        var vm = await NewFormAsync(out var port);
        bool? closedWith = null;
        vm.CloseRequested += (_, created) => closedWith = created;

        vm.CancelCommand.Execute(null);

        Assert.Empty(port.Created);
        Assert.False(closedWith);
        Assert.Null(vm.CreatedFullName);
    }

    // ─────────────── xəta idarəetməsi ───────────────

    /// <summary>
    /// Domen rəddi Azərbaycan dilində və məhz istifadəçi üçün yazılıb — ONU GİZLƏTMƏK
    /// istifadəçini «düymə işləmir» vəziyyətində qoyardı.
    /// </summary>
    [Fact]
    public async Task A_permission_refusal_is_shown_verbatim()
    {
        var vm = await NewFormAsync(out var port);
        port.Failure = new UnauthorizedAccessException("«can_manage_employees» səlahiyyəti yoxdur.");

        await vm.SaveCommand.ExecuteAsync(null);

        Assert.Equal("«can_manage_employees» səlahiyyəti yoxdur.", vm.ErrorMessage);
    }

    [Fact]
    public async Task A_domain_rule_refusal_is_shown_verbatim()
    {
        var vm = await NewFormAsync(out var port);
        port.Failure = new InvalidOperationException("Untrusted clock — işçi yaradıla bilməz.");

        await vm.SaveCommand.ExecuteAsync(null);

        Assert.Equal("Untrusted clock — işçi yaradıla bilməz.", vm.ErrorMessage);
    }

    /// <summary>
    /// Gözlənilməyən texniki istisna SQL/stack sızdırmamalıdır (pentest F-1) — amma
    /// ekran da SÜKUTLA qalmamalıdır.
    /// </summary>
    [Fact]
    public async Task An_unexpected_technical_error_is_not_leaked_verbatim()
    {
        var vm = await NewFormAsync(out var port);
        port.Failure = new FormatException(
            "42P01: relation \"kompasos.employees\" does not exist at Npgsql.Command…");

        await vm.SaveCommand.ExecuteAsync(null);

        Assert.NotNull(vm.ErrorMessage);
        Assert.DoesNotContain("kompasos.employees", vm.ErrorMessage, StringComparison.Ordinal);
        Assert.DoesNotContain("Npgsql", vm.ErrorMessage, StringComparison.Ordinal);
        Assert.Contains("texniki", vm.ErrorMessage, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Xəta baş verəndə dialoq BAĞLANMAMALIDIR — istifadəçi düzəliş edə bilməlidir.</summary>
    [Fact]
    public async Task A_failed_save_keeps_the_dialog_open()
    {
        var vm = await NewFormAsync(out var port);
        var closes = 0;
        vm.CloseRequested += (_, _) => closes++;
        port.Failure = new InvalidOperationException("İşçi tapılmadı.");

        await vm.SaveCommand.ExecuteAsync(null);

        Assert.Equal(0, closes);
        Assert.Null(vm.CreatedFullName);
    }

    /// <summary>İki dəfə klik = İKİ işçi olmamalıdır.</summary>
    [Fact]
    public async Task A_second_click_while_saving_is_ignored()
    {
        var vm = await NewFormAsync(out var port);
        port.Gate = new TaskCompletionSource();

        var first = vm.SaveCommand.ExecuteAsync(null);
        await vm.SaveCommand.ExecuteAsync(null); // busy ikən — atılmalıdır
        port.Gate.SetResult();
        await first;

        Assert.Single(port.Created);
    }

    // ─────────────── kataloq yüklənməsi ───────────────

    /// <summary>
    /// Təyin edilə bilən vəzifə yoxdursa forma SƏBƏBİ deyir və «Yarat» işləmir —
    /// əks halda istifadəçi bütün sahələri doldurub sonda izahsız rədd alardı.
    /// </summary>
    [Fact]
    public async Task With_no_assignable_position_the_form_explains_itself_and_blocks_save()
    {
        var port = new RecordingFormPort { Positions = Array.Empty<PositionOption>() };
        var vm = NewViewModel(port, new FakePinHasher());

        await vm.LoadAsync();

        Assert.False(vm.IsCatalogReady);
        Assert.False(vm.SaveCommand.CanExecute(null));
        Assert.Contains("vəzifə yoxdur", vm.ErrorMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_position_catalog_failure_is_shown_and_blocks_save()
    {
        var port = new RecordingFormPort
        {
            PositionFailure = new InvalidOperationException(
                "Şirkət konteksti təyin olunmayıb — yenidən daxil olun."),
        };
        var vm = NewViewModel(port, new FakePinHasher());

        await vm.LoadAsync();

        Assert.False(vm.SaveCommand.CanExecute(null));
        Assert.Contains("Şirkət konteksti təyin olunmayıb", vm.ErrorMessage, StringComparison.Ordinal);
    }

    /// <summary>
    /// Mağaza OPSİONAL sahədir — filial siyahısı gəlməsə də işçi yaradıla bilməlidir.
    /// Səbəb isə gizlədilmir.
    /// </summary>
    [Fact]
    public async Task A_store_catalog_failure_does_not_block_creation()
    {
        var port = new RecordingFormPort
        {
            StoreFailure = new InvalidOperationException("Filial mənbəyi əlçatmazdır."),
        };
        var vm = NewViewModel(port, new FakePinHasher());
        await vm.LoadAsync();
        FillRequiredFields(vm);

        await vm.SaveCommand.ExecuteAsync(null);

        Assert.True(vm.IsCatalogReady);
        Assert.Contains("Filial mənbəyi əlçatmazdır", vm.StoreNotice, StringComparison.Ordinal);
        Assert.Single(port.Created);
    }

    // ─────────────── siyahı ekranı ilə əlaqə ───────────────

    /// <summary>Ləğv → siyahı YENİLƏNMİR, status mətni dəyişmir.</summary>
    [Fact]
    public async Task Cancelling_the_form_does_not_reload_the_list()
    {
        var directory = new FakeDirectory();
        var launcher = new FakeLauncher { Result = null };
        var vm = NewListViewModel(directory, launcher);
        await vm.LoadAsync();
        var statusAfterLoad = vm.StatusMessage;
        var loadsAfterInitial = directory.Loads;

        await vm.CreateEmployeeCommand.ExecuteAsync(null);

        Assert.Equal(loadsAfterInitial, directory.Loads);
        Assert.Equal(statusAfterLoad, vm.StatusMessage);
    }

    [Fact]
    public async Task A_created_employee_reloads_the_list_and_is_named_in_the_status()
    {
        var directory = new FakeDirectory();
        var launcher = new FakeLauncher { Result = "Aysel Məmmədova" };
        var vm = NewListViewModel(directory, launcher);
        await vm.LoadAsync();
        var loadsAfterInitial = directory.Loads;

        await vm.CreateEmployeeCommand.ExecuteAsync(null);

        Assert.Equal(loadsAfterInitial + 1, directory.Loads);
        Assert.Contains("Aysel Məmmədova", vm.StatusMessage, StringComparison.Ordinal);
    }

    /// <summary>Forma açıla bilməsə istifadəçi SƏBƏBİ görür — düymə sükutla ölmür.</summary>
    [Fact]
    public async Task A_launcher_failure_is_shown_to_the_user()
    {
        var launcher = new FakeLauncher
        {
            Failure = new InvalidOperationException(
                "İşçi konkret şirkətə yaradılır — vendor Root sessiyasında əvvəlcə şirkət seçilməlidir."),
        };
        var vm = NewListViewModel(new FakeDirectory(), launcher);

        await vm.CreateEmployeeCommand.ExecuteAsync(null);

        Assert.Contains("vendor Root sessiyasında", vm.StatusMessage, StringComparison.Ordinal);
    }

    /// <summary>
    /// «GÖRMƏK = SƏLAHİYYƏT» — icazəsi olmayan düyməni SÖNÜK görməməlidir, ÜMUMİYYƏTLƏ
    /// görməməlidir (boş vəziyyət kartındakı düymə də daxil).
    /// </summary>
    [Fact]
    public void Without_the_manage_permission_the_create_affordances_do_not_exist()
    {
        var actor = new FakeActor { Permitted = false };
        var vm = NewListViewModel(new FakeDirectory(), new FakeLauncher(), actor);

        Assert.False(vm.CanCreateEmployees);
        Assert.Null(vm.CreateActionText);
        Assert.False(vm.CreateEmployeeCommand.CanExecute(null));
    }

    [Fact]
    public void With_the_manage_permission_the_create_affordances_exist()
    {
        var vm = NewListViewModel(new FakeDirectory(), new FakeLauncher());

        Assert.True(vm.CanCreateEmployees);
        Assert.NotNull(vm.CreateActionText);
        Assert.True(vm.CreateEmployeeCommand.CanExecute(null));
    }

    // ─────────────── qoşqular ───────────────

    private static Task<EmployeeEditViewModel> NewFormAsync(out RecordingFormPort port)
        => NewFormAsync(out port, out _);

    /// <summary>`async` metod `out` parametr qəbul etmir — quraşdırma sinxron, gözləmə ayrıdır.</summary>
    private static Task<EmployeeEditViewModel> NewFormAsync(
        out RecordingFormPort port, out FakePinHasher hasher)
    {
        port = new RecordingFormPort();
        hasher = new FakePinHasher();
        return LoadFormAsync(port, hasher);
    }

    private static async Task<EmployeeEditViewModel> LoadFormAsync(IEmployeeFormPort port, IPinHasher hasher)
    {
        var vm = NewViewModel(port, hasher);
        await vm.LoadAsync();
        FillRequiredFields(vm);
        return vm;
    }

    private static EmployeeEditViewModel NewViewModel(IEmployeeFormPort port, IPinHasher hasher) =>
        new(port, hasher, NullLogger<EmployeeEditViewModel>.Instance);

    /// <summary>Minimal keçərli forma: ad + soyad + (LoadAsync-in seçdiyi vəzifə) + PIN.</summary>
    private static void FillRequiredFields(EmployeeEditViewModel vm)
    {
        vm.FirstName = "Aysel";
        vm.LastName = "Məmmədova";
        vm.PinProvider = () => "4731";
        vm.PasswordProvider = () => string.Empty;
    }

    private static EmployeesListViewModel NewListViewModel(
        IEmployeeDirectory directory, IEmployeeFormLauncher launcher, ICurrentActorContext? actor = null) =>
        new(directory, new NoStoreNames(), actor ?? new FakeActor(), launcher,
            NullLogger<EmployeesListViewModel>.Instance);

    /// <summary>
    /// Filial adı verməyən saxta port. Bu testlər «Mağaza» sütununun MƏTNİ ilə maraqlanmır —
    /// onlar formanın davranışını yoxlayır. Adların özü
    /// <c>EmployeesListStoreNameTests</c>-dədir.
    /// </summary>
    private sealed class NoStoreNames : IBenchmarkMetricProvider
    {
        public Task<IReadOnlyDictionary<Guid, string>> ActiveStoresAsync(
            Guid tenantId, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyDictionary<Guid, string>>(
                new Dictionary<Guid, string>());

        public Task<IReadOnlyDictionary<Guid, double>> MetricValuesAsync(
            Guid tenantId, BenchmarkMetric metric, DateOnly start, DateOnly end,
            CancellationToken ct = default)
            => Task.FromResult<IReadOnlyDictionary<Guid, double>>(
                new Dictionary<Guid, double>());
    }

    /// <summary>
    /// Portu qeydə alan saxta implementasiya. Use case-lərin ÖZ davranışı Core
    /// testlərindədir; burada formanın qabığı yoxlanılır.
    /// </summary>
    private sealed class RecordingFormPort : IEmployeeFormPort
    {
        public List<(EmployeeDraft Draft, string? PasswordHash, string? PinHash)> Created { get; } = new();

        public IReadOnlyList<PositionOption>? Positions { get; set; }
        public Exception? PositionFailure { get; set; }
        public Exception? StoreFailure { get; set; }
        public Exception? Failure { get; set; }

        /// <summary>Qurulubsa yaratma burada gözləyir — busy qorumasını sınamaq üçün.</summary>
        public TaskCompletionSource? Gate { get; set; }

        public Task<IReadOnlyList<PositionOption>> ListAssignablePositionsAsync(CancellationToken ct = default)
        {
            if (PositionFailure is not null) throw PositionFailure;
            IReadOnlyList<PositionOption> fallback = new[]
            {
                new PositionOption(Position.CreateSystemRole(SystemRole.StoreManager)),
                new PositionOption(Position.CreateSystemRole(SystemRole.Seller)),
            };
            return Task.FromResult(Positions ?? fallback);
        }

        public Task<IReadOnlyList<StoreOption>> ListStoresAsync(CancellationToken ct = default)
        {
            if (StoreFailure is not null) throw StoreFailure;
            IReadOnlyList<StoreOption> stores = new[]
            {
                new StoreOption(StoreId, "28 May filialı"),
                new StoreOption(Guid.Parse("33333333-3333-3333-3333-333333333333"), "Nizami filialı"),
            };
            return Task.FromResult(stores);
        }

        public Task<IReadOnlyList<EmployeeOption>> ListReferrersAsync(CancellationToken ct = default)
        {
            IReadOnlyList<EmployeeOption> rows = new[] { new EmployeeOption(ReferrerId, "Rəşad Əliyev") };
            return Task.FromResult(rows);
        }

        public async Task<string> CreateEmployeeAsync(
            EmployeeDraft draft, string? initialPasswordHash, string? initialPinHash,
            CancellationToken ct = default)
        {
            Created.Add((draft, initialPasswordHash, initialPinHash));
            if (Gate is not null) await Gate.Task;
            if (Failure is not null) throw Failure;
            return draft.Name.Full;
        }
    }

    /// <summary>
    /// Hash-i AÇIQ MƏTNDƏN ayırd edilə bilən formaya salır — testlər «sərhəddən hash keçdi,
    /// açıq mətn yox» iddiasını məhz buna görə yoxlaya bilir.
    /// </summary>
    private sealed class FakePinHasher : IPinHasher
    {
        public const string Prefix = "argon2$";

        private bool _preloaded;
        public bool PreloadedBeforeFirstHash { get; private set; } = true;

        public string Hash(string pin)
        {
            if (!_preloaded) PreloadedBeforeFirstHash = false;
            return Prefix + Convert.ToBase64String(Encoding.UTF8.GetBytes(pin));
        }

        public bool Verify(string pin, string hash) => Hash(pin) == hash;
        public bool IsUsingCurrentPepper(string hash) => true;

        public Task PreloadAsync(CancellationToken cancellationToken = default)
        {
            _preloaded = true;
            return Task.CompletedTask;
        }
    }

    private sealed class FakeLauncher : IEmployeeFormLauncher
    {
        public string? Result { get; set; }
        public Exception? Failure { get; set; }

        public Task<string?> ShowCreateAsync(CancellationToken ct = default)
        {
            if (Failure is not null) throw Failure;
            return Task.FromResult(Result);
        }
    }

    private sealed class FakeDirectory : IEmployeeDirectory
    {
        public int Loads { get; private set; }

#pragma warning disable CS0618 // saxta adapter köhnə imzanı realizə edir
        public Task<IReadOnlyList<EmployeeSummary>> ListActiveAsync(CancellationToken cancellationToken = default)
        {
            Loads++;
            IReadOnlyList<EmployeeSummary> rows = new[]
            {
                new EmployeeSummary(Guid.NewGuid(), "Rəşad Əliyev", SystemRole.Seller, "Satıcı", StoreId),
            };
            return Task.FromResult(rows);
        }
#pragma warning restore CS0618
    }

    private sealed class FakeActor : ICurrentActorContext
    {
        public bool Permitted { get; set; } = true;

        public Guid ActorId { get; set; } = Guid.Parse("44444444-4444-4444-4444-444444444444");
        public SystemRole ActorRole { get; set; } = SystemRole.HrAdmin;
#pragma warning disable CS0618 // test scope-u
        public TenantScope CurrentScope { get; } = TenantScope.ForTests(TenantId);
#pragma warning restore CS0618
        public StoreScope CurrentStoreScope => StoreScope.AllStores(CurrentScope);
        public bool IsAuthenticated => true;

        public event EventHandler? AuthChanged { add { } remove { } }

        public void SetAuthenticatedActor(Guid actorId, SystemRole role, TenantScope scope, StoreScope storeScope) { }
        public void SignOut() { }
        public bool HasPermission(Permission permission) => Permitted;
        public void SetOverrides(IReadOnlySet<Permission> granted, IReadOnlySet<Permission> denied) { }
    }
}
