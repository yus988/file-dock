using System.Xml;

namespace FileDock.Documents.Sheets;

/// <summary>表のファイル（.xlsx .xlsm .xltx .xltm .csv .tsv）を開く。</summary>
public static class SheetReader
{
    private const string BrokenMessage = "ファイルが壊れているか、対応していない形式のため表示できません";

    /// <summary>
    /// ブックを開く。Excel のファイルはシートの一覧・書式・共有文字列まで、CSV は全体を読む。
    /// 読めなければ DocumentReadException（Message は一行の理由）、取り消されたら OperationCanceledException。
    /// </summary>
    public static Workbook Open(string path, CancellationToken cancellationToken) => Open(path, SheetLimits.Default, cancellationToken);

    internal static Workbook Open(string path, SheetLimits limits, CancellationToken cancellationToken) => Guard(() =>
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".csv" => CsvReader.Open(path, tabSeparated: false, limits, cancellationToken),
            ".tsv" => CsvReader.Open(path, tabSeparated: true, limits, cancellationToken),
            ".xlsx" or ".xlsm" or ".xltx" or ".xltm" => XlsxReader.Open(path, limits, cancellationToken),
            _ => throw new DocumentReadException("対応していない種類の表です"),
        };
    });

    /// <summary>読み取り中の例外を、そのまま出せる一行の理由にそろえる。</summary>
    internal static T Guard<T>(Func<T> read)
    {
        try
        {
            return read();
        }
        catch (Exception ex) when (ex is XmlException or InvalidDataException or FormatException or OverflowException or ArgumentException)
        {
            throw new DocumentReadException(BrokenMessage, ex);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new DocumentReadException("ファイルを開けないため表示できません", ex);
        }
        catch (OutOfMemoryException ex)
        {
            throw new DocumentReadException("大きすぎるため表示できません", ex);
        }
    }

    internal static FileStream OpenShared(string path) =>
        new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 64 * 1024);
}

/// <summary>読み取りの上限（外部の誰かが作ったファイルで、メモリや時間を使い切らないため）。試験では小さくする。</summary>
internal sealed record SheetLimits
{
    public static SheetLimits Default { get; } = new();

    /// <summary>zip の 1 エントリの展開後の大きさ。</summary>
    public long MaxEntryBytes { get; init; } = 512L * 1024 * 1024;

    /// <summary>1 つのブックで展開する大きさの合計。</summary>
    public long MaxTotalBytes { get; init; } = 1024L * 1024 * 1024;

    public int MaxCells { get; init; } = 2_000_000;
    public int MaxRows { get; init; } = 200_000;

    /// <summary>セル 1 つの文字数（Excel の上限と同じ）。</summary>
    public int MaxCellText { get; init; } = 32_767;

    /// <summary>共有文字列の合計の文字数。</summary>
    public long MaxSharedText { get; init; } = 128L * 1024 * 1024;

    public int MaxSheets { get; init; } = 1_000;
    public int MaxMerges { get; init; } = 100_000;
    public int MaxImages { get; init; } = 500;
    public long MaxImageBytes { get; init; } = 256L * 1024 * 1024;

    /// <summary>CSV で読むバイト数。</summary>
    public long MaxCsvBytes { get; init; } = 512L * 1024 * 1024;
}
