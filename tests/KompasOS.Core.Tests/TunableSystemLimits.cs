using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Policies;

namespace KompasOS.Core.Tests;

/// <summary>
/// «Root İdarə Mərkəzi»nin test qarşılığı: <see cref="DefaultLimits"/> cədvəlini əsas götürür,
/// üzərinə açar-açar override qoymağa imkan verir.
///
/// <para>
/// <b>Niyə ayrıca sinif:</b> Y-22…Y-33 paketinin bütün testləri eyni sualı verir — «sahibkar
/// parametri dəyişəndə hesablama HƏQİQƏTƏN dəyişirmi?». Hər test faylında ayrıca stub yazmaq
/// həmin sualın cavabını fayldan-fayla fərqli edərdi; bir yerdə saxlamaq isə «default =
/// DefaultLimits» invariantını da kilidləyir (sinif sabitləri ilə cədvəl arasındakı Y-33
/// ziddiyyəti məhz iki ayrı defoltdan doğmuşdu).
/// </para>
/// </summary>
public sealed class TunableSystemLimits : ISystemLimits
{
    private readonly Dictionary<SystemLimitKey, string> _overrides = new();

    /// <summary>Root panelindən dəyər təyin edilməsinin qarşılığı (zəncirlənə bilir).</summary>
    public TunableSystemLimits Set(SystemLimitKey key, string value)
    {
        _overrides[key] = value;
        return this;
    }

    public TunableSystemLimits Set(SystemLimitKey key, int value) =>
        Set(key, value.ToString(CultureInfo.InvariantCulture));

    public TunableSystemLimits Set(SystemLimitKey key, decimal value) =>
        Set(key, value.ToString(CultureInfo.InvariantCulture));

    private string Raw(SystemLimitKey key) =>
        _overrides.TryGetValue(key, out var v) ? v : DefaultLimits.Get(key) ?? string.Empty;

#pragma warning disable CS0618 // köhnə (tenant-siz) imzalar — use case-lər yeni overload-u çağırır
    public ValueTask<string> GetStringAsync(SystemLimitKey key, CancellationToken ct = default)
        => ValueTask.FromResult(Raw(key));

    public ValueTask<int> GetIntAsync(SystemLimitKey key, CancellationToken ct = default)
        => ValueTask.FromResult(int.TryParse(Raw(key), NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : 0);

    public ValueTask<decimal> GetDecimalAsync(SystemLimitKey key, CancellationToken ct = default)
        => ValueTask.FromResult(decimal.TryParse(Raw(key), NumberStyles.Number, CultureInfo.InvariantCulture, out var v) ? v : 0m);

    public ValueTask<bool> GetBoolAsync(SystemLimitKey key, CancellationToken ct = default)
        => ValueTask.FromResult(Raw(key).Trim().ToLowerInvariant() is "1" or "true" or "yes" or "on");
#pragma warning restore CS0618

    // Tenant-scope-lu overload-lar interfeysin DEFOLT implementasiyasına (yuxarıdakı köhnə
    // imzalara) düşür — test adapterində tenant ayrımı yoxdur, çünki hər test bir tenant
    // ilə işləyir. Ona görə burada override edilmirlər.
}
