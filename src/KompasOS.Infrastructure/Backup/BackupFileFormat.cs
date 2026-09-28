using System;
using System.Buffers.Binary;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using KompasOS.Core.Interfaces;

namespace KompasOS.Infrastructure.Backup;

/// <summary>
/// <c>.kbak</c> faylının quruluşu:
/// <code>
/// "KOMPASOS-BACKUP\n" (16 bayt) | versiya u16 | başlıq uzunluğu u32 | başlıq JSON (UTF-8)
/// parça*: bayraq u8 | şifrəli uzunluq u32 | şifrəli mətn | GCM etiketi (16)
/// </code>
///
/// <para>
/// <b>Başlıq ŞİFRƏSİZDİR, amma qorunur:</b> faylın NƏ olduğu (şirkət, tarix, açar izi)
/// şifrəsiz oxunur — məlumat isə yox. Başlığın SHA-256-sı hər parçanın əlavə doğrulama
/// məlumatına (AAD) daxildir: başlıqdakı tək bir bayt dəyişsə, bütün parçalar açılmır.
/// </para>
///
/// <para>
/// <b>Parçanın AAD-i = başlıq həşi + parça nömrəsi + «son parça» bayrağı.</b> Beləliklə parçaları
/// yerini dəyişmək, birini atmaq və ya faylı ortadan kəsmək AÇILIŞDA xəta verir — sükutla
/// natamam məlumat qaytarmır. Nonce = 4 baytlıq təsadüfi prefiks + 8 baytlıq parça nömrəsi:
/// eyni açarla heç vaxt təkrarlanmır (hər nüsxənin açarı da yenidir).
/// </para>
/// </summary>
public static class BackupFileFormat
{
    public static readonly byte[] Magic = Encoding.ASCII.GetBytes("KOMPASOS-BACKUP\n");
    public const ushort Version = 1;
    public const int DefaultChunkSize = 1024 * 1024;
    internal const int TagBytes = 16;
    internal const byte FinalFlag = 1;

    /// <summary>Başlığı yazır və onun həşini (AAD-in əsası) qaytarır.</summary>
    public static byte[] WriteHeader(Stream output, BackupFileHeader header)
    {
        var json = JsonSerializer.SerializeToUtf8Bytes(header);
        using var buffer = new MemoryStream();
        buffer.Write(Magic);
        Span<byte> u16 = stackalloc byte[2];
        BinaryPrimitives.WriteUInt16BigEndian(u16, Version);
        buffer.Write(u16);
        Span<byte> u32 = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(u32, (uint)json.Length);
        buffer.Write(u32);
        buffer.Write(json);

        var bytes = buffer.ToArray();
        output.Write(bytes);
        return SHA256.HashData(bytes);
    }

    /// <summary>Başlığı oxuyur; axın başlıqdan sonrakı ilk parçada qalır.</summary>
    public static (BackupFileHeader Header, byte[] HeaderHash) ReadHeader(Stream input)
    {
        var magic = ReadExactly(input, Magic.Length);
        if (!magic.AsSpan().SequenceEqual(Magic))
            throw new BackupException("Bu fayl KompasOS ehtiyat nüsxəsi deyil.");

        var versionBytes = ReadExactly(input, 2);
        var version = BinaryPrimitives.ReadUInt16BigEndian(versionBytes);
        if (version != Version)
            throw new BackupException($"Nüsxə formatının versiyası ({version}) bu proqramdan yenidir — proqramı yeniləyin.");

        var lengthBytes = ReadExactly(input, 4);
        var length = BinaryPrimitives.ReadUInt32BigEndian(lengthBytes);
        if (length is 0 or > 1024 * 1024)
            throw new BackupException("Nüsxə başlığı zədələnib.");
        var json = ReadExactly(input, (int)length);

        var header = JsonSerializer.Deserialize<BackupFileHeader>(json)
            ?? throw new BackupException("Nüsxə başlığı oxuna bilmədi.");

        var all = new byte[magic.Length + 2 + 4 + json.Length];
        magic.CopyTo(all, 0);
        versionBytes.CopyTo(all, magic.Length);
        lengthBytes.CopyTo(all, magic.Length + 2);
        json.CopyTo(all, magic.Length + 6);
        return (header, SHA256.HashData(all));
    }

