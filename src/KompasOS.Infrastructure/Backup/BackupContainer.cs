using System;
using System.Buffers.Binary;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using KompasOS.Core.Interfaces;

namespace KompasOS.Infrastructure.Backup;

/// <summary>
/// Şifrənin ALTINDAKI sadə konteyner: ardıcıl adlı yazılar.
/// <code>
/// yazı*:  0x01 | ad uzunluğu u16 | ad (UTF-8) | blok* (uzunluq u32 | bayt) | 0 (u32)
/// son:    0x00
/// </code>
///
/// <para>
/// <b>Niyə ZIP deyil:</b> ZIP oxunuşda geri sarıla bilən (seekable) axın tələb edir —
/// şifrəli axın isə yalnız irəli oxunur. ZIP seçilsəydi, yoxlama zamanı açılmış məlumatı
/// müvəqqəti fayla yazmaq lazım olardı: işçilərin şəxsi məlumatı qısa müddət də olsa
/// diskdə ŞİFRƏSİZ qalardı. Bu konteyner tamamilə axınla yazılır və oxunur.
/// </para>
/// </summary>
public sealed class BackupContainerWriter
{
    private const int BlockSize = 64 * 1024;
    private readonly Stream _output;
    private bool _finished;

    public BackupContainerWriter(Stream output) => _output = output;

    /// <summary>Yeni yazı açır; qaytarılan axın bağlananda yazı bitir.</summary>
    public EntryWriteStream OpenEntry(string name)
    {
        if (_finished) throw new InvalidOperationException("Konteyner artıq bağlanıb.");
        var nameBytes = Encoding.UTF8.GetBytes(name);
        if (nameBytes.Length > ushort.MaxValue) throw new ArgumentException("Yazı adı çox uzundur.", nameof(name));

        _output.WriteByte(0x01);
        Span<byte> u16 = stackalloc byte[2];
        BinaryPrimitives.WriteUInt16BigEndian(u16, (ushort)nameBytes.Length);
        _output.Write(u16);
        _output.Write(nameBytes);
        return new EntryWriteStream(_output, BlockSize);
    }

    public void Finish()
    {
        if (_finished) return;
        _output.WriteByte(0x00);
        _finished = true;
    }

    /// <summary>Yazının məzmunu — bloklara bölünür; SHA-256 və bayt sayı yolda hesablanır.</summary>
    public sealed class EntryWriteStream : Stream
    {
        private readonly Stream _output;
        private readonly byte[] _block;
        private readonly IncrementalHash _hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        private int _filled;
        private bool _closed;

        internal EntryWriteStream(Stream output, int blockSize)
        {
            _output = output;
            _block = new byte[blockSize];
        }

        public long BytesWritten { get; private set; }

        /// <summary>Yalnız bağlandıqdan sonra (<see cref="Stream.Dispose()"/>).</summary>
        public string Sha256Hex { get; private set; } = string.Empty;

        public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));

        public override void Write(ReadOnlySpan<byte> buffer)
        {
            if (_closed) throw new ObjectDisposedException(nameof(EntryWriteStream));
            _hash.AppendData(buffer);
            BytesWritten += buffer.Length;
            while (!buffer.IsEmpty)
            {
                var take = Math.Min(buffer.Length, _block.Length - _filled);
                buffer[..take].CopyTo(_block.AsSpan(_filled));
                _filled += take;
                buffer = buffer[take..];
                if (_filled == _block.Length) EmitBlock();
            }
        }

        private void EmitBlock()
        {
            if (_filled == 0) return;
            Span<byte> u32 = stackalloc byte[4];
            BinaryPrimitives.WriteUInt32BigEndian(u32, (uint)_filled);
            _output.Write(u32);
            _output.Write(_block, 0, _filled);
            _filled = 0;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && !_closed)
            {
                EmitBlock();
                Span<byte> zero = stackalloc byte[4];
                _output.Write(zero);
                Sha256Hex = Convert.ToHexString(_hash.GetHashAndReset()).ToLowerInvariant();
                _hash.Dispose();
                _closed = true;
            }
            base.Dispose(disposing);
        }

        public override void Flush() { }
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => !_closed;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
    }
}

