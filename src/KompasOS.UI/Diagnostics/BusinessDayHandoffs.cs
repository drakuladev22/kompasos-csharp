using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Support;
using KompasOS.Core.Domain.ValueObjects;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using KompasOS.UI.LocalAdapters;
using Microsoft.Extensions.DependencyInjection;

namespace KompasOS.UI.Diagnostics;

/// <summary>
/// REAL İŞ GÜNÜ — ÇARPAZ-ROL SSENARİLƏRİ C, D, F (`test.md` FAZA 2).
///
/// <para>
/// <b>Niyə ayrıca sinif.</b> <see cref="CrossRoleHandoffs"/> üç ötürməni (məzuniyyət,
/// köçürmə, təhvil qeydi) örtür, <see cref="ManagerEmployeeSyncChecks"/> isə tapşırıq
/// axınını. `test.md`-nin C (cərimə), D (filiallararası mesaj) və F (texniki dəstək)
/// ssenariləri HEÇ BİRİNDƏ yox idi — yəni «göndərdim, qarşı tərəf gördümü?» sualı məhz
/// o üç sahədə cavabsız qalırdı.
/// </para>
///
/// <para>
/// <b>Naxış eynidir:</b> göndər → QARŞI TƏRƏFİN siyahısında TAP → qərar ver → nəticəni
/// göndərənin tərəfində YOXLA. İkinci addım ən vacibidir: sətir bazaya yazılıb, lakin
/// qəbul edənin siyahısına düşmürsə, istifadəçi üçün bu «itdi» deməkdir və heç bir xəta
/// görünmür.
/// </para>
/// </summary>
public sealed class BusinessDayHandoffs
{
    private readonly IServiceProvider _sp;
    private readonly ScenarioRunner _runner;
    private readonly TenantScope _scope;
    private readonly Guid _storeId;
    private readonly IReadOnlyList<(Guid Id, string Name)> _stores;

    public BusinessDayHandoffs(
        IServiceProvider sp, ScenarioRunner runner, TenantScope scope, Guid storeId,
        IReadOnlyList<(Guid Id, string Name)> stores)
    {
        _sp = sp;
        _runner = runner;
        _scope = scope;
        _storeId = storeId;
        _stores = stores;
    }

    private T Use<T>() where T : notnull => _sp.GetRequiredService<T>();

    public async Task RunAsync(
        ScenarioRunner.Actor seller,
        ScenarioRunner.Actor camera,
        ScenarioRunner.Actor manager,
        ScenarioRunner.Actor hr,
        ScenarioRunner.Actor root,
        CancellationToken ct = default)
    {
        await FineLoopAsync(seller, camera, hr, ct).ConfigureAwait(false);
        await BranchMessageLoopAsync(manager, ct).ConfigureAwait(false);
        await SupportLoopAsync(seller, hr, root, ct).ConfigureAwait(false);
    }

