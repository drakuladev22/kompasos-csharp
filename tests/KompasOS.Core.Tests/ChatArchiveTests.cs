using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Support;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using Xunit;

namespace KompasOS.Core.Tests;

/// <summary>
/// FAZA 4 — SÖHBƏT ARXİVİ: tam log-saxlama və şəffaflıq.
///
/// <para>
/// Arxiv gündəlik ekranların görünürlük qaydalarından KƏNARA çıxır, ona görə iki zəmanət
/// testlə kilidlənir: <b>(1)</b> icazəsiz aktor heç nə görmür və bunu SÜKUTLA yox, açıq
/// istisna ilə bilir; <b>(2)</b> hər açılış audit jurnalına düşür — arxivin özü də
/// nəzarətsiz qalmır.
/// </para>
/// </summary>
public class ChatArchiveTests
{
    private static readonly Guid Tenant = Guid.NewGuid();
    private static readonly Guid Actor = Guid.NewGuid();
    private static readonly Guid Ticket = Guid.NewGuid();

    [Fact]
    public async Task Icazesiz_aktor_ISTISNA_alir_bos_siyahi_yox()
    {
        // Sükutlu boş siyahı operatoru «arxivdə heç nə yoxdur» qənaətinə gətirərdi —
        // yəni səlahiyyət problemi məlumat yoxluğu kimi görünərdi.
        var (uc, _, audit) = Build(allow: false);

        await Assert.ThrowsAsync<UnauthorizedAccessException>(
            () => uc.ListAsync(Tenant, Actor, new ChatArchiveFilter()));

        Assert.Contains("chat.archive.denied", audit.Written);
    }

    [Fact]
    public async Task Icazesiz_aktor_sohbeti_ACA_bilmir()
    {
        var (uc, source, _) = Build(allow: false);

        await Assert.ThrowsAsync<UnauthorizedAccessException>(
            () => uc.OpenAsync(Tenant, Actor, Ticket));

        // Məzmun HEÇ oxunmamalıdır — istisna oxudan SONRA atılsaydı, məlumat artıq
        // yaddaşa gəlmiş olardı.
        Assert.Empty(source.Opened);
    }

    [Fact]
    public async Task Her_acilis_audit_jurnalina_dusur()
    {
        var (uc, _, audit) = Build();

        await uc.OpenAsync(Tenant, Actor, Ticket);

        Assert.Contains(audit.Written, a => a == $"chat.archive.viewed:{Ticket}");
    }

    [Fact]
    public async Task Audit_MEZMUNDAN_EVVEL_yazilir()
    {
        // Sıra vacibdir: audit yazısı uğursuz olarsa məzmun GÖSTƏRİLMƏMƏLİDİR, çünki
        // izsiz baxış məhz qaçınmaq istədiyimiz haldır (CLAUDE.md §5 — audit istisna udmur).
        var (uc, source, audit) = Build();
        audit.Throw = true;

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => uc.OpenAsync(Tenant, Actor, Ticket));

