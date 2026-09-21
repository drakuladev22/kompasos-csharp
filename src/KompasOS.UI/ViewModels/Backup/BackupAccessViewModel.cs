using System;
using System.Collections.ObjectModel;
using System.Threading.Tasks;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Backup;
using KompasOS.Core.Domain.Employees;
using KompasOS.Core.UseCases;
using KompasOS.UI.Services;
using KompasOS.UI.Views.Shared;
using Microsoft.Extensions.Logging;

namespace KompasOS.UI.ViewModels.Backup;

/// <summary>
/// SPEC bölmə 7 / Faza 5.1 — Ehtiyat nüsxə/bərpa qapısı. Yalnız Root/CEO görür
/// (<see cref="Permission.CanManageBackups"/> + rol pilləsi <see cref="BackupAccessUseCase"/>-də).
/// <para>
/// <b>«MƏN BƏRPA ETMƏK İSTƏYİRƏM» sabit sətri:</b> istifadəçi bu ifadəni HƏRFİ-HƏRF
/// daxil etməlidir — copy/paste səhvinə qarşı deyil, «yanlış bir düymə basdım» qəza-basılışının
/// (tap-through) qarşısını almaq üçün. UI-də açar ifadə göstərilir; UC son qapıdır (bax
/// <see cref="BackupAccessUseCase.RestoreAsync"/> sinif başlığı).
/// </para>
/// </summary>
public partial class BackupAccessViewModel : ObservableObject
{
    /// <summary>SPEC bölmə 7 sabit təsdiq sətri — hərfi tələb olunur.</summary>
    public const string RestoreConfirmationPhrase = "MƏN BƏRPA ETMƏK İSTƏYİRƏM";

    private readonly BackupAccessUseCase _backups;
    private readonly ICurrentActorContext _actor;
    private readonly ILogger<BackupAccessViewModel> _log;

    public ObservableCollection<BackupRow> Points { get; } = new();

    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string? _statusMessage;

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

    /// <summary>Bərpa hədəf DSN — hazırda ekrandan alınmır (planlaşdırılan gizli parametr).
    /// In-memory operations impl-i onu istifadə etmir; real Postgres impl-i lazım olduqda
    /// burada TextBox əlavə olunacaq.</summary>
    public string TargetDsn { get; set; } = "postgresql://localhost/kompasos_restore";

    public BackupAccessViewModel(
        BackupAccessUseCase backups,
        ICurrentActorContext actor,
        ILogger<BackupAccessViewModel> log)
    {
        _backups = backups;
        _actor = actor;
        _log = log;
    }

    public async Task LoadAsync()
    {
        try
        {
            IsBusy = true;
            StatusMessage = "Bərpa nöqtələri yüklənir…";
            var actor = SynthActor();
            var list = await _backups.RestorePointsAsync(ScopeTenantId, actor);

            Points.Clear();
            foreach (var p in list)
                Points.Add(new BackupRow(p));

            StatusMessage = Points.Count > 0
                ? $"{Points.Count} bərpa nöqtəsi mövcuddur."
                : "Bərpa nöqtəsi yoxdur. «İndi Nüsxə Yarat» ilə manual nüsxə yaradıla bilər.";
        }
        catch (UnauthorizedAccessException ex)
        {
            _log.LogInformation(ex, "Backup ekranına giriş rədd edildi");
            StatusMessage = "İcazə yoxdur: yalnız Root və CEO bu ekranı istifadə edə bilər.";
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Bərpa nöqtələri yüklənmədi");
            StatusMessage = "Xəta: log-a baxın.";
        }
        finally { IsBusy = false; }
    }

    [RelayCommand]
    private Task RefreshAsync() => LoadAsync();

    private bool CanManage() =>
        (_actor.ActorRole == SystemRole.Root || _actor.ActorRole == SystemRole.Ceo)
        && _actor.HasPermission(Permission.CanManageBackups);

