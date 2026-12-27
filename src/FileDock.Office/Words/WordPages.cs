using System.Windows;
using System.Windows.Media;
using FileDock.Documents;
using FileDock.Documents.Ooxml;

namespace FileDock.Office.Words;

/// <summary>Word の文書。</summary>
internal sealed class WordPages : OfficePages
{
    public WordPages(OoxmlPackage package, CancellationToken cancellationToken) => throw new DocumentReadException("この文書は表示できません");

    public override IReadOnlyList<Size> PageSizes => [];

    public override void DrawPage(int index, DrawingContext dc) { }
}