    internal static byte[] Nonce(byte[] prefix, long index)
    {
        var nonce = new byte[12];
        prefix.AsSpan(0, 4).CopyTo(nonce);
        BinaryPrimitives.WriteInt64BigEndian(nonce.AsSpan(4), index);
        return nonce;
    }

    internal static byte[] Aad(byte[] headerHash, long index, byte flags)
    {
        var aad = new byte[headerHash.Length + 9];
        headerHash.CopyTo(aad, 0);
        BinaryPrimitives.WriteInt64BigEndian(aad.AsSpan(headerHash.Length), index);
        aad[^1] = flags;
        return aad;
    }

    internal static byte[] ReadExactly(Stream input, int count)
    {
        var buffer = new byte[count];
        var read = 0;
        while (read < count)
        {
            var n = input.Read(buffer, read, count - read);
            if (n == 0) throw new BackupException("Nüsxə faylı yarımçıqdır (gözlənilmədən bitdi).");
            read += n;
        }
        return buffer;
    }
}

/// <summary>Faylın şifrəsiz başlığı.</summary>
public sealed record BackupFileHeader(
    [property: JsonPropertyName("format")] string Format,
    [property: JsonPropertyName("tenantId")] Guid TenantId,
    [property: JsonPropertyName("createdAtUtc")] DateTimeOffset CreatedAtUtc,
    [property: JsonPropertyName("backupType")] string BackupType,
    [property: JsonPropertyName("appVersion")] string AppVersion,
    [property: JsonPropertyName("keyFingerprint")] string KeyFingerprint,
    [property: JsonPropertyName("chunkSize")] int ChunkSize,
    [property: JsonPropertyName("noncePrefix")] string NoncePrefix,
    [property: JsonPropertyName("wrappedDataKey")] string WrappedDataKey,
    [property: JsonPropertyName("privateKey")] ProtectedPrivateKey PrivateKey)
{
    public const string FormatName = "kompasos-backup";
}

/// <summary>
/// Yazı axını: düz mətni parçalara bölüb şifrələyir. <see cref="Complete"/> SON parçanı
/// (boş ola bilər) «son» bayrağı ilə yazır — onsuz fayl açılmır.
/// </summary>
public sealed class ChunkEncryptingStream : Stream
{
    private readonly Stream _output;
    private readonly AesGcm _aes;
    private readonly byte[] _headerHash;
    private readonly byte[] _noncePrefix;
    private readonly byte[] _buffer;
    private int _filled;
    private long _index;
    private bool _completed;

    public ChunkEncryptingStream(Stream output, byte[] dataKey, byte[] headerHash, byte[] noncePrefix, int chunkSize)
    {
        _output = output;
        _aes = new AesGcm(dataKey, BackupFileFormat.TagBytes);
        _headerHash = headerHash;
        _noncePrefix = noncePrefix;
        _buffer = new byte[chunkSize];
    }

