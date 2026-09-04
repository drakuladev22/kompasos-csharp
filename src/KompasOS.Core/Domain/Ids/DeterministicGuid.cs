using System;
using System.Security.Cryptography;
using System.Text;

namespace KompasOS.Core.Domain.Ids;

/// <summary>
/// Ad-əsaslı (name-based) determinist GUID istehsalı — eyni giriş HƏMİŞƏ eyni GUID verir.
/// <para>
/// <b>Nə üçün lazımdır:</b> idempotentlik açarları. <c>Guid.NewGuid()</c> hər çağırışda
/// fərqlidir, yəni "retry / ikiqat klik ikinci sətir yaratmasın" zəmanətini VERƏ BİLMİR —
/// çağıran tərəf açarı haradasa saxlamalı olur. Determinist açar isə mənbə qeydin ID-sindən
/// (məs. <c>leave_request_id</c>) yenidən HESABLANIR: proses çökdükdən sonra da eyni çıxır.
/// </para>
/// <para>
/// <b>SHA-256, RFC 4122 v5 (SHA-1) DEYİL:</b> nəticə xarici sistemlə v5 kimi uzlaşdırılmır,
/// yalnız daxili açar rolunu oynayır — ona görə köhnəlmiş SHA-1-ə ehtiyac yoxdur. Version
/// nibble RFC 9562 «custom» (v8) kimi yazılır ki, GUID-in random (v4) olmadığı oxunanda görünsün.
/// Heş burada TƏHLÜKƏSİZLİK məqsədi daşımır (sirr saxlamır), yalnız yayılmış törəmədir.
/// </para>
/// </summary>
public static class DeterministicGuid
{
    /// <summary>
    /// <paramref name="namespaceId"/> + <paramref name="name"/> cütündən determinist GUID.
    /// Fərqli namespace eyni adla toqquşmur (məs. "leave→fine" açarı "leave→task" açarından ayrıdır).
    /// </summary>
    public static Guid Create(Guid namespaceId, string name)
    {
        if (name is null) throw new ArgumentNullException(nameof(name));

        // Namespace big-endian (RFC bayt sırası) — .NET-in little-endian Guid layout-u
        // platformadan asılı nəticə verməsin deyə açıq şəkildə çevrilir.
        var buffer = new byte[16 + Encoding.UTF8.GetByteCount(name)];
        WriteBigEndian(namespaceId, buffer);
        Encoding.UTF8.GetBytes(name, 0, name.Length, buffer, 16);

        var hash = SHA256.HashData(buffer);

        var bytes = new byte[16];
        Array.Copy(hash, 0, bytes, 0, 16);
        bytes[6] = (byte)((bytes[6] & 0x0F) | 0x80);   // version 8 — «custom» (RFC 9562)
        bytes[8] = (byte)((bytes[8] & 0x3F) | 0x80);   // variant RFC 4122

        return FromBigEndian(bytes);
    }

    private static void WriteBigEndian(Guid value, byte[] destination)
    {
        var bytes = value.ToByteArray();       // .NET: ilk 3 sahə little-endian
        destination[0] = bytes[3]; destination[1] = bytes[2]; destination[2] = bytes[1]; destination[3] = bytes[0];
        destination[4] = bytes[5]; destination[5] = bytes[4];
        destination[6] = bytes[7]; destination[7] = bytes[6];
        Array.Copy(bytes, 8, destination, 8, 8);
    }

    private static Guid FromBigEndian(byte[] bigEndian)
    {
        var bytes = new byte[16];
        bytes[0] = bigEndian[3]; bytes[1] = bigEndian[2]; bytes[2] = bigEndian[1]; bytes[3] = bigEndian[0];
        bytes[4] = bigEndian[5]; bytes[5] = bigEndian[4];
        bytes[6] = bigEndian[7]; bytes[7] = bigEndian[6];
        Array.Copy(bigEndian, 8, bytes, 8, 8);
        return new Guid(bytes);
    }
}
