using FileDock.Core.Settings;

namespace FileDock.App.ViewModels;

/// <summary>
/// 列の見出しの中身（DESIGN 4.3）。詳細表示の列の見出しと、アイコン・タイル表示の並べ替えの見出し（DESIGN 4.3.1）で使う。
/// 見出しを要素（StackPanel など）ではなくデータにするのは、見出しの文字を押したときも列のドラッグが始まるようにするため
/// （GridView の並べ替えは、押した要素が見出しそのもののときだけ始まる。要素を中身にすると、文字の上では始まらない）。
/// SortGlyph は並べ替え中の列だけ ▲ / ▼ のアイコン文字、それ以外は空。Width は並べ替えの見出しでの幅。
/// </summary>
public sealed record ColumnHeaderContent(string Text, string SortGlyph, SortColumn Column, double Width)
{
    public const string AscendingGlyph = "";
    public const string DescendingGlyph = "";

    /// <summary>並べ替えの見出しの幅の範囲（列の幅に合わせるが、狭すぎ・広すぎにしない。幅の変更はしない）。</summary>
    public const double SortBarMinWidth = 72;
    public const double SortBarMaxWidth = 160;
    public const double SortBarNameMaxWidth = 220;

    public bool IsSorted => SortGlyph.Length > 0;

    public static string GlyphFor(SortColumn column, SortColumn sortColumn, bool descending)
        => column != sortColumn ? string.Empty : descending ? DescendingGlyph : AscendingGlyph;

    /// <summary>並べ替えの見出しに出す列（一覧に出ている列を同じ順で）。</summary>
    public static List<ColumnHeaderContent> ForSortBar(IReadOnlyList<ListColumnSetting> layout, bool showLocation, SortColumn sortColumn, bool descending)
    {
        var result = new List<ColumnHeaderContent>();
        foreach (var c in ListColumnLayout.Shown(layout, showLocation))
        {
            if (ListColumnLayout.Find(c.Key) is not { } def) continue;
            var max = def.Key == ListColumnLayout.Name ? SortBarNameMaxWidth : SortBarMaxWidth;
            var width = Math.Clamp(double.IsNaN(c.Width) ? def.DefaultWidth : c.Width, SortBarMinWidth, max);
            result.Add(new ColumnHeaderContent(def.Label, GlyphFor(def.Sort, sortColumn, descending), def.Sort, width));
        }
        return result;
    }

    public override string ToString() => Text;
}
