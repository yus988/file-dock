using System.Formats.Tar;
using System.IO.Compression;
using System.Text;

namespace MiruDock.Documents.Archives;

/// <summary>
/// 圧縮ファイル・ディスク イメージの中の一覧（中身は展開しない）。zip 系は ZipArchive、tar・tar.gz は TarReader、
/// そのほかは Windows の tar.exe（libarchive）に任せる。形式は拡張子ではなく先頭のバイトで決める。
/// </summary>
public static class ArchiveListing
{
    /// <summary>一覧にする項目の上限。</summary>
    public const int MaxEntries = 50_000;

    /// <summary>フォルダの深さの上限（これより深い部分は 1 つの名前にまとめる。作られた深いパスで木が膨らまないように）。</summary>
    private const int MaxDepth = 32;

    /// <summary>一覧を読む時間の上限（展開しながら進む形式は大きいと終わらないので、読めた所までにする）。</summary>
    private static readonly TimeSpan TimeLimit = TimeSpan.FromSeconds(30);

    private enum Format { Zip, Gzip, Tar, Other }

    public static ArchiveContents Read(string path, CancellationToken cancellationToken)
    {
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            var format = Detect(path);
            var list = new Collector();
            switch (format)
            {
                case Format.Zip:
                    ReadZip(path, list, cancellationToken);
                    return list.ToContents(new FileInfo(path).Length);
                case Format.Gzip:
                    ReadGzip(path, list, cancellationToken);
                    return list.ToContents(new FileInfo(path).Length);
                case Format.Tar:
                    using (var file = OpenShared(path)) ReadTar(file, list, cancellationToken);
                    return list.ToContents(null);
                default:
                    ExternalTar.Read(path, list, TimeLimit, cancellationToken);
                    // iso は圧縮しない入れ物なので「圧縮後」を出さない
                    return list.ToContents(path.EndsWith(".iso", StringComparison.OrdinalIgnoreCase) ? null : new FileInfo(path).Length);
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (DocumentReadException)
        {
            throw;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException or UnauthorizedAccessException)
        {
            throw new DocumentReadException("ファイルを開けません", ex);
        }
        catch (Exception ex)
        {
            cancellationToken.ThrowIfCancellationRequested();
            throw new DocumentReadException("圧縮ファイルを読めません（壊れているか、対応していない形式です）", ex);
        }
    }

    private static FileStream OpenShared(string path) =>
        new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 64 * 1024);

    private static Format Detect(string path)
    {
        using var file = OpenShared(path);
        var head = new byte[512];
        var read = file.ReadAtLeast(head, head.Length, throwOnEndOfStream: false);
        if (read >= 4 && head[0] == 'P' && head[1] == 'K' && (head[2], head[3]) is (3, 4) or (5, 6) or (7, 8)) return Format.Zip;
        if (read >= 2 && head[0] == 0x1F && head[1] == 0x8B) return Format.Gzip;
        if (IsTarHeader(head.AsSpan(0, read))) return Format.Tar;
        // 先頭に別のデータが付いた zip（自己展開の形など）は、拡張子で zip として扱う
        var ext = Path.GetExtension(path).ToLowerInvariant();
        return ext is ".zip" or ".jar" or ".apk" or ".nupkg" or ".snupkg" or ".vsix" or ".whl" or ".kmz" ? Format.Zip : Format.Other;
    }

    /// <summary>tar の見出し（512 バイト）か。ustar の印か、見出しの検査和が合うもの。</summary>
    private static bool IsTarHeader(ReadOnlySpan<byte> head)
    {
        if (head.Length < 512 || head[0] == 0) return false;
        if (head[257..262].SequenceEqual("ustar"u8)) return true;
        var sum = 0;
        for (var i = 0; i < 512; i++) sum += i is >= 148 and < 156 ? ' ' : head[i];
        var stored = 0;
        var digits = 0;
        foreach (var b in head[148..156])
        {
            if (b is >= (byte)'0' and <= (byte)'7')
            {
                stored = stored * 8 + (b - '0');
                digits++;
            }
            else if (digits > 0) break;
        }
        return digits > 0 && stored == sum;
    }

