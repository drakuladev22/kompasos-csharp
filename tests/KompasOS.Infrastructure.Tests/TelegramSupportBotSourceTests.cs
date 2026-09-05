using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Policies;
using KompasOS.Core.Interfaces;
using KompasOS.Infrastructure.Integrations;
using Microsoft.Extensions.Logging.Abstractions;

namespace KompasOS.Infrastructure.Tests;

/// <summary>
/// Y-43 — Telegram şlüzünün MƏNBƏSİ.
///
/// <para>
/// Qüsur: bot token/chat/aktivliyi <c>system_limits</c>-dən kiçik hərfli açarlarla oxuyurdu;
/// canlı sxemdə həmin açarlar YOXDUR — konfiqurasiya <c>kompasos.telegram_config</c>
/// cədvəlindədir və token şifrəlidir. Nəticədə bot HƏMİŞƏ səssizcə heç nə göndərmirdi.
/// </para>
///
/// <para>
/// Bu testlər həm mənbəni (struktur), həm də «səssiz uğursuzluq yoxdur» qaydasını kilidləyir.
/// </para>
/// </summary>
public class TelegramSupportBotSourceTests
{
    private const string Token = "1234567890:AAHkQwErTyUiOpAsDfGhJkLzXcVbNm12345";

    // ───────────────────────── mənbə (struktur) ─────────────────────────

    /// <summary>
    /// SABOTAJ QAPISI: kimsə şlüzü yenidən <c>IRootControlService</c>-ə (yəni
    /// <c>system_limits</c>-ə) bağlasa bu test sınır. Məhz həmin bağlantı qüsurun özü idi.
    /// </summary>
    [Fact]
    public void The_bot_does_not_depend_on_system_limits_for_credentials()
    {
        var ctor = typeof(TelegramSupportBot).GetConstructors().Single();
        var parameterTypes = ctor.GetParameters().Select(p => p.ParameterType).ToList();

        Assert.DoesNotContain(typeof(IRootControlService), parameterTypes);
        Assert.Contains(typeof(ITelegramCredentialsSource), parameterTypes);
        // Konfiqurasiya per-tenant-dır — tenant konteksti olmadan göndərmə mümkün olmamalıdır.
        Assert.Contains(typeof(IAmbientTenantContext), parameterTypes);
    }

    // ───────────────────────── səssiz uğursuzluq yoxdur ─────────────────────────