    // ─────────────────────────────────────────────────────────────────────────
    //  SSENARİ C — CƏRİMƏ: kamera yazır → DƏRC OLUNANA QƏDƏR işçi GÖRMÜR → dərc → görür
    // ─────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// <b>Niyə «dərcdən əvvəl görünmür» addımı var.</b> Cərimə iki mərhələlidir: yazılır,
    /// sonra aylıq dəstə ilə DƏRC olunur. Dərcdən əvvəl işçiyə göstərilsəydi, hələ
    /// baxılmamış (və rədd edilə bilən) cərimə ona bildiriş kimi çatardı. Ona görə bu
    /// ssenari İKİ tərəfi də ölçür: əvvəl GÖRÜNMƏMƏLİ, dərcdən sonra GÖRÜNMƏLİ.
    /// </summary>
    private async Task FineLoopAsync(
        ScenarioRunner.Actor seller, ScenarioRunner.Actor camera, ScenarioRunner.Actor hr,
        CancellationToken ct)
    {
        const string area = "Ötürmə: cərimə";

        var issuance = Use<FineIssuanceUseCase>();
        var review = Use<FineReviewUseCase>();
        var fines = Use<IFineRepository>();
        var catalog = Use<CatalogManagementUseCase>();

        var types = await catalog.ListFineTypesForSelectionAsync(_scope.TenantId, ct).ConfigureAwait(false);
        if (types.Count == 0)
        {
            _runner.Skip(camera.Label, area, "1) Kamera nəzarətçisi cərimə yazır",
                "cərimə növü kataloqu BOŞdur — `system` seed-i tətbiq olunmayıb.");
            return;
        }

        // Məbləğ KATALOQDAN götürülür, sərbəst seçilmir: `IssueManualAsync` operatorun
        // ixtiyari məbləğ yazmasını domen qaydası ilə RƏDD edir (anti-fraud). Ssenari
        // əvvəl sabit 5 AZN göndərirdi və qayda düzgün işlədiyi üçün dayanırdı — yəni
        // tapıntı məhsulda yox, ssenaridə idi.
        var fineType = types[0];
        var fineTypeId = fineType.Id;
        var fineAmount = fineType.AmountForNewFine();
        Guid? fineId = null;

        await _runner.SwitchToAsync(camera, ct).ConfigureAwait(false);

        // ── CƏRİMƏ A — ŞƏKİLLİ: dərcdə SAXLANMALIDIR ──
        var issuedA = await _runner.RunAsync(new ScenarioStep
        {
            Role = camera.Label,
            Area = area,
            Name = "1) Kamera nəzarətçisi ŞƏKİLLİ cərimə yazır",
            Run = async () =>
            {
                var fine = await issuance.IssueManualAsync(
                    camera.Stores, _scope.TenantId,
                    employeeId: seller.EmployeeId,
                    storeId: _storeId,
                    operatorId: camera.EmployeeId,
                    fineTypeId: fineTypeId,
                    amount: fineAmount,
                    photoEvidenceUrl: "qa://evidence/fine-" + Guid.NewGuid().ToString("N")[..8],
                    // İdempotentlik açarı HƏR QAÇIŞDA yenidir: sabit olsaydı ikinci qaçış
                    // mövcud cəriməni qaytarar və «yazıldı» addımı yalandan yaşıl olardı.
                    idempotencyKey: Guid.NewGuid(),
                    ct: ct).ConfigureAwait(false);

                fineId = fine.Id;
                return $"cərimə id={fine.Id}, məbləğ={fine.Amount}";
            },
        }).ConfigureAwait(false);

        if (!issuedA || fineId is null) return;
        var withPhoto = fineId.Value;

        await _runner.SwitchToAsync(seller, ct).ConfigureAwait(false);

        await _runner.RunAsync(new ScenarioStep
        {
            Role = seller.Label,
            Area = area,
            Name = "2) DƏRCDƏN ƏVVƏL işçi cəriməni GÖRMÜR",
            Run = async () =>
            {
                var visible = await fines
                    .ListVisibleForEmployeeAsync(_scope, seller.EmployeeId, _storeId, ct)
                    .ConfigureAwait(false);

                if (visible.Any(f => f.Id == withPhoto))
                    throw new InvalidOperationException(
                        "DƏRC OLUNMAMIŞ cərimə işçiyə göründü — hələ baxılmamış cərimə "
                        + "bildiriş kimi çatır və rədd edilsə geri götürülə bilmir.");

                return $"işçiyə görünən {visible.Count} cərimə, yenisi YOXDUR (düzgün)";
            },
        }).ConfigureAwait(false);

        // DƏRC EDƏN ≠ YAZAN — struktur qaydadır, ssenari seçimi deyil.
        // `can_publish_fines` kataloqda `ExcludesCameraRole: true` ilə işarələnib: cəriməni
        // yazan nəzarətçi onu dərc EDƏ BİLMƏZ (vəzifə ayrılığı, CLAUDE.md §5).
        await _runner.SwitchToAsync(hr, ct).ConfigureAwait(false);

        var month = DateTime.UtcNow.ToString("yyyy-MM");

        await _runner.RunAsync(new ScenarioStep
        {
            Role = hr.Label,
            Area = area,
            Name = "3) Şəkli YÜKLƏNMƏMİŞ cərimə dərcdə SAXLANILIR",
            Run = async () =>
            {
                var result = await review.PublishBatchAsync(
                    hr.Stores, _scope.TenantId, hr.EmployeeId, month,
                    new[] { withPhoto }, ct: ct).ConfigureAwait(false);

                // Bu, məhsulun ZƏMANƏTİDİR, ssenarinin maneəsi deyil: şəkil hələ Drive-a
                // getməyibsə (`evidence_upload_status = PENDING`) cərimə dərc OLUNMUR.
                // Əks halda işçiyə sübutu olmayan cərimə çatardı.
                if (!result.HeldMissingEvidence.Contains(withPhoto))
                    throw new InvalidOperationException(
                        $"Sübutu yüklənməmiş cərimə saxlanılmadı — Total={result.Total}, "
                        + $"saxlanan={result.HeldMissingEvidence.Count}. İşçiyə sübutsuz "
                        + "cərimə çatır.");

                return $"saxlanıldı (sübut gözlənilir), dərc olunan {result.Total}";
            },
        }).ConfigureAwait(false);

        // ── «DƏRC → İŞÇİ GÖRÜR» AYAĞI BU MÜHİTDƏ QAÇA BİLMİR ──
        //
        // Ölçüldü 2026-09-22, ardıcıl iki cəhdlə:
        //   1. Şəkilsiz cərimə — `DomainRuleException: Manual cərimə üçün foto sübutu
        //      MƏCBURİDİR (bölmə 4)`. Yəni HƏR manual cərimə şəkillə doğulur.
        //   2. Şəkilli cərimə — `evidence_upload_status = PENDING` doğulur və dərc qapısı
        //      onu SAXLAYIR (yuxarıdakı 3-cü addım məhz bunu təsdiqlədi).
        //
        // Statusu `SYNCED`-ə yalnız `PostgresUploadOwnerLinkWriter.WriteFineAsync` keçirir və
        // o da baytlar Google Drive-a getdikdən SONRA işləyir. QA mühitində Drive bağlantısı
        // qurulmayıb, ona görə manual cərimə heç vaxt dərc mərhələsinə çata bilmir.
        //
        // Addım SÜKUTLA buraxılmır: səbəbi ilə birlikdə hesabata yazılır ki, «cərimə
        // görünürlüyü sınandı» təəssüratı yaranmasın. Yalan TAPINTI da yazılmır — burada
        // məhsul qüsuru YOXDUR, mühit çatışmazlığı var.
        _runner.Skip(seller.Label, area, "4) DƏRCDƏN SONRA işçi cəriməni GÖRÜR",
            "manual cərimə üçün foto MƏCBURİDİR və şəkil Drive-a yüklənməyincə dərc qapısı "
            + "sətri saxlayır; QA mühitində Drive bağlantısı qurulmayıb. Bu ayağı qaçırmaq "
            + "üçün sübut yükləmə zənciri konfiqurasiya olunmalıdır.");
    }