    [RelayCommand(CanExecute = nameof(CanManage))]
    private async Task CreateNow()
    {
        var confirm = KompasDialog.Show(
            "İndi manual ehtiyat nüsxə yaradılsın? Planlaşdırılmış gecə nüsxəsindən əlavə olacaq.",
            "İndi Nüsxə Yarat", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No);
        if (confirm != MessageBoxResult.Yes) return;

        try
        {
            IsBusy = true;
            var actor = SynthActor();
            var rec = await _backups.CreateNowAsync(ScopeTenantId, actor);
            // DÜRÜSTLÜK: bu port FİZİKİ nüsxə yaratmır — `SupabaseBackupRepository`
            // yalnız `backup_records` sətri yazır (`storage_ref = "pending://…"`,
            // `checksum = "sha256:pending"`), dump-ı isə ayrıca gecə xidməti götürür.
            // Əvvəlki mətn «Manual nüsxə yaradıldı» idi — müştəri aylarla «hər gecə
            // nüsxəm var» inamı ilə işləyə bilərdi, halbuki fiziki dump olmaya bilər.
            // Data itkisi anında bunu öyrənmək ən bahalı andır.
            StatusMessage =
                $"Nüsxə TƏLƏBİ qeydə alındı ({rec.StorageRef}). " +
                "Fiziki nüsxəni ehtiyat xidməti götürür — bu ekran yalnız izi göstərir. " +
                "Nüsxənin həqiqətən alındığını serverdə təsdiqləyin.";
            await LoadAsync();
        }
        catch (Exception ex) { Warn(ex, "Nüsxə yaratma uğursuz oldu"); }
        finally { IsBusy = false; }
    }

    [RelayCommand(CanExecute = nameof(CanManage))]
    private async Task Restore(BackupRow row)
    {
        if (row is null) return;

        try
        {
            // TƏSDİQ MODALI TRY-IN İÇİNDƏDİR.
            //
            // Əvvəl `Prompt` try-dan ƏVVƏL çağırılırdı. Orada atılan istisna
            // `AsyncRelayCommand`-in davamında dispatcher-ə çıxır və HEÇ KİM tutmur —
            // proqram çökür. Məhz belə baş verdi: `ConfirmRestoreWindow` owner-i özünə
            // təyin edib `ArgumentException` atmışdı və proses ölmüşdü.
            // Modal istifadəçi qarşısındadır, yəni onun uğursuzluğu da EKRANDA
            // görünməlidir, prosesi öldürməməlidir.
            var typed = ConfirmRestoreWindow.Prompt(row, RestoreConfirmationPhrase);
            if (typed is null) return;
            if (!string.Equals(typed, RestoreConfirmationPhrase, StringComparison.Ordinal))
            {
                KompasDialog.Show(
                    $"Təsdiq ifadəsi HƏRFİ-HƏRF «{RestoreConfirmationPhrase}» olmalıdır. Bərpa ləğv edildi.",
                    "Təsdiq uyğun gəlmir", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            IsBusy = true;
            var actor = SynthActor();
            await _backups.RestoreAsync(ScopeTenantId, actor, row.Point.Record, TargetDsn, typed);
            // DÜRÜSTLÜK: `RestoreAsync` yalnız `backup_records`-un `restored_at`/`restored_by`
            // sütunlarını yeniləyir — `pg_restore` icraçısı bu portda YOXDUR (repozitoriyanın
            // öz şərhi: «Real pg_restore icraçısı burada DEYİL»). Əvvəlki mətn «Bərpa
            // tamamlandı» idi: CEO düyməni basır, ekran uğur yazır, bir sətir data belə
            // qayıtmır. Belə mesaj sadəcə səhv deyil — data itkisi anında YANLIŞ inam yaradır.
            StatusMessage =
                $"Bərpa QƏRARI audit izinə yazıldı: {row.LabelAz} → {TargetDsn}. " +
                "DİQQƏT: fiziki bərpa BU EKRANDAN icra OLUNMUR — onu ehtiyat xidməti " +
                "(pg_restore) həyata keçirir. Bərpanın başladığını server tərəfdə təsdiqləyin.";
            await LoadAsync();
        }
        catch (Exception ex) { Warn(ex, "Bərpa uğursuz oldu"); }
        finally { IsBusy = false; }
    }

    private Employee SynthActor()
    {
        var position = Position.CreateSystemRole(_actor.ActorRole);
        // hasPin: true — Employee ctor "hasPin, VEYA username+hasPassword" invariantını
        // sxematik təmin edir; UI transient synth actor real DB-yə yazılmır.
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

public sealed class BackupRow
{
    public BackupRow(RestorePoint p)
    {
        Point = p;
        LabelAz = p.LabelAz;
        SizeText = $"{p.SizeMb} MB";
        TypeText = p.Record.BackupType == BackupType.Manual ? "Manual" : "Gecə";
        StorageRef = p.Record.StorageRef;
        IsExpired = p.IsExpired;
        StatusText = p.IsExpired ? "Müddəti bitib" : "Bərpa üçün açıq";
    }
    public RestorePoint Point { get; }
    public string LabelAz { get; }
    public string SizeText { get; }
    public string TypeText { get; }
    public string StorageRef { get; }
    public bool IsExpired { get; }
    public string StatusText { get; }
}
