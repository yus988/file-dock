namespace MiruDock.Documents.Conversion;

/// <summary>変換先の形式。</summary>
public enum ConversionTarget
{
    /// <summary>ページで見る（PDF）。</summary>
    Pdf,
    /// <summary>表で見る（古い形式の Excel・OpenDocument の表を .xlsx に）。</summary>
    Xlsx,
}

/// <summary>変換に使う外のプログラム（Word・PowerPoint・Excel・LibreOffice・Edge）。</summary>
internal interface IDocumentEngine
{
    /// <summary>キャッシュの名前に使う短い名前（半角英字）。</summary>
    string Id { get; }

    /// <summary>画面に出す名前（「Word で変換中…」）。</summary>
    string Name { get; }

    bool Supports(string extension, ConversionTarget target);

    /// <summary>入っていて、今使えるか（続けて失敗した後・ユーザーが使っている間は false）。</summary>
    bool CanRun { get; }

    /// <summary>入っているか（いま使えるかは問わない）。</summary>
    bool IsInstalled => CanRun;

    /// <summary>true なら、頼んだ側が待つのをやめても最後まで変換してキャッシュに残す（途中で止めにくく、短い）。</summary>
    bool RunsToCompletion { get; }

    /// <summary>input（作業フォルダの中の写し）を output に変換する。だめなら EngineException。</summary>
    Task ConvertAsync(string input, string output, ConversionTarget target, CancellationToken cancellationToken);
}

/// <summary>その変換プログラムでは変換できなかった（次の候補を試す）。</summary>
internal sealed class EngineException(string message, Exception? inner = null) : Exception(message, inner);
