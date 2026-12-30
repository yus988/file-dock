namespace MiruDock.Documents.Mail;

/// <summary>添付の名前と大きさ（復号した後のバイト数。分からなければ -1）。</summary>
public sealed record MailAttachment(string Name, long Size);

/// <summary>メール 1 通の表示に使う内容。Body はタグを除いた文字（改行は \n）。BodyTruncated は長すぎて打ち切った。</summary>
public sealed record MailMessage(
    string Subject, string From, string To, string Cc, DateTimeOffset? Date, string Body,
    IReadOnlyList<MailAttachment> Attachments, bool BodyTruncated);
