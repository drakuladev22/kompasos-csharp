using System;
using KompasOS.Core.Domain.Auth;

namespace KompasOS.UI.Services;

/// <summary>
/// Cari admin-tier istifadəçinin rolu/ID-si və auth vəziyyəti. Bütün ekranlar
/// <see cref="IsAuthenticated"/>-a görə görünmə qərarı verir — "GÖRMƏK = SƏLAHİYYƏTİN
/// OLMASI" qaydası (bax CLAUDE.md). Post-login mutasiya YALNIZ
/// <see cref="SetAuthenticatedActor"/> vasitəsilə olmalıdır; <c>ActorId</c>/<c>ActorRole</c>
/// setter-ləri geriyə uyğunluq üçün qalır, amma yeni kod işlətməməlidir.
/// </summary>
public interface ICurrentActorContext
{
    Guid ActorId { get; set; }
    SystemRole ActorRole { get; set; }
    TenantScope CurrentScope { get; }
    StoreScope CurrentStoreScope { get; }

    /// <summary>
    /// Login uğurlu olanadək <c>false</c>. UI navigasiya guard-ı və menu building
    /// yalnız buna görə qərar verir — dev bootstrap rolu (Root placeholder) menu açmasın.
    /// </summary>
    bool IsAuthenticated { get; }

    /// <summary>
    /// Auth vəziyyəti dəyişəndə (login/logout) atəşlənir. UI thread-ə marshaling
    /// abunəçinin öhdəsindədir.
    /// </summary>
    event EventHandler AuthChanged;

    /// <summary>
    /// Login uğurlu olanda çağırılan YEGANE mutasiya nöqtəsi. Bütün dörd sahə atomik
    /// yenilənir, sonra <see cref="AuthChanged"/> atəşlənir.
    /// </summary>
    void SetAuthenticatedActor(Guid actorId, SystemRole role, TenantScope scope, StoreScope storeScope);

    /// <summary>
    /// Sign-out: həssas sahələri təmizləyir (actor id, scope), <see cref="IsAuthenticated"/>-i
    /// false edir və <see cref="AuthChanged"/>-ı atəşlə. Fire-dən ƏVVƏL təmizlik olur —
    /// abunəçilər boş vəziyyət görsün.
    /// </summary>
    void SignOut();
}

public sealed class CurrentActorContext : ICurrentActorContext
{
    private readonly object _lock = new();

    // Default state: IsAuthenticated = false. Role Root olaraq qalır ki, ActorRole-a
    // birbaşa null-dereference edən köhnə kod (30+ yerdə oxunur) crash etməsin —
    // menu building "IsAuthenticated" yoxlamasından keçir, bu Role dev-də istifadə olunmur.
    public Guid ActorId { get; set; } = Guid.Empty;
    public SystemRole ActorRole { get; set; } = SystemRole.Root;

#pragma warning disable CS0618 // yalnız dev bootstrap; Batch A çıxış müqaviləsi (§3.5)
    public TenantScope CurrentScope { get; private set; } = TenantScope.ForTests(Guid.NewGuid());
    public StoreScope CurrentStoreScope { get; private set; }
#pragma warning restore CS0618

    public bool IsAuthenticated { get; private set; }

    public event EventHandler? AuthChanged;

    public CurrentActorContext()
    {
#pragma warning disable CS0618
        CurrentStoreScope = StoreScope.AllStores(CurrentScope);
#pragma warning restore CS0618
    }

    public void SetAuthenticatedActor(Guid actorId, SystemRole role, TenantScope scope, StoreScope storeScope)
    {
        if (actorId == Guid.Empty) throw new ArgumentException("Actor ID boş ola bilməz.", nameof(actorId));
        if (scope is null) throw new ArgumentNullException(nameof(scope));
        if (storeScope is null) throw new ArgumentNullException(nameof(storeScope));

        lock (_lock)
        {
            ActorId = actorId;
            ActorRole = role;
            CurrentScope = scope;
            CurrentStoreScope = storeScope;
            IsAuthenticated = true;
        }
        AuthChanged?.Invoke(this, EventArgs.Empty);
    }

    public void SignOut()
    {
        lock (_lock)
        {
            // Həssas sahələri fire-dən əvvəl təmizlə — abunəçi boş vəziyyət görsün.
            ActorId = Guid.Empty;
            ActorRole = SystemRole.Root;
#pragma warning disable CS0618
            CurrentScope = TenantScope.ForTests(Guid.NewGuid());
            CurrentStoreScope = StoreScope.AllStores(CurrentScope);
#pragma warning restore CS0618
            IsAuthenticated = false;
        }
        AuthChanged?.Invoke(this, EventArgs.Empty);
    }
}
