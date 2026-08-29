using System;
using System.Threading;
using System.Threading.Tasks;

namespace KompasOS.Core.Interfaces;

/// <summary>
/// SPEC bölmə 8 — Master License Panel-in aktoruna icazə yoxlaması.
/// <para>
/// <b>Niyə <see cref="IPermissionService"/>-dən AYRI:</b> Master aktoru tenant Root-undan MÜQAVILƏN
/// AYRIDIR — müştəri Root-u öz tenant-ında Master səlahiyyəti qazanmamalıdır. İcazə mTLS klient
/// sertifikatı əsasında verilir (Infrastructure impl-i sertifikat zəncirini yoxlayacaq); tenant
/// tərəfli <c>permission_flags</c> bu qərara daxil olmur.
/// </para>
/// <para>
/// <b>Master aktoru anonim deyil:</b> sertifikatın CN/subject-ı Master işçinin identifikatorunu
/// təmin edir və audit sətirlərində bu identifikator saxlanır — vendor tərəfli qərarların da
/// izlənilməsi mümkün olsun.
/// </para>
/// </summary>
public interface IMasterAuthGuard
{
    /// <summary>Verilmiş aktor Master License Panel-ə giriş edə bilər? (mTLS sertifikatı doğrulanıb.)</summary>
    Task<bool> IsMasterActorAsync(Guid actorId, CancellationToken ct = default);
}
