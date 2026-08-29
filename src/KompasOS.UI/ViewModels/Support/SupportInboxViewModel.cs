using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KompasOS.Core.Domain.Developer;
using KompasOS.Core.Domain.Support;
using KompasOS.Core.UseCases;
using KompasOS.UI.LocalAdapters;
using KompasOS.UI.Services;
using KompasOS.UI.Views.Shared;
using Microsoft.Extensions.Logging;

namespace KompasOS.UI.ViewModels.Support;

/// <summary>
/// HR/Root üçün Support Inbox — CHAT-1 hazırlayıcı tərəfi.
/// <para>
/// SLA hesabı <see cref="DeveloperConsoleUseCase.BuildInbox"/> üzərindən keçir — «diqqət tələb
/// edən» müraciətlər siyahının başında görünsün. Status keçidi əsl
/// <see cref="SupportChatUseCase.SetStatusAsync"/>-dan gedir; cavab yazma modalı hələ
/// UI-tərəf stub üzərindən yazır (Core-a hazırlayıcı-tərəf «reply» use-case-i əlavə edilənədək).
/// </para>
/// </summary>
public partial class SupportInboxViewModel : ObservableObject
{
    private readonly ISupportInboxSource _source;
    private readonly SupportChatUseCase _chat;
    private readonly DeveloperConsoleUseCase _console;
    private readonly ICurrentActorContext _actor;
    private readonly ILogger<SupportInboxViewModel> _log;

    public ObservableCollection<InboxRowViewModel> Rows { get; } = new();
    public ObservableCollection<SupportMessageViewModel> Messages { get; } = new();

    public IReadOnlyList<SupportChannel?> ChannelOptions { get; } = new SupportChannel?[]
    {
        null, SupportChannel.Technical, SupportChannel.Internal
    };
    public IReadOnlyList<SupportTicketStatus?> StatusOptions { get; } = new SupportTicketStatus?[]
    {
        null, SupportTicketStatus.Open, SupportTicketStatus.Waiting,
        SupportTicketStatus.Resolved, SupportTicketStatus.Closed
    };

    [ObservableProperty] private SupportChannel? _channelFilter;
    [ObservableProperty] private SupportTicketStatus? _statusFilter = SupportTicketStatus.Open;
    [ObservableProperty] private InboxRowViewModel? _selected;
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string? _statusMessage;
    [ObservableProperty] private string _selectedSubject = string.Empty;

    public Guid ScopeTenantId { get; set; } = Guid.Empty;

    public SupportInboxViewModel(
        ISupportInboxSource source,
        SupportChatUseCase chat,
        DeveloperConsoleUseCase console,
        ICurrentActorContext actor,
        ILogger<SupportInboxViewModel> log)
    {
        _source = source;
        _chat = chat;
        _console = console;
        _actor = actor;
        _log = log;
    }

    public Task LoadAsync() => RefreshAsync();

    [RelayCommand]
    private async Task RefreshAsync()
    {
        try
        {
            IsBusy = true;
            StatusMessage = "Müraciətlər yüklənir…";
            var records = await _source.ListAsync(ScopeTenantId, ChannelFilter, StatusFilter);
            var views = _console.BuildInbox(records, DateTimeOffset.UtcNow);
            Rows.Clear();
            foreach (var v in views)
                Rows.Add(new InboxRowViewModel(v));
            StatusMessage = $"{Rows.Count} müraciət ({Rows.Count(r => r.NeedsAttention)}-i diqqət tələb edir).";
            if (Selected is null || !Rows.Any(r => r.TicketId == Selected.TicketId))
                Selected = Rows.FirstOrDefault();
            await LoadMessagesAsync();
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Support inbox yüklənmədi");
            StatusMessage = $"Xəta: {ex.Message}";
        }
        finally { IsBusy = false; }
    }

    partial void OnSelectedChanged(InboxRowViewModel? value)
    {
        _ = LoadMessagesAsync();
    }

    partial void OnChannelFilterChanged(SupportChannel? value) => _ = RefreshAsync();
    partial void OnStatusFilterChanged(SupportTicketStatus? value) => _ = RefreshAsync();

