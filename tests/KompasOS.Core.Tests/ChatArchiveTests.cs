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

        public Task WriteAsync(string action, Guid? subjectId, CancellationToken ct = default)
        {
            // «Denied» izi HƏMİŞƏ yazılır — onu da bloklasaydıq test özünü aldadardı.
            if (Throw && action.StartsWith("chat.archive.viewed", StringComparison.Ordinal))
                throw new InvalidOperationException("Audit yazıla bilmədi.");
            Written.Add(action);
            return Task.CompletedTask;
        }
    }
}
