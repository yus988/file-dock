using System.Windows;
using System.Windows.Media;
using FileDock.Documents;
using FileDock.Documents.Ooxml;

namespace FileDock.Office.Presentations;

/// <summary>PowerPoint のスライド。</summary>
internal sealed class PresentationPages : OfficePages
{
    public PresentationPages(OoxmlPackage package, CancellationToken cancellationToken) => throw new DocumentReadException("この文書は表示できません");

    public override IReadOnlyList<Size> PageSizes => [];

    public override void DrawPage(int index, DrawingContext dc) { }
}