    // ---- zip ----

    private static void ReadZip(string path, Collector list, CancellationToken cancellationToken)
    {
        using var file = OpenShared(path);
        using var zip = new ZipArchive(file, ZipArchiveMode.Read, leaveOpen: true, new ZipNameEncoding());
        foreach (var entry in zip.Entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var name = entry.FullName.Replace('\\', '/');
            var isFolder = name.EndsWith('/');
            DateTime? modified = null;
            try
            {
                // zip の日時は地方時（時差の情報は無い）
                modified = entry.LastWriteTime.DateTime;
            }
            catch (ArgumentOutOfRangeException)
            {
                // 範囲外の日時は出さない
            }
            if (!list.Add(name, isFolder ? 0 : entry.Length, modified, isFolder)) break;
        }
    }

    /// <summary>
    /// UTF-8 の印（汎用フラグの 11 ビット）が無い zip の名前の文字コード。ZipArchive は印の無い名前だけをこれで読む。
    /// 印が無くても UTF-8 として正しければ UTF-8（印を付けないツールがある）、そうでなければ Shift_JIS。
    /// </summary>
    private sealed class ZipNameEncoding : Encoding
    {
        private static readonly UTF8Encoding Strict = new(false, throwOnInvalidBytes: true);
        private static readonly Encoding ShiftJis = CodePagesEncodingProvider.Instance.GetEncoding(932)!;

        private static string Decode(byte[] bytes, int index, int count)
        {
            try
            {
                return Strict.GetString(bytes, index, count);
            }
            catch (DecoderFallbackException)
            {
                return ShiftJis.GetString(bytes, index, count);
            }
        }

        public override int GetCharCount(byte[] bytes, int index, int count) => Decode(bytes, index, count).Length;

        public override int GetChars(byte[] bytes, int byteIndex, int byteCount, char[] chars, int charIndex)
        {
            var text = Decode(bytes, byteIndex, byteCount);
            text.CopyTo(0, chars, charIndex, text.Length);
            return text.Length;
        }

        public override int GetByteCount(char[] chars, int index, int count) => Strict.GetByteCount(chars, index, count);

        public override int GetBytes(char[] chars, int charIndex, int charCount, byte[] bytes, int byteIndex) =>
            Strict.GetBytes(chars, charIndex, charCount, bytes, byteIndex);

        public override int GetMaxByteCount(int charCount) => Strict.GetMaxByteCount(charCount);

        public override int GetMaxCharCount(int byteCount) => byteCount + 1;
    }

    // ---- gzip・tar ----

    private static void ReadGzip(string path, Collector list, CancellationToken cancellationToken)
    {
        using var file = OpenShared(path);
        bool isTar;
        using (var probe = new GZipStream(file, CompressionMode.Decompress, leaveOpen: true))
        {
            var head = new byte[512];
            var read = probe.ReadAtLeast(head, head.Length, throwOnEndOfStream: false);
            isTar = IsTarHeader(head.AsSpan(0, read));
        }
        file.Position = 0;
        if (isTar)
        {
            using var gzip = new GZipStream(file, CompressionMode.Decompress, leaveOpen: true);
            ReadTar(gzip, list, cancellationToken);
            return;
        }

        // 単独の .gz: 中のファイル名（見出しに無ければ .gz を除いた名前）と、末尾に記録された大きさ（4 GB で一周する）
        var name = ReadGzipName(file) ?? Path.GetFileNameWithoutExtension(path);
        var size = -1L;
        if (file.Length >= 18)
        {
            var tail = new byte[4];
            file.Position = file.Length - 4;
            file.ReadExactly(tail);
            size = BitConverter.ToUInt32(tail);
        }
        list.Add(name, size, File.GetLastWriteTime(path), false);
    }

