using System;
using System.Buffers.Binary;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;

namespace KompasOS.Infrastructure.Timekeeping;

/// <summary>
/// Bir uğurlu SNTP ölçməsi.
/// </summary>
/// <param name="Server">Cavab verən server.</param>
/// <param name="OffsetSeconds">Serverin saatı − yerli saat. MÜSBƏT → yerli saat GERİ qalır.</param>
/// <param name="DelaySeconds">Gediş-dönüş gecikməsi — ölçmənin dəqiqlik göstəricisi.</param>
/// <param name="Stratum">Serverin stratum dəyəri.</param>
/// <param name="MeasuredAtTicks">
/// <see cref="Environment.TickCount64"/> anı — köhnəlmə hesabı üçün.
/// <b>Divar saatı İSTİFADƏ OLUNMUR:</b> saatın etibarlılığını saatın özü ilə ölçmək dövri
/// məntiqdir və istifadəçi OS saatını dəyişdirəndə «yaş» hesabı da saxtalaşardı
/// (Python <c>NtpSample.measured_at_monotonic</c> ilə eyni qərar).
/// </param>
public sealed record NtpSample(
    string Server,
    double OffsetSeconds,
    double DelaySeconds,
    int Stratum,
    long MeasuredAtTicks);

/// <summary>SNTP sorğusu uğursuz oldu — daxili siqnal, istifadəçiyə çıxarılmır.</summary>
public sealed class NtpException : Exception
{
    public NtpException(string message, Exception? inner = null) : base(message, inner) { }
}

/// <summary>
/// FAZA 6 / K-08 — asılılıqsız SNTP (RFC 4330) klienti.
///
/// <para>
/// <b>Niyə xarici kitabxana yoxdur:</b> protokol 48 baytlıq bir UDP paketidir; əlavə NuGet
/// asılılığı tədarük zənciri riskini artırar. Python porti də (<c>infrastructure/timekeeping/ntp.py</c>)
/// eyni səbəblə <c>ntplib</c>-dən imtina edib və bu sinif onun HƏRFİ ekvivalentidir —
/// eyni sahə ofsetləri, eyni doğrulamalar, eyni ofset/gecikmə düsturu.
/// </para>
///
/// <para>
/// <b>Doğrulamalar (hamısı Python-dan):</b> mode=4 (server cavabı), stratum 1–15 (0 =
/// «kiss-of-death», 16+ = sinxronlaşdırılmayıb), <c>transmit</c> sıfır deyil, <c>originate</c>
/// bizim göndərdiyimiz möhürlə üst-üstə düşür (spoof/köhnə paket qapısı) və gediş-dönüş
/// gecikməsi hədd daxilindədir (ölçü xətası sürüşmənin özündən böyük olmasın).
/// </para>
///
/// <para>
/// <b>Timeout MƏCBURİDİR:</b> <see cref="QueryAsync"/> həmişə açıq timeout ilə çağırılır —
/// mağaza şəbəkəsində UDP/123 səssizcə düşə bilər və taymautsuz sorğu arxa fon işçisini
/// əbədi asardı.
/// </para>
/// </summary>
public sealed class SntpClient
{
    /// <summary>NTP dövrü 1900-01-01, Unix dövrü 1970-01-01 — aradakı saniyə fərqi.</summary>
    internal const long NtpUnixDelta = 2_208_988_800L;

    internal const int NtpPacketSize = 48;

    /// <summary>LI=0 (xəbərdarlıq yox), VN=4 (versiya), Mode=3 (klient) → 0b00_100_011.</summary>
    internal const byte NtpClientHeader = 0x23;

    internal const int NtpPort = 123;

    /// <summary>Cavab paketində Mode sahəsi 4 (server) olmalıdır.</summary>
    internal const int NtpServerMode = 4;

    internal const int MinStratum = 1;
    internal const int MaxStratum = 15;

    /// <summary>2^32 — fraksiya hissəsinin böləni.</summary>
    internal const double FractionDivisor = 4_294_967_296.0;

    /// <summary>Originate timestamp bu dəqiqliklə üst-üstə düşməlidir (saniyə).</summary>
    internal const double OriginateToleranceSeconds = 1e-3;

    /// <summary>
    /// Bir serverdən ölçmə alır. Uğursuzluqda <see cref="NtpException"/>.
    /// </summary>
    /// <param name="server">Host adı və ya IP.</param>
    /// <param name="timeout">Soket taymautu — <c>NTP_QUERY_TIMEOUT_SECONDS</c>-dən gəlir.</param>
    /// <param name="maxRoundTrip">Qəbul edilən maksimum gediş-dönüş — <c>NTP_MAX_ROUND_TRIP_SECONDS</c>.</param>
    public async Task<NtpSample> QueryAsync(
        string server, TimeSpan timeout, TimeSpan maxRoundTrip, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(server)) throw new ArgumentException("Server boş ola bilməz.", nameof(server));