    // ─────────────────────────────────────────────────────────────────────────
    //  SSENARİ D — FİLİALLARARASI MESAJ: A→B gedir, C GÖRMÜR
    // ─────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// <b>Üçüncü filial yoxlaması ƏSASDIR.</b> Yalnız «B gördü»-nü ölçsək, bütün
    /// filiallara yayımlayan səhv sorğu da yaşıl nəticə verərdi. İzolyasiya ancaq
    /// GÖRMƏMƏLİ olan tərəf yoxlananda sübuta yetir.
    /// </summary>
    private async Task BranchMessageLoopAsync(ScenarioRunner.Actor manager, CancellationToken ct)
    {
        const string area = "Ötürmə: filiallararası mesaj";

        var chat = Use<SupportChatUseCase>();
        var conversations = _sp.GetService<IBranchConversationSource>();

        if (conversations is null)
        {
            _runner.Skip(manager.Label, area, "Filial → filial mesajı",
                "`IBranchConversationSource` qeydiyyatdan keçməyib.");
            return;
        }

        var others = _stores.Where(s => s.Id != _storeId).ToList();
        if (others.Count < 2)
        {
            _runner.Skip(manager.Label, area, "Filial → filial mesajı",
                $"ən azı 3 filial lazımdır, mövcud {_stores.Count} — `--seed-qa` ilə genişləndir.");
            return;
        }

        var target = others[0];
        var bystander = others[1];
        var marker = "QA-FILIAL-" + Guid.NewGuid().ToString("N")[..8];
        Guid? ticketId = null;

        await _runner.SwitchToAsync(manager, ct).ConfigureAwait(false);

        var sent = await _runner.RunAsync(new ScenarioStep
        {
            Role = manager.Label,
            Area = area,
            Name = $"1) Menecer «{target.Name}» filialına mesaj göndərir",
            Run = async () =>
            {
                var result = await chat.SendToBranchAsync(
                    _scope.TenantId, manager.EmployeeId, manager.Role,
                    body: marker + " — QA filiallararası yoxlama",
                    fromStoreId: _storeId, toStoreId: target.Id,
                    subject: marker, ct: ct).ConfigureAwait(false);

                if (result.Outcome != SupportChatOutcome.Ok)
                    throw new InvalidOperationException($"göndərilmədi: {result.Outcome}");

                ticketId = result.Thread?.TicketId;
                return $"{result.Outcome} · ticket={ticketId}";
            },
        }).ConfigureAwait(false);

        if (!sent || ticketId is null) return;
        var confirmed = ticketId.Value;

        await _runner.RunAsync(new ScenarioStep
        {
            Role = "Hədəf filial",
            Area = area,
            Name = $"2) «{target.Name}» danışığı GÖRÜR",
            Run = async () =>
            {
                var rows = await conversations.ListForStoreAsync(_scope, target.Id, ct).ConfigureAwait(false);
                if (rows.All(c => c.TicketId != confirmed))
                    throw new InvalidOperationException(
                        $"Mesaj hədəf filialın siyahısına DÜŞMƏDİ — siyahıda {rows.Count} danışıq var. "
                        + "Göndərən üçün mesaj «getdi», qəbul edən üçün heç vaxt gəlmədi.");

                return $"siyahıda {rows.Count} danışıq, göndərilən TAPILDI";
            },
        }).ConfigureAwait(false);

        await _runner.RunAsync(new ScenarioStep
        {
            Role = "Kənar filial",
            Area = area,
            Name = $"3) «{bystander.Name}» danışığı GÖRMÜR (izolyasiya)",
            Run = async () =>
            {
                var rows = await conversations.ListForStoreAsync(_scope, bystander.Id, ct).ConfigureAwait(false);
                if (rows.Any(c => c.TicketId == confirmed))
                    throw new InvalidOperationException(
                        "SIZMA: iki filialın yazışması ÜÇÜNCÜ filialın siyahısında göründü.");

                return $"siyahıda {rows.Count} danışıq, yad yazışma YOXDUR (düzgün)";
            },
        }).ConfigureAwait(false);
    }