    private async Task LoadMessagesAsync()
    {
        Messages.Clear();
        if (Selected is null) { SelectedSubject = string.Empty; return; }
        SelectedSubject = Selected.Subject;
        if (!Guid.TryParse(Selected.TicketId, out var guid)) return;
        var msgs = await _source.MessagesAsync(guid);
        foreach (var m in msgs.OrderBy(m => m.CreatedAt))
            Messages.Add(new SupportMessageViewModel(m));
    }

    [RelayCommand]
    private async Task ReplyAsync()
    {
        if (Selected is null || !Guid.TryParse(Selected.TicketId, out var guid)) return;
        var body = ReasonInputWindow.Prompt(
            "Cavab yaz",
            $"«{Selected.Subject}» müraciətinə cavab (ən az 2 simvol).",
            2);
        if (string.IsNullOrWhiteSpace(body)) return;
        try
        {
            await _source.AppendReplyAsync(guid, _actor.ActorId, body);
            StatusMessage = "Cavab əlavə edildi.";
            await LoadMessagesAsync();
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Cavab əlavə edilmədi");
            StatusMessage = $"Xəta: {ex.Message}";
        }
    }

    [RelayCommand]
    private async Task MarkResolvedAsync() => await SetStatusAsync(SupportTicketStatus.Resolved);

    [RelayCommand]
    private async Task MarkClosedAsync() => await SetStatusAsync(SupportTicketStatus.Closed);

    [RelayCommand]
    private async Task ReopenAsync() => await SetStatusAsync(SupportTicketStatus.Open);

    private async Task SetStatusAsync(SupportTicketStatus target)
    {
        if (Selected is null || !Guid.TryParse(Selected.TicketId, out var guid)) return;
        try
        {
            var result = await _chat.SetStatusAsync(ScopeTenantId, _actor.ActorId, guid, target);
            switch (result.Outcome)
            {
                case SupportChatOutcome.Ok:
                    StatusMessage = $"Status dəyişdirildi: {target}";
                    await RefreshAsync();
                    break;
                case SupportChatOutcome.InvalidState:
                    StatusMessage = $"Bu keçid icazə verilmir ({Selected.StatusAz} → {target}).";
                    break;
                case SupportChatOutcome.NotFound:
                    StatusMessage = "Müraciət tapılmadı.";
                    break;
                default:
                    StatusMessage = $"Nəticə: {result.Outcome}";
                    break;
            }
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Status dəyişikliyi uğursuz");
            StatusMessage = $"Xəta: {ex.Message}";
        }
    }
}

public sealed class InboxRowViewModel
{
    public InboxRowViewModel(TicketView v)
    {
        View = v;
        TicketId = v.Record.TicketId;
        Subject = v.Record.Subject;
        TenantName = v.Record.TenantName;
        CreatedText = v.Record.CreatedAt.LocalDateTime.ToString("MM-dd HH:mm");
        AgeText = $"{v.AgeHours:F1} saat";
        NeedsAttention = v.NeedsAttention;
        SlaText = $"Cavab: {v.ResponseSla.LabelAz()} • Həll: {v.ResolutionSla.LabelAz()}";
        StatusAz = v.Record.Status;
        AttentionBadge = v.NeedsAttention ? "State.Danger" : "State.Success";
    }
    public TicketView View { get; }
    public string TicketId { get; }
    public string Subject { get; }
    public string TenantName { get; }
    public string CreatedText { get; }
    public string AgeText { get; }
    public bool NeedsAttention { get; }
    public string SlaText { get; }
    public string StatusAz { get; }
    public string AttentionBadge { get; }
}

public sealed class SupportMessageViewModel
{
    public SupportMessageViewModel(SupportMessage m)
    {
        Message = m;
        WhenText = m.CreatedAt.LocalDateTime.ToString("MM-dd HH:mm");
        AlignRight = m.IsFromDeveloper;
        Author = m.IsFromDeveloper ? "Dəstək" : (m.FromTelegram ? "Telegram" : "İşçi");
    }
    public SupportMessage Message { get; }
    public string WhenText { get; }
    public bool AlignRight { get; }
    public string Author { get; }
}