/// <summary>Konteyneri ardıcıl oxuyur: <see cref="NextEntry"/> → yazının axını → növbəti.</summary>
public sealed class BackupContainerReader
{
    private readonly Stream _input;
    private EntryReadStream? _current;

    public BackupContainerReader(Stream input) => _input = input;

    /// <summary>Növbəti yazı; konteyner bitibsə <c>null</c>. Əvvəlki yazının oxunmamış hissəsi atlanır.</summary>
    public (string Name, EntryReadStream Content)? NextEntry()
    {
        _current?.Drain();
        var marker = _input.ReadByte();
        if (marker < 0) throw new BackupException("Nüsxənin məzmunu yarımçıqdır (son işarəsi yoxdur).");
        if (marker == 0x00) return null;
        if (marker != 0x01) throw new BackupException("Nüsxənin məzmunu zədələnib.");

        var nameLength = BinaryPrimitives.ReadUInt16BigEndian(BackupFileFormat.ReadExactly(_input, 2));
        var name = Encoding.UTF8.GetString(BackupFileFormat.ReadExactly(_input, nameLength));
        _current = new EntryReadStream(_input);
        return (name, _current);
    }

    public sealed class EntryReadStream : Stream
    {
        private readonly Stream _input;
        private int _remainingInBlock;
        private bool _ended;

        internal EntryReadStream(Stream input) => _input = input;

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        public override int Read(Span<byte> buffer)
        {
            if (_ended || buffer.IsEmpty) return 0;
            if (_remainingInBlock == 0)
            {
                var length = BinaryPrimitives.ReadUInt32BigEndian(BackupFileFormat.ReadExactly(_input, 4));
                if (length == 0) { _ended = true; return 0; }
                if (length > 16 * 1024 * 1024) throw new BackupException("Nüsxənin məzmunu zədələnib (blok ölçüsü).");
                _remainingInBlock = (int)length;
            }
            var take = Math.Min(buffer.Length, _remainingInBlock);
            var read = _input.Read(buffer[..take]);
            if (read == 0) throw new BackupException("Nüsxənin məzmunu yarımçıqdır.");
            _remainingInBlock -= read;
            return read;
        }

        internal void Drain()
        {
            var sink = new byte[64 * 1024];
            while (Read(sink) > 0) { }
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
}

/// <summary>
/// CSV yazılarının sayı — <c>COPY … CSV</c> çıxışında dırnaq içindəki sətir sonları yazı
/// sərhədi deyil (ünvan, qeyd kimi çoxsətirli mətnlər). Sadə «sətir say» ünvanlı işçini iki
/// sətir sayardı və yoxlama yalandan «uyğun deyil» deyərdi. Ayrıca <c>count(*)</c> sorğusu
/// isə hər cədvəl üçün ikinci bazaya gediş olardı.
/// </summary>
public sealed class CsvRecordCounter
{
    private bool _inQuotes;
    private bool _lineHasContent;

    public long Records { get; private set; }

    public void Feed(ReadOnlySpan<char> chunk)
    {
        foreach (var c in chunk)
        {
            if (c == '"') { _inQuotes = !_inQuotes; _lineHasContent = true; continue; }
            if (c == '\n' && !_inQuotes)
            {
                Records++;
                _lineHasContent = false;
                continue;
            }
            if (c != '\r') _lineHasContent = true;
        }
    }

    /// <summary>Axır sətir sonu olmadan bitibsə, onu da sayır.</summary>
    public long Complete()
    {
        if (_lineHasContent) { Records++; _lineHasContent = false; }
        return Records;
    }
}
