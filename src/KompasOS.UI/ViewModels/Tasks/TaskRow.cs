using System;
using System.Collections.Generic;
using System.Globalization;
using KompasOS.Core.Domain.Tasks;
using KompasOS.UI.Controls.HaulixShell;
using DomainTaskStatus = KompasOS.Core.Domain.Tasks.TaskStatus;
using TaskEntity = KompasOS.Core.Domain.Tasks.TaskItem;

namespace KompasOS.UI.ViewModels.Tasks;

/// <summary>
/// Tapşırıq aqreqatının EKRAN forması — həm filial lövhəsi, həm təsdiq növbəsi eyni sətri
/// işlədir ki, bir tapşırıq iki ekranda fərqli oxunmasın.
/// <para>
/// <b>Aqreqatın özü XAML-a bağlanmır:</b> <see cref="TaskEntity"/> dəyişkən vəziyyət maşınıdır
/// və binding vasitəsilə oxunması UI-ı domen keçidlərinə bağlayardı.
/// </para>
/// </summary>
public sealed class TaskRow
{
    /// <param name="now">
    /// TƏSDİQLƏNMİŞ server vaxtı; <c>null</c> olduqda gecikmə bəzəyi GÖSTƏRİLMİR.
    /// <para>
    /// <b>Niyə <c>DateTimeOffset.UtcNow</c> DEYİL:</b> «vaxtı keçib» nişanı işçinin əleyhinə
    /// oxunan bir iddiadır. Terminalın saatı yanlışdırsa, vaxtında görülmüş iş gecikmiş kimi
    /// görünərdi. Saat etibarsız olduqda nişan sadəcə çəkilmir — statusun özü
    /// (<see cref="DomainTaskStatus.Overdue"/>) planlayıcının yazdığı fakt kimi qalır.
    /// </para>
    /// </param>
    public TaskRow(
        TaskEntity task,
        Func<Guid, string> employeeNameOf,
        Func<Guid, string> storeNameOf,
        DateTimeOffset? now)
    {
        Id = task.Id;
        Title = task.Title;
        Description = task.Description;
        HasDescription = Description.Length > 0;

        StatusLabel = task.StatusLabelAz;
        StatusKind = KindOf(task.Status);

        PriorityLabel = task.Priority switch
        {
            TaskPriority.Low => "Aşağı prioritet",
            TaskPriority.High => "Yüksək prioritet",
            _ => "Normal prioritet",
        };
        IsHighPriority = task.Priority == TaskPriority.High;

        AssigneeName = employeeNameOf(task.AssigneeId);
        AssignedByName = employeeNameOf(task.AssignedBy);
        // Filial sətri boş qalmır: `store_id` NULL olan tapşırıq şəbəkə səviyyəsindədir.
        StoreName = task.StoreId is Guid storeId ? storeNameOf(storeId) : "Şəbəkə üzrə";

        DeadlineLabel = Local(task.Deadline);
        SubmittedLabel = task.SubmittedAt is DateTimeOffset submitted ? Local(submitted) : string.Empty;
        HasSubmitted = SubmittedLabel.Length > 0;

        // Status planlayıcının yazdığı faktdır; `IsOverdue` isə hələ eskalasiya olunmamış
        // gecikməni də tutur — ikisi birləşdirilir ki, sətir «Açıq» görünüb son tarixi
        // keçmiş olmasın.
        IsOverdue = task.Status == DomainTaskStatus.Overdue
                    || (now is DateTimeOffset moment && task.IsOverdue(moment));
        OverdueLabel = IsOverdue && now is DateTimeOffset m
            ? DescribeDelay(task.OverdueMinutes(m))
            : string.Empty;
        HasOverdueLabel = OverdueLabel.Length > 0;

        EvidenceUrls = task.EvidenceUrls;
        HasEvidence = EvidenceUrls.Count > 0;
        // Sübut mətn (izah) və ya link ola bilər — «fayl» sözü mətn sübutunu yanlış təsvir edirdi.
        EvidenceLabel = HasEvidence
            ? (EvidenceUrls.Count == 1 ? "Sübut" : $"Sübut ({EvidenceUrls.Count})")
            : "Sübut əlavə edilməyib";
        // Təsdiq dialoqunda sübutun ÖZÜ göstərilir: yoxlayan nəyi təsdiqlədiyini görməlidir
        // (canlı QA, 2026-09-26: dialoq «Sübut: Sübut əlavə edilməyib» deyirdi).
        EvidenceSummary = HasEvidence ? string.Join("; ", EvidenceUrls) : EvidenceLabel;

        RejectionReason = task.RejectionReason ?? string.Empty;
        HasRejectionReason = RejectionReason.Length > 0;

        IsSelfCorrection = task.Source == TaskSource.EmployeeSelfCorrection;
        // Öz-düzəliş sorğusunu adi tapşırıqdan ayırmaq lazımdır: onu təsdiqləyən şəxs
        // tapşırığı verən deyil, işçinin özüdür — təsdiq növbəsində bu fərq görünməlidir.
        SourceLabel = IsSelfCorrection ? "İşçinin öz-düzəliş sorğusu" : "Təyin edilmiş tapşırıq";
    }

