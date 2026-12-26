using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using FileDock.App.Services;
using FileDock.Core.Text;
using FileDock.Documents;
using FileDock.Documents.Mail;

namespace FileDock.App.Views.Extras;

/// <summary>メール（.eml .msg）の表示: 件名・差出人・宛先・日時・添付の一覧と、本文の文字（選択・コピーできる）。</summary>
public partial class MailView : UserControl
{
    private sealed record AttachmentItem(string Name, string SizeText);

    private int _version;

    public MailView()
    {
        InitializeComponent();
        Clear();
    }

    /// <summary>読み込んで表示する（読み取りは UI スレッドの外。外への通信はしない）。</summary>
    public async Task<PreviewLoadResult> LoadAsync(string path, CancellationToken ct)
    {
        Clear();
        var version = _version;
        try
        {
            var message = await Task.Run(() => path.EndsWith(".msg", StringComparison.OrdinalIgnoreCase)
                ? MsgReader.Read(path, ct)
                : EmlReader.Read(path, ct), ct);
            if (version != _version || ct.IsCancellationRequested) return PreviewLoadResult.Cancelled;
            Show(message);
            return PreviewLoadResult.Ok;
        }
        catch (OperationCanceledException)
        {
            return PreviewLoadResult.Cancelled;
        }
        catch (DocumentReadException ex)
        {
            return version == _version ? PreviewLoadResult.Failed(ex.Message) : PreviewLoadResult.Cancelled;
        }
    }

    public void Clear()
    {
        _version++;
        Header.Visibility = Visibility.Hidden;
        SubjectText.Text = FromText.Text = ToText.Text = CcText.Text = DateText.Text = string.Empty;
        Attachments.ItemsSource = null;
        AttachmentScroll.ScrollToTop();
        BodyText.Text = string.Empty;
        BodyText.ScrollToHome();
        NoteBorder.Visibility = Visibility.Collapsed;
    }

    private void Show(MailMessage message)
    {
        Header.Visibility = Visibility.Visible;
        SubjectText.Text = message.Subject.Length == 0 ? "（件名なし）" : message.Subject;
        SubjectText.ToolTip = SubjectText.Text;
        SetLine(FromLabel, FromText, message.From);
        SetLine(ToLabel, ToText, message.To);
        SetLine(CcLabel, CcText, message.Cc);
        // この PC の時刻で出す
        SetLine(DateLabel, DateText, message.Date?.ToLocalTime().ToString("yyyy/MM/dd HH:mm", CultureInfo.InvariantCulture) ?? string.Empty);
        Attachments.ItemsSource = message.Attachments
            .Select(a => new AttachmentItem(Path.GetFileName(a.Name) is { Length: > 0 } name ? name : a.Name,
                a.Size < 0 ? string.Empty : SizeFormatter.FormatShort(a.Size)))
            .ToList();
        AttachmentLabel.Visibility = AttachmentScroll.Visibility = message.Attachments.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        BodyText.Text = message.Body;
        NoteBorder.Visibility = message.BodyTruncated ? Visibility.Visible : Visibility.Collapsed;
    }

    private static void SetLine(TextBlock label, TextBlock value, string text)
    {
        value.Text = text;
        value.ToolTip = text.Length > 0 ? text : null;
        label.Visibility = value.Visibility = text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }
}