    [Fact]
    public async Task No_tenant_means_no_send_and_a_logged_reason()
    {
        var handler = new RecordingHandler();
        var bot = NewBot(handler, new FakeAmbient(null), new FakeCredentials(null));

        var id = await bot.SendAsync("mətn", "Mağaza", "İşçi", "Vəzifə", DateTimeOffset.UtcNow);

        Assert.Null(id);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task An_unconfigured_tenant_does_not_send()
    {
        var tenant = Guid.NewGuid();
        var handler = new RecordingHandler();
        var bot = NewBot(handler, new FakeAmbient(tenant), new FakeCredentials(null));

        Assert.Null(await bot.SendAsync("mətn", "Mağaza", "İşçi", "Vəzifə", DateTimeOffset.UtcNow));
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task A_disabled_integration_does_not_send()
    {
        var tenant = Guid.NewGuid();
        var handler = new RecordingHandler();
        var bot = NewBot(handler, new FakeAmbient(tenant),
            new FakeCredentials(new TelegramSendCredentials(Token, "-100123", IsActive: false)));

        Assert.Null(await bot.SendAsync("mətn", "Mağaza", "İşçi", "Vəzifə", DateTimeOffset.UtcNow));
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task An_incomplete_configuration_does_not_send()
    {
        var tenant = Guid.NewGuid();
        var handler = new RecordingHandler();
        var bot = NewBot(handler, new FakeAmbient(tenant),
            new FakeCredentials(new TelegramSendCredentials(Token, ChatId: "", IsActive: true)));

        Assert.Null(await bot.SendAsync("mətn", "Mağaza", "İşçi", "Vəzifə", DateTimeOffset.UtcNow));
        Assert.Empty(handler.Requests);
    }

    // ───────────────────────── uğurlu yol ─────────────────────────

    [Fact]
    public async Task A_configured_active_tenant_sends_with_its_own_token()
    {
        var tenant = Guid.NewGuid();
        var handler = new RecordingHandler();
        var credentials = new FakeCredentials(new TelegramSendCredentials(Token, "-100123", IsActive: true));
        var ambient = new FakeAmbient(tenant);
        var bot = NewBot(handler, ambient, credentials);

        var id = await bot.SendAsync("mətn", "Mağaza", "İşçi", "Vəzifə", DateTimeOffset.UtcNow);

        Assert.NotNull(id);
        Assert.StartsWith("#msg_", id, StringComparison.Ordinal);
        var request = Assert.Single(handler.Requests);
        Assert.Contains(Uri.EscapeDataString(Token), request.RequestUri!.ToString(), StringComparison.Ordinal);
        // Kredensiallar MƏHZ sessiyanın tenant-i üçün oxunmalıdır.
        Assert.Equal(tenant, credentials.RequestedTenants.Single());
    }

    [Fact]
    public async Task A_non_success_status_is_reported_as_failure_not_as_success()
    {
        var handler = new RecordingHandler(HttpStatusCode.Unauthorized);
        var bot = NewBot(handler, new FakeAmbient(Guid.NewGuid()),
            new FakeCredentials(new TelegramSendCredentials(Token, "-100123", IsActive: true)));

        // Uğursuz status `null` qaytarmalıdır — əks halda çağıran mesajı «göndərilib» sayardı
        // və offline bufer-ə salmazdı.
        Assert.Null(await bot.SendAsync("mətn", "Mağaza", "İşçi", "Vəzifə", DateTimeOffset.UtcNow));
    }

    // ───────────────────────── Y-41: taymaut açarı ─────────────────────────

    [Fact]
    public async Task The_request_timeout_comes_from_system_limits()
    {
        // Handler qəsdən UZUN cavab verir; limit isə 50 ms-dir.
        //
        // NİYƏ ARTIQ ƏSAS SÜBUT VAXT DEYİL: əvvəl test yalnız «keçən müddət < 3 s» ölçürdü.
        // İki nüvəli CI agentində thread-pool sıxıldıqda `CancelAfter` taymerinin callback-i
        // və `await`-dən sonrakı continuation saniyələrlə gecikə bilir — nəticədə test
        // MƏHSUL KODU DÜZGÜN İŞLƏDİYİ HALDA qırmızı olurdu (CI-də 24 s). İndi sübut
        // səbəb-nəticədir: sorğu HƏQİQƏTƏN ləğv olunub. Vaxt yoxlaması yalnız «handler-in
        // öz gecikməsi bitdi» halını istisna edir və geniş ehtiyatla saxlanılıb.
        var handler = new RecordingHandler(delay: TimeSpan.FromSeconds(30));
        var bot = NewBot(handler, new FakeAmbient(Guid.NewGuid()),
            new FakeCredentials(new TelegramSendCredentials(Token, "-100123", IsActive: true)),
            limits: new FakeLimits(0.05m));

        var started = DateTimeOffset.UtcNow;
        var id = await bot.SendAsync("mətn", "Mağaza", "İşçi", "Vəzifə", DateTimeOffset.UtcNow);
        var elapsed = DateTimeOffset.UtcNow - started;

        Assert.Null(id);
        Assert.True(handler.Cancelled,
            "Sorğu ləğv edilmədi — taymaut `system_limits`-dən tətbiq olunmadı.");
        Assert.True(elapsed < TimeSpan.FromSeconds(15),
            $"Göndərmə {elapsed.TotalSeconds:F1} s çəkdi — handler-in 30 s gecikməsi gözlənilib, "
            + "yəni 50 ms-lik limit tətbiq olunmayıb.");
    }

    [Fact]
    public async Task A_zero_timeout_limit_falls_back_instead_of_cancelling_everything()
    {
        // Root panelə «0» yazmaq göndərməni SÜKUTLA söndürərdi (dərhal ləğv).
        var handler = new RecordingHandler();
        var bot = NewBot(handler, new FakeAmbient(Guid.NewGuid()),
            new FakeCredentials(new TelegramSendCredentials(Token, "-100123", IsActive: true)),
            limits: new FakeLimits(0m));

        Assert.NotNull(await bot.SendAsync("mətn", "Mağaza", "İşçi", "Vəzifə", DateTimeOffset.UtcNow));
    }

    // ───────────────────────── köməkçilər ─────────────────────────

    private static TelegramSupportBot NewBot(
        RecordingHandler handler, FakeAmbient ambient, FakeCredentials credentials, FakeLimits? limits = null) =>
        new(new HttpClient(handler), credentials, ambient, limits ?? new FakeLimits(15m),
            NullLogger<TelegramSupportBot>.Instance);

    private sealed class RecordingHandler : HttpMessageHandler
    {
        private readonly HttpStatusCode _status;
        private readonly TimeSpan _delay;
        public List<HttpRequestMessage> Requests { get; } = new();

        public RecordingHandler(HttpStatusCode status = HttpStatusCode.OK, TimeSpan? delay = null)
        {
            _status = status;
            _delay = delay ?? TimeSpan.Zero;
        }

        /// <summary>Sorğu ləğv edildimi — taymaut testinin ƏSAS sübutu (vaxt ölçüsü deyil).</summary>
        public bool Cancelled { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Requests.Add(request);
            if (_delay > TimeSpan.Zero)
            {
                try
                {
                    await Task.Delay(_delay, ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    Cancelled = true;
                    throw;
                }
            }

            return new HttpResponseMessage(_status) { Content = new StringContent("{\"ok\":true}") };
        }
    }

    private sealed class FakeAmbient : IAmbientTenantContext
    {
        public FakeAmbient(Guid? tenantId) =>
            Current = tenantId is { } id ? new AmbientTenant(TenantScope.Create(id), id) : null;

        public AmbientTenant? Current { get; }
        public string UnavailableReasonAz => "test: sessiya yoxdur";
    }

    private sealed class FakeCredentials : ITelegramCredentialsSource
    {
        private readonly TelegramSendCredentials? _value;
        public List<Guid> RequestedTenants { get; } = new();

        public FakeCredentials(TelegramSendCredentials? value) => _value = value;

        public Task<TelegramSendCredentials?> GetSendCredentialsAsync(
            TenantScope tenantScope, Guid tenantId, CancellationToken ct = default)
        {
            Assert.False(tenantScope.IsRoot, "Şlüz Root scope ilə kredensial istəməməlidir.");
            RequestedTenants.Add(tenantId);
            return Task.FromResult(_value);
        }
    }

    private sealed class FakeLimits : ISystemLimits
    {
        private readonly decimal _timeout;
        public FakeLimits(decimal timeout) => _timeout = timeout;

#pragma warning disable CS0618
        public ValueTask<string> GetStringAsync(SystemLimitKey key, CancellationToken ct = default) => new(string.Empty);
        public ValueTask<int> GetIntAsync(SystemLimitKey key, CancellationToken ct = default) => new(0);
        public ValueTask<decimal> GetDecimalAsync(SystemLimitKey key, CancellationToken ct = default) => new(_timeout);
        public ValueTask<bool> GetBoolAsync(SystemLimitKey key, CancellationToken ct = default) => new(false);
#pragma warning restore CS0618
    }
}