    public Guid Id { get; }
    public string Title { get; }
    public string Description { get; }
    public bool HasDescription { get; }

    public string StatusLabel { get; }
    public StatusKind StatusKind { get; }

    public string PriorityLabel { get; }
    public bool IsHighPriority { get; }

    public string AssigneeName { get; }
    public string AssignedByName { get; }
    public string StoreName { get; }

    public string DeadlineLabel { get; }
    public string SubmittedLabel { get; }
    public bool HasSubmitted { get; }

    public bool IsOverdue { get; }
    public string OverdueLabel { get; }
    public bool HasOverdueLabel { get; }

    public IReadOnlyList<string> EvidenceUrls { get; }
    public bool HasEvidence { get; }
    public string EvidenceLabel { get; }
    public string EvidenceSummary { get; }

    public string RejectionReason { get; }
    public bool HasRejectionReason { get; }

    public bool IsSelfCorrection { get; }
    public string SourceLabel { get; }

    private static StatusKind KindOf(DomainTaskStatus status) => status switch
    {
        DomainTaskStatus.Approved => StatusKind.Aktiv,
        DomainTaskStatus.EvidenceSubmitted => StatusKind.Gözləmə,
        DomainTaskStatus.Rejected => StatusKind.Problem,
        DomainTaskStatus.Overdue => StatusKind.Problem,
        DomainTaskStatus.Open => StatusKind.Diqqət,
        _ => StatusKind.Məlumat,
    };

    /// <summary>Dəqiqə sayı insan dilinə çevrilir — «1440 dəqiqə gecikib» heç nə demir.</summary>
    private static string DescribeDelay(int minutes)
    {
        if (minutes <= 0) return string.Empty;
        if (minutes < 60) return $"{minutes} dəqiqə gecikib";
        if (minutes < 60 * 24) return $"{minutes / 60} saat gecikib";
        return $"{minutes / (60 * 24)} gün gecikib";
    }

    private static string Local(DateTimeOffset moment) =>
        moment.ToLocalTime().ToString("dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture);
}

/// <summary>Yaratma dialoqunun filial seçicisi.</summary>
public sealed record TaskStoreOption(Guid Id, string Name);

/// <summary>
/// Yaratma dialoqunun icraçı seçicisi. <see cref="Id"/> <c>null</c> olduqda tapşırıq FİLİALA
/// yazılır və məsul şəxsi domen tapır (<c>AssignToStoreAsync</c>) — ekran menecer TƏXMİN ETMİR.
/// </summary>
public sealed record TaskAssigneeOption(Guid? Id, string Name)
{
    public static TaskAssigneeOption StoreManager { get; } =
        new(null, "Filialın meneceri (avtomatik)");
}

/// <summary>Dialoqun topladığı yük — use case çağırışına birbaşa uyğun gəlir.</summary>
public sealed record TaskDraft(
    string Title,
    string Description,
    Guid StoreId,
    Guid? AssigneeId,
    DateTimeOffset Deadline,
    TaskPriority Priority,
    bool RequiresEvidence);