    // ─────────────────────────────────────────────────────────────────────────
    //  SSENARİ F — TEXNİKİ DƏSTƏK: satıcı yazır → Root görür → cavab → satıcı görür
    // ─────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// <b>Satıcı addımı QƏSDƏN ayrıca ölçülür.</b> `test.md` ssenari F satıcının texniki
    /// dəstəyə yazmasını nəzərdə tutur, lakin <c>can_contact_support</c> defolt rolları
    /// yalnız Root/CEO/Admin/HR-dır. Bu, qərar tələb edən uyğunsuzluqdur (bax
    /// <c>docs/QA_REAL_SCENARIO_FINDINGS.md</c> → FINDING-2), ona görə addım gizlədilmir.
    ///
    /// <para>
    /// Rədd edilsə axın DAYANMIR: icazəsi OLAN rolla (HR) davam edir ki, cavab yolu
    /// (Root görür → cavab yazır → göndərən görür) yoxlanmamış qalmasın. Əks halda bir
    /// icazə qapısı bütün F ssenarisini kor edərdi.
    /// </para>
    /// </summary>
    private async Task SupportLoopAsync(
        ScenarioRunner.Actor seller, ScenarioRunner.Actor hr, ScenarioRunner.Actor root,
        CancellationToken ct)
    {
        const string area = "Ötürmə: texniki dəstək";

        var chat = Use<SupportChatUseCase>();
        var tickets = Use<ISupportTicketRepository>();
        var inbox = _sp.GetService<ISupportInboxSource>();

        var marker = "QA-DESTEK-" + Guid.NewGuid().ToString("N")[..8];
        Guid? ticketId = null;

        await _runner.SwitchToAsync(seller, ct).ConfigureAwait(false);

        await _runner.RunAsync(new ScenarioStep
        {
            Role = seller.Label,
            Area = area,
            Name = "1) Satıcı texniki dəstəyə yazır",
            Run = async () =>
            {
                var result = await chat.SendAsync(
                    _scope.TenantId, seller.EmployeeId,
                    body: marker + " — kassa çapı işləmir (QA)",
                    channel: SupportChannel.Technical,
                    subject: marker, ct: ct).ConfigureAwait(false);

                if (result.Outcome != SupportChatOutcome.Ok)
                    throw new InvalidOperationException(
                        $"göndərilmədi: {result.Outcome} — `can_contact_support` satıcıda YOXDUR "
                        + "(defolt rollar: Root/CEO/Admin/HR). Kiosk terminalında işləyən satıcı "
                        + "nasazlığı kimə bildirsin?");

                ticketId = result.Thread?.TicketId;
                return $"{result.Outcome} · ticket={ticketId}";
            },
        }).ConfigureAwait(false);

        // Satıcı keçə bilmədisə axın HR ilə DAVAM edir — cavab yolu yoxlanmamış qalmasın.
        var initiator = ticketId is null ? hr : seller;

        if (ticketId is null)
        {
            await _runner.SwitchToAsync(hr, ct).ConfigureAwait(false);

            var byHr = await _runner.RunAsync(new ScenarioStep
            {
                Role = hr.Label,
                Area = area,
                Name = "1b) HR texniki dəstəyə yazır (satıcı əvəzinə)",
                Run = async () =>
                {
                    var result = await chat.SendAsync(
                        _scope.TenantId, hr.EmployeeId,
                        body: marker + " — kassa çapı işləmir (QA, HR adından)",
                        channel: SupportChannel.Technical,
                        subject: marker, ct: ct).ConfigureAwait(false);

                    if (result.Outcome != SupportChatOutcome.Ok)
                        throw new InvalidOperationException($"göndərilmədi: {result.Outcome}");

                    ticketId = result.Thread?.TicketId;
                    return $"{result.Outcome} · ticket={ticketId}";
                },
            }).ConfigureAwait(false);

            if (!byHr || ticketId is null) return;
        }

        var confirmed = ticketId.Value;

        await _runner.SwitchToAsync(root, ct).ConfigureAwait(false);

        if (inbox is null)
        {
            _runner.Skip(root.Label, area, "2) Root Dəstək tabında GÖRÜR",
                "`ISupportInboxSource` qeydiyyatdan keçməyib.");
        }
        else
        {
            await _runner.RunAsync(new ScenarioStep
            {
                Role = root.Label,
                Area = area,
                Name = "2) Root Dəstək tabında GÖRÜR",
                Run = async () =>
                {
                    var rows = await inbox.ListAsync(
                        _scope.TenantId, SupportChannel.Technical, status: null, ct: ct)
                        .ConfigureAwait(false);

                    if (rows.All(t => t.TicketId != confirmed.ToString()))
                        throw new InvalidOperationException(
                            $"Müraciət Root-un gələnlər qutusuna DÜŞMƏDİ — qutuda {rows.Count} sətir var. "
                            + "İşçi «yazdım» sanır, dəstək isə heç vaxt görmür.");

                    return $"qutuda {rows.Count} müraciət, yenisi TAPILDI";
                },
            }).ConfigureAwait(false);
        }

        var replied = await _runner.RunAsync(new ScenarioStep
        {
            Role = root.Label,
            Area = area,
            Name = "3) Root cavab yazır",
            Run = async () =>
            {
                var result = await chat.ReplyAsync(
                    _scope.TenantId, root.EmployeeId, confirmed,
                    body: marker + " — CAVAB: printer sürücüsünü yenidən qurun (QA)",
                    ct: ct).ConfigureAwait(false);

                if (result.Outcome != SupportChatOutcome.Ok)
                    throw new InvalidOperationException($"cavab yazılmadı: {result.Outcome}");

                return $"{result.Outcome}";
            },
        }).ConfigureAwait(false);

        if (!replied) return;

        await _runner.SwitchToAsync(initiator, ct).ConfigureAwait(false);

        await _runner.RunAsync(new ScenarioStep
        {
            Role = initiator.Label,
            Area = area,
            Name = "4) Göndərən CAVABI görür",
            Run = async () =>
            {
                var thread = await tickets.GetThreadAsync(_scope, confirmed, ct).ConfigureAwait(false);
                if (thread is null)
                    throw new InvalidOperationException("müraciət satıcı tərəfindən OXUNA BİLMİR.");

                if (!thread.Messages.Any(m => m.Body.Contains("CAVAB", StringComparison.Ordinal)))
                    throw new InvalidOperationException(
                        $"Cavab satıcının söhbətində GÖRÜNMÜR — söhbətdə {thread.Messages.Count} mesaj var. "
                        + "Dəstək cavab verdiyini sanır, işçi isə cavabsız qalır.");

                return $"söhbətdə {thread.Messages.Count} mesaj, CAVAB TAPILDI";
            },
        }).ConfigureAwait(false);
    }
}
