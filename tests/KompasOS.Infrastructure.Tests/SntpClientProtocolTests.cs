using System;
using KompasOS.Infrastructure.Timekeeping;
using Xunit;

namespace KompasOS.Infrastructure.Tests;

/// <summary>
/// FAZA 6 / K-08 — SNTP (RFC 4330) paket təhlili və qapıları.
///
/// <para>
/// <b>Niyə şəbəkəsiz test:</b> real UDP/123 sorğusu nə deterministikdir, nə də CI-da əlçatan.
/// <see cref="SntpClient.Parse"/> məhz bu səbəbdən soketdən AYRILIB — protokol qaydaları
/// (spoof qapısı, stratum hüdudları, gecikmə həddi) burada sübut olunur.
/// </para>
/// </summary>
public class SntpClientProtocolTests
{
    private const double T1 = 1_800_000_000.0;   // sorğunun göndərilmə anı (unix saniyə)

    [Fact]
    public void Duzgun_Cavab_Ofset_Ve_Gecikmeni_Hesablayir()
    {
        // Server 30 saniyə İRƏLİDƏDİR, gediş-dönüş 0.2 s.
        var packet = Response(originate: T1, receive: T1 + 30.1, transmit: T1 + 30.1, stratum: 2);

        var sample = SntpClient.Parse("srv", packet, T1, T1 + 0.2, TimeSpan.FromSeconds(2), 0);

        Assert.Equal(30.0, sample.OffsetSeconds, 3);
        Assert.Equal(0.2, sample.DelaySeconds, 3);
        Assert.Equal(2, sample.Stratum);
    }

    [Fact]
    public void Originate_Uygun_Gelmirse_Paket_REDD_EDILIR()
    {
        // Spoof / köhnə paket qapısı: cavab BİZİM sorğumuza aid olmalıdır. Bu yoxlama
        // olmasaydı, hücumçu ixtiyari «vaxt» paketi göndərib saatı istədiyi kimi
        // «təsdiqlədə» bilərdi.
        var packet = Response(originate: T1 + 5, receive: T1, transmit: T1, stratum: 2);

        Assert.Throws<NtpException>(
            () => SntpClient.Parse("srv", packet, T1, T1 + 0.1, TimeSpan.FromSeconds(2), 0));
    }

    [Theory]
    [InlineData(0)]    // kiss-of-death
    [InlineData(16)]   // sinxronlaşdırılmayıb
    [InlineData(255)]
    public void Etibarsiz_Stratum_REDD_EDILIR(int stratum)
    {
        var packet = Response(originate: T1, receive: T1, transmit: T1, stratum: stratum);

        Assert.Throws<NtpException>(
            () => SntpClient.Parse("srv", packet, T1, T1 + 0.1, TimeSpan.FromSeconds(2), 0));
    }

    [Fact]
    public void Bos_Transmit_Mohuru_REDD_EDILIR()
    {
        var packet = Response(originate: T1, receive: T1, transmit: 0, stratum: 2);

        Assert.Throws<NtpException>(
            () => SntpClient.Parse("srv", packet, T1, T1 + 0.1, TimeSpan.FromSeconds(2), 0));
    }

    [Fact]
    public void Server_Modu_Deyilse_REDD_EDILIR()
    {
        var packet = Response(originate: T1, receive: T1, transmit: T1, stratum: 2);
        packet[0] = 0x1B;   // mode=3 (klient) — server cavabı deyil

        Assert.Throws<NtpException>(
            () => SntpClient.Parse("srv", packet, T1, T1 + 0.1, TimeSpan.FromSeconds(2), 0));
    }

    [Fact]
    public void Cox_Boyuk_Gedis_Donus_REDD_EDILIR()
    {
        // Ölçü xətası sürüşmənin özündən böyük ola bilər — belə ölçmə etibarsızdır.
        var packet = Response(originate: T1, receive: T1, transmit: T1, stratum: 2);

        Assert.Throws<NtpException>(
            () => SntpClient.Parse("srv", packet, T1, T1 + 9.0, TimeSpan.FromSeconds(2), 0));
    }

    [Fact]
    public void Qisa_Paket_REDD_EDILIR()
    {
        Assert.Throws<NtpException>(
            () => SntpClient.Parse("srv", new byte[20], T1, T1 + 0.1, TimeSpan.FromSeconds(2), 0));
    }

    [Fact]
    public void Mohur_Yazilib_Oxunanda_Deyer_Qorunur()
    {
        var buffer = new byte[48];
        SntpClient.WriteNtpTimestamp(buffer, 40, T1 + 0.25);

        Assert.Equal(T1 + 0.25, SntpClient.ReadNtpTimestamp(buffer, 40), 6);
    }

    /// <summary>Etibarlı SNTP server cavabı (LI=0, VN=4, Mode=4).</summary>
    private static byte[] Response(double originate, double receive, double transmit, int stratum)
    {
        var packet = new byte[48];
        packet[0] = 0x24;                 // 0b00_100_100 → LI=0, VN=4, Mode=4
        packet[1] = (byte)stratum;
        SntpClient.WriteNtpTimestamp(packet, 24, originate);
        SntpClient.WriteNtpTimestamp(packet, 32, receive);
        if (transmit == 0)
        {
            // sıfır möhür — «server saatı yoxdur» halı
            Array.Clear(packet, 40, 8);
        }
        else
        {
            SntpClient.WriteNtpTimestamp(packet, 40, transmit);
        }
        return packet;
    }
}