    public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));

    public override void Write(ReadOnlySpan<byte> buffer)
    {
        if (_completed) throw new InvalidOperationException("Şifrəli axın artıq tamamlanıb.");
        while (!buffer.IsEmpty)
        {
            var take = Math.Min(buffer.Length, _buffer.Length - _filled);
            buffer[..take].CopyTo(_buffer.AsSpan(_filled));
            _filled += take;
            buffer = buffer[take..];
            if (_filled == _buffer.Length) EmitChunk(final: false);
        }
    }

    /// <summary>Son parçanı yazır. Təkrar çağırış heç nə etmir.</summary>
    public void Complete()
    {
        if (_completed) return;
        EmitChunk(final: true);
        _completed = true;
        _output.Flush();
    }

    private void EmitChunk(bool final)
    {
        var flags = final ? BackupFileFormat.FinalFlag : (byte)0;
        var plain = _buffer.AsSpan(0, _filled);
        var cipher = new byte[_filled];
        var tag = new byte[BackupFileFormat.TagBytes];
        _aes.Encrypt(BackupFileFormat.Nonce(_noncePrefix, _index), plain, cipher, tag,
            BackupFileFormat.Aad(_headerHash, _index, flags));

        Span<byte> head = stackalloc byte[5];
        head[0] = flags;
        BinaryPrimitives.WriteUInt32BigEndian(head[1..], (uint)cipher.Length);
        _output.Write(head);
        _output.Write(cipher);
        _output.Write(tag);

        CryptographicOperations.ZeroMemory(plain);
        _filled = 0;
        _index++;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _aes.Dispose();
        base.Dispose(disposing);
    }

    public override void Flush() { }
    public override bool CanRead => false;
    public override bool CanSeek => false;
    public override bool CanWrite => !_completed;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
}

/// <summary>
/// Oxu axını: parçaları ardıcıl açır. «Son» bayraqlı parça gəlmədən fayl bitərsə, yaxud
/// ondan sonra məlumat qalarsa — xəta (kəsilmiş və ya əlavə edilmiş fayl).
/// </summary>
public sealed class ChunkDecryptingStream : Stream
{
    private readonly Stream _input;
    private readonly AesGcm _aes;
    private readonly byte[] _headerHash;
    private readonly byte[] _noncePrefix;
    private readonly int _maxChunk;
    private byte[] _plain = Array.Empty<byte>();
    private int _position;
    private long _index;
    private bool _finalSeen;

    public ChunkDecryptingStream(Stream input, byte[] dataKey, byte[] headerHash, byte[] noncePrefix, int chunkSize)
    {
        _input = input;
        _aes = new AesGcm(dataKey, BackupFileFormat.TagBytes);
        _headerHash = headerHash;
        _noncePrefix = noncePrefix;
        _maxChunk = chunkSize;
    }

    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    public override int Read(Span<byte> buffer)
    {
        while (_position >= _plain.Length)
        {
            if (_finalSeen) return 0;
            if (!NextChunk()) return 0;
        }
        var take = Math.Min(buffer.Length, _plain.Length - _position);
        _plain.AsSpan(_position, take).CopyTo(buffer);
        _position += take;
        return take;
    }

    private bool NextChunk()
    {
        var first = _input.ReadByte();
        if (first < 0)
            throw new BackupException("Nüsxə faylı yarımçıqdır — son parça yoxdur (fayl kəsilib).");
        var flags = (byte)first;
        if (flags is not (0 or BackupFileFormat.FinalFlag))
            throw new BackupException("Nüsxə faylı zədələnib (naməlum parça bayrağı).");

        var length = BinaryPrimitives.ReadUInt32BigEndian(BackupFileFormat.ReadExactly(_input, 4));
        if (length > _maxChunk)
            throw new BackupException("Nüsxə faylı zədələnib (parça ölçüsü).");
        var cipher = BackupFileFormat.ReadExactly(_input, (int)length);
        var tag = BackupFileFormat.ReadExactly(_input, BackupFileFormat.TagBytes);

        var plain = new byte[length];
        try
        {
            _aes.Decrypt(BackupFileFormat.Nonce(_noncePrefix, _index), cipher, tag, plain,
                BackupFileFormat.Aad(_headerHash, _index, flags));
        }
        catch (CryptographicException)
        {
            throw new BackupException($"Nüsxə faylı zədələnib və ya dəyişdirilib (parça {_index}).");
        }

        _plain = plain;
        _position = 0;
        _index++;
        if (flags == BackupFileFormat.FinalFlag)
        {
            _finalSeen = true;
            if (_input.ReadByte() >= 0)
                throw new BackupException("Nüsxə faylının sonuna yad məlumat əlavə olunub.");
        }
        return true;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _aes.Dispose();
        base.Dispose(disposing);
    }

    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override void Flush() { }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}
