using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;

namespace KompasOS.Core.Interfaces;

/// <summary>
/// #31 — «test məktubu göndər» portu.
///
/// <para>
/// <b>Niyə lazımdır:</b> SMTP quraşdırması yazılan an ilə ilk real xatırlatmanın getdiyi
/// an arasında GÜNLƏR ola bilər. Operator ayarı yazır, «yadda saxlanıldı» görür və səhv
/// port/parol olduğunu yalnız müştəri «məktub gəlmədi» deyəndə öyrənərdi. Test göndərişi
/// bu boşluğu bağlayır.
/// </para>
///
/// <para>
/// <b>Xatırlatma jurnalına TOXUNMUR:</b> test məktubu heç bir mərhələni «göndərildi»
/// möhürləmir — əks halda test etmək həmin müştərinin real xatırlatmasını LƏĞV edərdi.
/// </para>
/// </summary>
public interface ISmtpTestSender
{
    /// <summary>
    /// Verilmiş ünvana qısa test məktubu göndərir.
    /// <para>
    /// Uğursuzluqda istisna ATIR — çağıran ekran səbəbi göstərməlidir. Sükutla «göndərildi»
    /// demək testin yeganə məqsədini itirərdi.
    /// </para>
    /// </summary>
    Task SendTestAsync(TenantScope tenantScope, string toAddress, CancellationToken ct = default);
}
