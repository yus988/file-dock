namespace FileDock.Documents;

/// <summary>文書を読めなかった理由。Message はそのままパネルに一行で出す（日本語、句点なし）。</summary>
public sealed class DocumentReadException(string message, Exception? inner = null) : Exception(message, inner);
