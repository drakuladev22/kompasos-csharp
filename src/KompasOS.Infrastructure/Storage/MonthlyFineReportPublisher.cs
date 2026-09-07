using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Storage;
using KompasOS.Core.Interfaces;
using Microsoft.Extensions.Logging;

namespace KompasOS.Infrastructure.Storage;

/// <summary>
/// Aylıq cərimə hesabatını Drive-a yerləşdirir və işçilərlə paylaşır.
///
/// <para>
/// <b>İstifadə ssenarisi:</b> «aylıq cərimələri bütün işçilərə göndərmək». Hesabat faylını
/// (XLSX/PDF) BU sinif YARATMIR — onu hesabat qatı verir; burada yalnız Drive tərəfi var:
/// <c>KompasOS/Aylıq Cərimə Hesabatları/{İl-Ay}/</c> qovluğuna yükləmə + hər alıcıya ADRESLİ
/// oxu icazəsi.
/// </para>
///
/// <para>
/// <b>«Linki olan hər kəs» QƏSDƏN İSTİFADƏ OLUNMUR.</b> Aylıq cərimə hesabatı işçilərin adları,
/// məbləğ və səbəbləri ilə şəxsi məlumatdır; açıq link Google indeksinə düşə və şirkətdən kənara
/// çıxa bilər — geri qaytarmaq isə mümkün deyil. Ünvana bağlı icazə hər alıcını Drive-ın öz
/// audit izində görünən edir.
/// </para>
///
/// <para>
/// <b>Fail-silent QADAĞASI:</b> bir alıcıya icazə verilməsi uğursuz olsa, qalanları davam edir,
/// LAKİN uğursuz ünvanlar <see cref="MonthlyFineReportPublication.FailedRecipients"/>-də geri
/// qaytarılır və çağıran onları ekranda göstərməlidir. «Hesabat göndərildi» mesajı bir neçə
/// işçinin onu heç vaxt almadığını gizlətməməlidir.
/// </para>
/// </summary>
public sealed class MonthlyFineReportPublisher : IMonthlyFineReportPublisher
{
    private readonly DriveProviderFactory _factory;
    private readonly IDriveConnectionRepository _repository;
    private readonly ILogger<MonthlyFineReportPublisher> _log;

    public MonthlyFineReportPublisher(
        DriveProviderFactory factory,
        IDriveConnectionRepository repository,
        ILogger<MonthlyFineReportPublisher> log)
    {
        _factory = factory;
        _repository = repository;
        _log = log;
    }

    public async Task<MonthlyFineReportPublication> PublishAsync(
        TenantScope scope, Guid tenantId, DateTimeOffset period, string fileName,
        byte[] content, IReadOnlyList<string> recipientEmails, CancellationToken ct = default)
    {
        if (scope is null) throw new ArgumentNullException(nameof(scope));

        // Hesabat da EYNİ validasiyadan keçir: XLSX/PDF, ölçü həddi, imza yoxlaması. Ayrıca
        // «hesabat üçün yumşaq qayda» yaratsaydıq, ora ixtiyari fayl qoymaq mümkün olardı.
        // #54: hədd artıq sabit DEYİL — fabrik onu `system_limits`-dən qurur və keşləyir.
        // Əvvəl burada birbaşa `DefaultMaxUploadBytes` yazılırdı, yəni Root paneldəki
        // MAX_UPLOAD_SIZE_BYTES hesabat yoluna heç vaxt təsir etmirdi.
        var maxBytes = await _factory.ResolveMaxUploadBytesAsync(ct).ConfigureAwait(false);
        EvidencePayloadValidator.Validate(
            content, fileName, maxBytes, UploadOwnerType.MonthlyFineReport);

        var (api, folders, connectionId) = await _factory.GetActiveInternalsAsync(ct).ConfigureAwait(false);
        var folderId = await folders.ResolveMonthlyReportFolderAsync(period, ct).ConfigureAwait(false);

        // Kök qovluq ilk dəfə yaranıbsa onu bağlantı sətrinə geri yazırıq — növbəti işə
        // salınmada Drive-da axtarış təkrarlanmasın.
        if (folders.RootFolderId is string rootId)
            await _repository.SetRootFolderAsync(scope, tenantId, connectionId, rootId, ct).ConfigureAwait(false);

        var safeName = $"{DriveFolderNaming.YearMonth(period)}_{Sanitize(fileName)}";
        var mime = EvidencePayloadValidator.MimeTypeFor(fileName);
        var fileId = await api.UploadFileAsync(safeName, content, folderId, mime, ct).ConfigureAwait(false);

        var failures = new Dictionary<string, string>();
        var shared = 0;
        foreach (var email in recipientEmails)
        {
            ct.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(email))
            {
                // Boş ünvan sükutla atılmır: işçinin e-poçtu qeyd olunmayıbsa, HR bunu
                // bilməlidir — əks halda «hamısına göndərildi» yalan olardı.
                failures["(boş ünvan)"] = "İşçinin e-poçt ünvanı qeydə alınmayıb.";
                continue;
            }

            try
            {
                await api.GrantReaderAsync(fileId, email.Trim(), ct).ConfigureAwait(false);
                shared++;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                // BİR alıcının nasazlığı qalanlarını dayandırmır (məs. ünvan Google hesabı
                // deyil), lakin UDULMUR da.
                failures[email] = ex.Message;
                _log.LogWarning(ex, "DRIVE_REPORT_SHARE_FAILED file_id={FileId}", fileId);
            }
        }

        var link = await api.GetWebViewLinkAsync(fileId, ct).ConfigureAwait(false);

        _log.LogInformation(
            "DRIVE_MONTHLY_REPORT_PUBLISHED tenant={Tenant} period={Period} file_id={FileId} " +
            "shared={Shared} failed={Failed}",
            tenantId, DriveFolderNaming.YearMonth(period), fileId, shared, failures.Count);

        if (failures.Count > 0)
            _log.LogError(
                "DRIVE_MONTHLY_REPORT_PARTIAL tenant={Tenant} failed_recipients={Failed} " +
                "impact=bu-işçilər-hesabatı-görə-bilməyəcək",
                tenantId, failures.Count);

        return new MonthlyFineReportPublication(fileId, folderId, link, shared, failures);
    }

    /// <summary>Drive fayl adı üçün təhlükəsiz ad — yol ayırıcıları və sorğunu pozan simvollar
    /// təmizlənir, Azərbaycan hərfləri saxlanılır.</summary>
    private static string Sanitize(string fileName)
    {
        var cleaned = DriveFolderNaming.SanitizeFolderName(fileName);
        return cleaned.Length > 0 ? cleaned : $"hesabat-{DateTimeOffset.UtcNow.ToString("yyyyMMdd", CultureInfo.InvariantCulture)}.xlsx";
    }
}