        Assert.Empty(source.Opened);
    }

    [Fact]
    public async Task Arxiv_SILINMIS_mesajlari_da_qaytarir()
    {
        // «Bütün loglar qalmalıdır» — soft-delete yalnız gündəlik görünüşü təmizləyir.
        var (uc, source, _) = Build();
        source.Messages.Add(new ArchivedMessage(
            Guid.NewGuid(), "Silinmiş qeyd", DateTimeOffset.UtcNow,
            "Elçin", "Filial A", IsFromDeveloper: false, FromTelegram: false, IsDeleted: true));

        var msgs = await uc.OpenAsync(Tenant, Actor, Ticket);

        Assert.Contains(msgs, m => m.IsDeleted && m.Body == "Silinmiş qeyd");
    }

    [Fact]
    public async Task Suzgec_oldugu_kimi_menbeye_otürülür()
    {
        var (uc, source, _) = Build();
        var storeId = Guid.NewGuid();
        var filter = new ChatArchiveFilter(
            Channel: SupportChannel.Branch, StoreId: storeId, Search: "kassa");

        await uc.ListAsync(Tenant, Actor, filter);

        var used = Assert.Single(source.Filters);
        Assert.Equal(SupportChannel.Branch, used.Channel);
        Assert.Equal(storeId, used.StoreId);
        Assert.Equal("kassa", used.Search);
    }

    // ─────────────────── SİYAHI da auditlənir (izsiz daranma) ───────────────────
    //
    // Əvvəl yalnız `OpenAsync` iz qoyurdu. Siyahı isə «başlıqlar cədvəli» deyil:
    // `Search` sərbəst mətndir və Postgres adapteri onu mesaj GÖVDƏSİNƏ tətbiq edir
    // (`m.body ILIKE '%' || @search || '%'`), `Subject` isə mesajın ilk səkkiz sözüdür.
    // Yəni operator tək bir söhbətə KLİKLƏMƏDƏN ixtiyari söz axtarıb hansı yazışmalarda
    // keçdiyini və onların ilk sətirlərini görə bilirdi — jurnalda tək sətir qalmadan.

    [Fact]
    public async Task Siyahi_da_audit_jurnalina_dusur()
    {
        var (uc, _, audit) = Build();

        await uc.ListAsync(Tenant, Actor, new ChatArchiveFilter(Search: "kassa"));

        Assert.Contains(audit.Written, a => a.StartsWith("chat.archive.listed:", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Siyahi_auditi_MEZMUNDAN_EVVEL_yazilir()
    {
        // `OpenAsync` ilə eyni sıra: əvvəl iz, sonra məzmun. Audit yazıla bilmirsə siyahı
        // da qurulmur (CLAUDE.md §5 — audit istisna udmur).
        var (uc, source, audit) = Build();
        audit.ThrowOnList = true;

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => uc.ListAsync(Tenant, Actor, new ChatArchiveFilter(Search: "kassa")));

        Assert.Empty(source.Filters);
    }

    [Fact]
    public async Task Audit_setri_NEYIN_axtarildigini_dasiyir()
    {
        // «Axtarış edildi» faktı tək başına kifayət deyil: mesaj gövdəsinə toxunan məhz
        // ifadədir, ona görə jurnalı oxuyan adam NƏYİN axtarıldığını görməlidir.
        var (uc, _, audit) = Build();
        var storeId = Guid.NewGuid();

        await uc.ListAsync(Tenant, Actor, new ChatArchiveFilter(
            Channel: SupportChannel.Branch, StoreId: storeId, Search: "kassa fərqi"));

        var line = Assert.Single(audit.Written, a => a.StartsWith("chat.archive.listed:", StringComparison.Ordinal));
        Assert.Contains("channel=Branch", line, StringComparison.Ordinal);
        Assert.Contains($"store={storeId}", line, StringComparison.Ordinal);
        Assert.Contains("search=\"kassa fərqi\"", line, StringComparison.Ordinal);
    }

    // ──────────────── audit sətrinin formalaşması (vahid səviyyə) ────────────────

    [Fact]
    public void Bos_axtaris_ACIQ_yazilir()
    {
        // Sahənin yoxluğu ilə «ifadəsiz axtarış» eyni oxunsaydı, jurnalı oxuyan adam
        // ifadənin ümumiyyətlə qeyd olunub-olunmadığını ayırd edə bilməzdi.
        Assert.Equal("search=\"\"", ChatArchiveUseCase.DescribeFilterForAudit(new ChatArchiveFilter()));
    }

    [Fact]
    public void Axtaris_ifadesi_SONUNCU_sahedir()
    {
        // İfadənin İÇİNDƏ `;` və `=` ola bilər. Sonda olduqda belə işarələr yalnız öz
        // sərhədini bulandırır, ONDAN SONRAKI sahəni udmur — sonrakı sahə yoxdur.
        var line = ChatArchiveUseCase.DescribeFilterForAudit(new ChatArchiveFilter(
            Channel: SupportChannel.Technical,
            From: new DateTimeOffset(2026, 3, 1, 0, 0, 0, TimeSpan.Zero),
            Search: "a=b;c=d"));

        Assert.EndsWith("search=\"a=b;c=d\"", line, StringComparison.Ordinal);
        Assert.Contains("from=2026-03-01", line, StringComparison.Ordinal);
    }

    [Fact]
    public void Uzun_axtaris_kesilir_ve_kesme_NISANLANIR()
    {
        // Sükutlu kəsmə auditi YALANÇI edərdi — oxuyan adam operatorun məhz həmin qısa
        // ifadəni yazdığını sanardı.
        var raw = new string('ə', ChatArchiveUseCase.MaxAuditedSearchLength + 7);

        var line = ChatArchiveUseCase.DescribeFilterForAudit(new ChatArchiveFilter(Search: raw));

        Assert.EndsWith("\"+7ch", line, StringComparison.Ordinal);
        Assert.DoesNotContain(new string('ə', ChatArchiveUseCase.MaxAuditedSearchLength + 1), line, StringComparison.Ordinal);
    }

    [Fact]
    public void Setir_sonu_audit_setrini_BOLMUR()
    {
        // Axtarış qutusuna çoxsətirli mətn yapışdırıla bilər. Sətir sonu `action` dəyərini
        // iki sətrə bölərdi və audit ekranında ikinci hissə «başqa qeyd» kimi görünərdi.
        var line = ChatArchiveUseCase.DescribeFilterForAudit(
            new ChatArchiveFilter(Search: "birinci\nikinci\tüçüncü"));

        Assert.DoesNotContain('\n', line);
        Assert.DoesNotContain('\t', line);

        // İşarələr SİLİNMİR, boşluqla əvəzlənir — silsəydik sözlər bir-birinə yapışardı.
        Assert.Contains("birinci ikinci üçüncü", line, StringComparison.Ordinal);
    }

    [Fact]
    public void Limit_audit_setrine_DUSMUR()
    {
        // `Limit` nəyin axtarıldığını deyil, neçə sətir gətirildiyini deyir və ekran onu
        // heç vaxt dəyişmir — hər sətirə sabit `limit=500` yazmaq heç bir sual cavablandırmazdı.
        var line = ChatArchiveUseCase.DescribeFilterForAudit(new ChatArchiveFilter(Limit: 500));
        Assert.DoesNotContain("limit", line, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Arxiv_portu_YAZMA_metodu_daşımır()
    {
        // Struktur zəmanət: «arxivə baxış məlumatı dəyişə bilməz». Porta yazma metodu
        // əlavə edilsə bu test sınır və qərar yenidən müzakirə olunmalıdır.
        var methods = typeof(IChatArchiveSource).GetMethods().Select(m => m.Name).ToList();
        Assert.Equal(2, methods.Count);
        Assert.Contains("ListAsync", methods);
        Assert.Contains("MessagesAsync", methods);
    }

    // ─────────────────────────── infrastruktur ───────────────────────────

    private static (ChatArchiveUseCase, StubArchive, StubAudit) Build(bool allow = true)
    {
        var source = new StubArchive();
        var audit = new StubAudit();
        var uc = new ChatArchiveUseCase(source, new StubPerms(allow), audit);
        return (uc, source, audit);
    }

    private sealed class StubArchive : IChatArchiveSource
    {
        public List<ChatArchiveFilter> Filters { get; } = new();
        public List<Guid> Opened { get; } = new();
        public List<ArchivedMessage> Messages { get; } = new();

        public Task<IReadOnlyList<ArchivedConversation>> ListAsync(
            TenantScope scope, ChatArchiveFilter filter, CancellationToken ct = default)
        {
            Filters.Add(filter);
            return Task.FromResult<IReadOnlyList<ArchivedConversation>>(Array.Empty<ArchivedConversation>());
        }

        public Task<IReadOnlyList<ArchivedMessage>> MessagesAsync(
            TenantScope scope, Guid ticketId, CancellationToken ct = default)
        {
            Opened.Add(ticketId);
            return Task.FromResult<IReadOnlyList<ArchivedMessage>>(Messages.ToList());
        }
    }

    private sealed class StubPerms : IPermissionService
    {
        private readonly bool _allow;
        public StubPerms(bool allow) => _allow = allow;
        public Task<bool> HasPermissionAsync(Guid userId, string key, CancellationToken ct = default) =>
            Task.FromResult(_allow);
        public Task<bool> CanGrantAsync(Guid a, Guid t, string k, CancellationToken ct = default) => Task.FromResult(false);
        public Task GrantPermissionAsync(Guid a, Guid t, string k, CancellationToken ct = default) => Task.CompletedTask;
        public Task RevokePermissionAsync(Guid a, Guid t, string k, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class StubAudit : IAuditLog
    {
        public List<string> Written { get; } = new();
        public bool Throw { get; set; }
        public bool ThrowOnList { get; set; }

        public Task WriteAsync(string action, Guid? subjectId, CancellationToken ct = default)
        {
            // «Denied» izi HƏMİŞƏ yazılır — onu da bloklasaydıq test özünü aldadardı.
            if (Throw && action.StartsWith("chat.archive.viewed", StringComparison.Ordinal))
                throw new InvalidOperationException("Audit yazıla bilmədi.");
            if (ThrowOnList && action.StartsWith("chat.archive.listed", StringComparison.Ordinal))
                throw new InvalidOperationException("Audit yazıla bilmədi.");
            Written.Add(action);
            return Task.CompletedTask;
        }
    }
}