        var packet = new byte[NtpPacketSize];
        packet[0] = NtpClientHeader;

        using var udp = new UdpClient(AddressFamily.InterNetwork);
        // `Task.WhenAny` ilə deyil, LİNKLƏNMİŞ token + `CancelAfter` ilə: WhenAny halında
        // yetim `ReceiveAsync` task-ı arxa fonda soketə bağlı qalır və `Dispose`-dan sonra
        // idarə olunmayan istisna atır (fire-and-forget qüsur sinfi — CLAUDE.md konkurrensiya qeydi).
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout);

        double t1, t4;
        byte[] data;
        var measuredAtTicks = Environment.TickCount64;
        try
        {
            t1 = UnixSeconds(DateTimeOffset.UtcNow);
            // Transmit Timestamp (offset 40) — server bunu `originate` kimi geri qaytarır və
            // cavabın MƏHZ bizim sorğumuza aid olduğunu yoxlamağa imkan verir.
            WriteNtpTimestamp(packet, 40, t1);

            await udp.SendAsync(packet, packet.Length, server, NtpPort).WaitAsync(cts.Token).ConfigureAwait(false);
            var result = await udp.ReceiveAsync(cts.Token).ConfigureAwait(false);
            t4 = UnixSeconds(DateTimeOffset.UtcNow);
            data = result.Buffer;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;   // proqram bağlanır — bu, NTP nasazlığı DEYİL.
        }
        catch (OperationCanceledException ex)
        {
            throw new NtpException($"{server}: taymaut ({timeout.TotalSeconds:0.##} s)", ex);
        }
        catch (SocketException ex)
        {
            throw new NtpException($"{server}: {ex.Message}", ex);
        }

        return Parse(server, data, t1, t4, maxRoundTrip, measuredAtTicks);
    }

    /// <summary>
    /// Cavab paketinin təhlili — şəbəkədən AYRILMIŞDIR ki, protokol qaydaları soket olmadan
    /// test edilə bilsin (spoof qapısı, stratum hüdudları, gecikmə həddi).
    /// </summary>
    internal static NtpSample Parse(
        string server, byte[] data, double t1, double t4, TimeSpan maxRoundTrip, long measuredAtTicks)
    {
        if (data.Length < NtpPacketSize)
            throw new NtpException($"{server}: qısa paket ({data.Length} bayt)");

        var mode = data[0] & 0b111;
        int stratum = data[1];
        if (mode != NtpServerMode)
            throw new NtpException($"{server}: gözlənilməz mode={mode}");
        if (stratum is < MinStratum or > MaxStratum)
            // Stratum 0 «kiss-of-death» paketidir (məs. "RATE" — çox tez-tez sorğu).
            // Bunu vaxt kimi qəbul etmək təhlükəlidir.
            throw new NtpException($"{server}: etibarsız stratum={stratum}");

        var originate = ReadNtpTimestamp(data, 24);
        var receive = ReadNtpTimestamp(data, 32);
        var transmit = ReadNtpTimestamp(data, 40);

        if (transmit == 0.0)
            throw new NtpException($"{server}: boş transmit timestamp");
        if (Math.Abs(originate - t1) > OriginateToleranceSeconds)
            // Cavab bizim sorğumuza aid deyil → spoofing və ya köhnə paket.
            throw new NtpException($"{server}: originate timestamp uyğun gəlmir");

        var offset = ((receive - t1) + (transmit - t4)) / 2.0;
        var delay = Math.Max(0.0, (t4 - t1) - (transmit - receive));
        if (delay > maxRoundTrip.TotalSeconds)
            throw new NtpException($"{server}: gecikmə çox böyükdür ({delay:0.##} s)");

        return new NtpSample(server, offset, delay, stratum, measuredAtTicks);
    }

    internal static double UnixSeconds(DateTimeOffset moment) =>
        moment.ToUnixTimeMilliseconds() / 1000.0;

    internal static void WriteNtpTimestamp(byte[] buffer, int offset, double unixSeconds)
    {
        var seconds = (uint)((long)unixSeconds + NtpUnixDelta);
        var fraction = (uint)((unixSeconds - Math.Floor(unixSeconds)) * FractionDivisor);
        BinaryPrimitives.WriteUInt32BigEndian(buffer.AsSpan(offset, 4), seconds);
        BinaryPrimitives.WriteUInt32BigEndian(buffer.AsSpan(offset + 4, 4), fraction);
    }

    internal static double ReadNtpTimestamp(byte[] buffer, int offset)
    {
        var seconds = BinaryPrimitives.ReadUInt32BigEndian(buffer.AsSpan(offset, 4));
        var fraction = BinaryPrimitives.ReadUInt32BigEndian(buffer.AsSpan(offset + 4, 4));
        if (seconds == 0 && fraction == 0) return 0.0;
        return (seconds - (double)NtpUnixDelta) + fraction / FractionDivisor;
    }
}
