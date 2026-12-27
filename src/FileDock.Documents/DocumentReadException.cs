namespace FileDock.Documents;

/// <summary>文書を読めなかった理由。Message はそのままパネルに一行で出す（日本語、句点なし）。</summary>
public class DocumentReadException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>変換に使うプログラムを、いまは使えない（ユーザーが使っている・直前に応答しなかった）。後で頼み直せば変換できることがある。</summary>
public sealed class DocumentBusyException(string message) : DocumentReadException(message);
