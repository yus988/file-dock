using System.Windows;
using System.Windows.Media;

namespace FileDock.Office;

/// <summary>組み終えた文書（Word・PowerPoint）。描画のスレッド（OfficeThread）からだけ使う。</summary>
internal abstract class OfficePages : IDisposable
{
    /// <summary>表示するページの上限。</summary>
    public const int MaxPages = 1000;

    /// <summary>ページごとの大きさ（DIP）。</summary>
    public abstract IReadOnlyList<Size> PageSizes { get; }

    /// <summary>文書全体のページ数（上限で切ったら PageSizes より多い）。</summary>
    public virtual int PageCount => PageSizes.Count;

    /// <summary>1 ページを描く（左上が原点、DIP）。白い紙は、呼ぶ側が先に塗ってある。</summary>
    public abstract void DrawPage(int index, DrawingContext dc);

    public virtual void Dispose() { }
}
