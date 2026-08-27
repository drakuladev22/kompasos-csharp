using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;

namespace KompasOS.Core.Interfaces;

/// <summary>
/// Login ekranı üçün aktiv işçilərin qısa siyahısı. RLS icazə verdiyi qədəri qaytarır;
/// verməzsə boş siyahı qayıdır — o zaman "manual daxil et" flow-una keçilir.
/// </summary>
public interface IEmployeeDirectory
{
    Task<IReadOnlyList<EmployeeSummary>> ListActiveAsync(CancellationToken cancellationToken = default);
}

public sealed record EmployeeSummary(Guid Id, string FullName, SystemRole Role, string? Position);
