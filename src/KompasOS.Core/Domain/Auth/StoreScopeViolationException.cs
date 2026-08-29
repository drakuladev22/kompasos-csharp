using System;

namespace KompasOS.Core.Domain.Auth;

/// <summary>
/// Store-scope violation cəhdi aşkarlandıqda atılan struktur zəmanət istisnası
/// (Batch D — Wave 8). <see cref="TenantMismatchException"/>-nin store-səviyyəli analoqu:
/// Store Manager başqa mağazanın record-una toxunmaq istədikdə atılır.
/// <para>
/// <b>Niyə ayrı istisna (TenantMismatchException-in içinə salınmadı):</b> RLS piramidası iki
/// qatdır — tenant (cross-tenant sızma) və store (tenant içində rol pəncərəsi). Audit
/// pipeline-ı hər ikisini AYRICA sinifə görə yönləndirə bilməlidir; ümumi Exception ilə
/// birləşdirmək "tenant leakage" hadisələrini "Store Manager öz vəzifəsindən kənarda əməliyyat
/// cəhdi etdi" hadisələrindən fərqləndirmir. Fərqli response-lar: birincisi
/// təcili incident (P0), ikincisi rutin authorization refusal (P2).
/// </para>
/// <para>
/// <b>Niyə store ID-si maskalanır:</b> istisna mesajı loga, xəta ekranına və potensial client-ə
/// düşə bilər. Tam GUID başqa mağazanın mövcudluğunu təsdiq edərdi (existence disclosure).
/// Eynən <see cref="TenantMismatchException"/> — son 4 hex kifayət qədər debug siqnalıdır.
/// </para>
/// </summary>
public sealed class StoreScopeViolationException : Exception
{
    /// <summary>Aktorun cari store scope-u.</summary>
    public StoreScope ActorScope { get; }

    /// <summary>Aktorun toxunmaq istədiyi (icazə verilməyən) mağaza ID-si.</summary>
    public Guid AttemptedStoreId { get; }

    /// <summary>Hansı əməliyyat zamanı aşkarlanıb (audit üçün).</summary>
    public string Operation { get; }

    /// <summary>
    /// Struktur zəmanət istisnalarını adi biznes xətalarından ayıran flag.
    /// Audit sink və telemetry pipeline-ı bu flag-a görə yönləndirmə edir.
    /// </summary>
    public bool IsSecurityCritical => true;

    public StoreScopeViolationException(StoreScope actorScope, Guid attemptedStoreId, string operation)
        : base(BuildMessage(actorScope, attemptedStoreId, operation))
    {
        ActorScope = actorScope ?? throw new ArgumentNullException(nameof(actorScope));
        AttemptedStoreId = attemptedStoreId;
        Operation = operation ?? throw new ArgumentNullException(nameof(operation));
    }

    private static string BuildMessage(StoreScope scope, Guid attempted, string operation)
    {
        if (scope is null)
            throw new ArgumentNullException(nameof(scope));
        if (operation is null)
            throw new ArgumentNullException(nameof(operation));

        // Category və mağaza sayı mesajda görünür — "1 mağazalı Store Manager 42 mağazaya
        // toxunmağa çalışdı" audit-də anlamlı, amma konkret ID-lər gizli qalır.
        return $"Store scope violation during '{operation}': actor category={scope.Category}, " +
               $"authorized stores={scope.StoreIds.Count}, attempted …{Mask(attempted)}.";
    }

    private static string Mask(Guid id)
    {
        var hex = id.ToString("N");
        return hex.Substring(hex.Length - 4);
    }
}
