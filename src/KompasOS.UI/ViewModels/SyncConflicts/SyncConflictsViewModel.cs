using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Threading.Tasks;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.SyncConflicts;
using KompasOS.Core.UseCases;
using KompasOS.UI.Services;
using KompasOS.UI.Views.Shared;
using Microsoft.Extensions.Logging;

namespace KompasOS.UI.ViewModels.SyncConflicts;

/// <summary>
/// SPEC bölmə 5 — offline sinxronizasiya konfliktlərinin HR Admin tərəfindən manual həlli.
/// <para>
/// <b>Qapı — <see cref="Permission.CanResolveSyncConflicts"/>:</b> SEC-018-də ayrıca flag
/// yaradıldı və Store Manager-ə STRUKTUR olaraq verilə BİLMİR (bax use case başlığı).
/// </para>
/// <para>
/// <b>Üç seçim:</b> «Local qaldı» (yerli versiya hədəf sətrə tətbiq edilir), «Server qaldı»
/// (boş əməliyyat — hədəfdə onsuz da uzaq versiya durur), «Merged (manual_correction)»
/// (birləşdirmə ƏL İLƏ aparıldı — audit sətrində açıq iş görünür).
/// <c>audit_logs</c> APPEND-ONLY olduğu üçün «Local qaldı» seçimi orada aktiv OLMUR.
/// </para>
/// </summary>
public partial class SyncConflictsViewModel : ObservableObject
{
    private readonly SyncConflictsUseCase _uc;
    private readonly ICurrentActorContext _actor;
    private readonly ILogger<SyncConflictsViewModel> _log;

    public ObservableCollection<SyncConflictRowViewModel> Conflicts { get; } = new();

    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string? _statusMessage;
    [ObservableProperty] private SyncConflictRowViewModel? _selectedConflict;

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

    public bool CanResolve =>
        _actor.HasPermission(Permission.CanResolveSyncConflicts);

    public SyncConflictsViewModel(
        SyncConflictsUseCase uc,
        ICurrentActorContext actor,
        ILogger<SyncConflictsViewModel> log)
    {
        _uc = uc; _actor = actor; _log = log;
    }

    public async Task LoadAsync()
    {
        try
        {
            IsBusy = true;
            StatusMessage = "Konfliktlər yüklənir…";
            Conflicts.Clear();

            if (!CanResolve)
            {
                StatusMessage = "«Sinxronizasiya konfliktini həll et» səlahiyyəti yoxdur.";
                return;
            }

            var items = await _uc.InboxAsync(ScopeTenantId, _actor.ActorId);
            foreach (var it in items) Conflicts.Add(new SyncConflictRowViewModel(it));
            StatusMessage = Conflicts.Count > 0
                ? $"{Conflicts.Count} açıq konflikt — audit-kritik olanlar əvvəldədir."
                : "Açıq konflikt yoxdur.";
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Konfliktlər yüklənmədi");
            StatusMessage = "Xəta: log-a baxın.";
        }
        finally { IsBusy = false; }
    }

    [RelayCommand] private Task RefreshAsync() => LoadAsync();

    [RelayCommand] private Task KeepLocalAsync(SyncConflictRowViewModel? row) =>
        ResolveAsync(row, ConflictResolution.KeptLocal);

    [RelayCommand] private Task KeepRemoteAsync(SyncConflictRowViewModel? row) =>
        ResolveAsync(row, ConflictResolution.KeptRemote);

    [RelayCommand] private Task MergeAsync(SyncConflictRowViewModel? row) =>
        ResolveAsync(row, ConflictResolution.Merged);

    private async Task ResolveAsync(SyncConflictRowViewModel? row, ConflictResolution resolution)
    {
        var target = row ?? SelectedConflict;
        if (target is null || !CanResolve) return;

        if (resolution.RequiresTargetWrite() && target.IsAppendOnly)
        {
            KompasDialog.Show(
                $"«{target.TableName}» append-only cədvəldir — «Local qaldı» seçimi tətbiq edilə bilməz.",
                "Yoxlama", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var reason = ReasonInputWindow.Prompt(
            $"Həll: {resolution.LabelAz()}",
            $"«{target.TableName}» / {target.RecordId} — həll qeydi " +
            $"(min. {SyncConflict.MinNoteLength} simvol). Bu qeyd audit sətrində qalır:",
            SyncConflict.MinNoteLength,
            hint: "Həll qeydi");
        if (reason is null) return;

        try
        {
            IsBusy = true;
            var result = await _uc.ResolveAsync(
                _actor.CurrentStoreScope, conflictStoreId: null,
                ScopeTenantId, _actor.ActorId, target.Id, resolution, reason);
            StatusMessage = result.ManualCorrectionRequired
                ? $"«{target.TableName}»/{target.RecordId} birləşmə üçün işarələndi — manual düzəliş DAVAM edir."
                : $"«{target.TableName}»/{target.RecordId} bağlandı: {resolution.LabelAz()}.";
            await LoadAsync();
        }
        catch (Exception ex) { HandleError("Həll", ex); }
        finally { IsBusy = false; }
    }

    private void HandleError(string action, Exception ex)
    {
        _log.LogWarning(ex, "Konflikt həlli uğursuz: {Action}", action);
        KompasDialog.Show(UserFacingError.Describe(ex), $"{action} uğursuz oldu", MessageBoxButton.OK, MessageBoxImage.Warning);
    }
}

public sealed class SyncConflictRowViewModel
{
    public SyncConflictRowViewModel(SyncConflict c)
    {
        _c = c;
        DifferingFieldsText = string.Join(", ", c.DifferingFields());
    }

    private readonly SyncConflict _c;

    public Guid Id => _c.Id;
    public string TableName => _c.TableName;
    public string RecordId => _c.RecordId;
    public DateTimeOffset DetectedAt => _c.DetectedAt;
    public bool IsAuditCritical => _c.IsAuditCritical;
    public bool IsAppendOnly => _c.IsAppendOnly;
    public string DifferingFieldsText { get; }

    public IReadOnlyList<KeyValueRow> LocalRows => Flatten(_c.LocalVersion, _c.RemoteVersion, showLocal: true);
    public IReadOnlyList<KeyValueRow> RemoteRows => Flatten(_c.LocalVersion, _c.RemoteVersion, showLocal: false);

    private static IReadOnlyList<KeyValueRow> Flatten(
        IReadOnlyDictionary<string, object?> local,
        IReadOnlyDictionary<string, object?> remote,
        bool showLocal)
    {
        var keys = new HashSet<string>(local.Keys);
        keys.UnionWith(remote.Keys);
        var list = new List<KeyValueRow>();
        foreach (var k in keys)
        {
            var lv = local.TryGetValue(k, out var l) ? l : null;
            var rv = remote.TryGetValue(k, out var r) ? r : null;
            var value = showLocal ? lv : rv;
            var differs = !Equals(lv, rv);
            list.Add(new KeyValueRow(k, value?.ToString() ?? "—", differs));
        }
        list.Sort((a, b) => StringComparer.Ordinal.Compare(a.Key, b.Key));
        return list;
    }
}

public sealed record KeyValueRow(string Key, string DisplayValue, bool IsDifferent);