    private static string? ReadGzipName(Stream file)
    {
        file.Position = 0;
        var header = new byte[10];
        file.ReadExactly(header);
        var flags = header[3];
        if ((flags & 0x08) == 0) return null;
        if ((flags & 0x04) != 0)
        {
            var length = file.ReadByte() | (file.ReadByte() << 8);
            if (length < 0) return null;
            file.Seek(length, SeekOrigin.Current);
        }
        var bytes = new List<byte>();
        for (var b = file.ReadByte(); b > 0 && bytes.Count < 1024; b = file.ReadByte()) bytes.Add((byte)b);
        var name = Path.GetFileName(new ZipNameEncoding().GetString(bytes.ToArray()));
        return name.Length == 0 ? null : name;
    }

    private static void ReadTar(Stream source, Collector list, CancellationToken cancellationToken)
    {
        using var guarded = new GuardedStream(source, TimeLimit, cancellationToken);
        using var tar = new TarReader(guarded, leaveOpen: true);
        try
        {
            while (tar.GetNextEntry(copyData: false) is { } entry)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (entry.EntryType is TarEntryType.GlobalExtendedAttributes) continue;
                var isFolder = entry.EntryType is TarEntryType.Directory;
                DateTime? modified = null;
                try
                {
                    modified = entry.ModificationTime.LocalDateTime;
                }
                catch (ArgumentOutOfRangeException)
                {
                }
                if (!list.Add(entry.Name, isFolder ? 0 : entry.Length, modified, isFolder)) break;
            }
        }
        catch (TimeoutException)
        {
            list.Truncated = true;
        }
        catch (Exception) when (list.Count > 0 && !cancellationToken.IsCancellationRequested)
        {
            // 途中で切れた tar は、読めた所までを出す
            list.Truncated = true;
        }
    }

    /// <summary>読むたびに取り消しと時間の上限を確かめる（大きな項目を飛ばす途中でも止まるように）。</summary>
    private sealed class GuardedStream(Stream inner, TimeSpan limit, CancellationToken cancellationToken) : Stream
    {
        private readonly long _deadline = Environment.TickCount64 + (long)limit.TotalMilliseconds;

        private void Check()
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (Environment.TickCount64 > _deadline) throw new TimeoutException();
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            Check();
            return inner.Read(buffer, offset, count);
        }

        public override int Read(Span<byte> buffer)
        {
            Check();
            return inner.Read(buffer);
        }

        public override bool CanRead => true;
        public override bool CanSeek => inner.CanSeek;
        public override bool CanWrite => false;
        public override long Length => inner.Length;
        public override long Position { get => inner.Position; set => inner.Position = value; }
        public override long Seek(long offset, SeekOrigin origin) => inner.Seek(offset, origin);
        public override void Flush() { }
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    /// <summary>項目を集める（名前を整え、上限で打ち切る）。</summary>
    internal sealed class Collector
    {
        private readonly List<ArchiveEntry> _entries = [];
        private int _files;
        private long _total;

        public bool Truncated { get; set; }
        public bool SkippedSome { get; set; }
        public int Count => _entries.Count;

        /// <summary>足す。上限に達していれば false（それ以上読まなくてよい）。</summary>
        public bool Add(string name, long size, DateTime? modified, bool isFolder)
        {
            var parts = name.Split('/', MaxDepth, StringSplitOptions.RemoveEmptyEntries);
            var start = 0;
            while (start < parts.Length && parts[start] == ".") start++;
            if (start == parts.Length) return true;
            if (_entries.Count >= MaxEntries)
            {
                Truncated = true;
                return false;
            }
            // 上限の深さを超える残りは 1 つの名前にする
            if (parts.Length == MaxDepth) parts[^1] = parts[^1].TrimEnd('/').Replace('/', '／');
            var path = string.Join('/', parts, start, parts.Length - start).TrimEnd('/');
            _entries.Add(new ArchiveEntry(path, size, modified, isFolder));
            if (!isFolder)
            {
                _files++;
                // 壊れた見出しの大きさで合計があふれないように
                if (size > 0) _total = size > long.MaxValue - _total ? long.MaxValue : _total + size;
            }
            return true;
        }

        public ArchiveContents ToContents(long? compressedSize) =>
            new(_entries, _files, _total, compressedSize, Truncated, SkippedSome);
    }
}
