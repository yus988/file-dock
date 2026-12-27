using System.Xml.Linq;

namespace FileDock.Documents.Ooxml;

/// <summary>
/// mc:AlternateContent（新しい書き方と、古いアプリ用の書き方が並んでいるところ）を、こちらが読める方だけにする。
/// </summary>
internal static class MarkupCompatibility
{
    // 読める拡張（Choice の Requires）。ここに無いもの（グラフの新しい種類・3D モデル・手書きなど）は Fallback の絵を使う
    private static readonly HashSet<string> Understood =
    [
        "http://schemas.microsoft.com/office/word/2010/wordprocessingShape",
        "http://schemas.microsoft.com/office/word/2010/wordprocessingGroup",
        "http://schemas.microsoft.com/office/word/2010/wordprocessingCanvas",
        "http://schemas.microsoft.com/office/word/2010/wordprocessingDrawing",
        "http://schemas.microsoft.com/office/word/2010/wordml",
        "http://schemas.microsoft.com/office/word/2012/wordml",
        "http://schemas.microsoft.com/office/powerpoint/2010/main",
        "http://schemas.microsoft.com/office/powerpoint/2012/main",
        "http://schemas.microsoft.com/office/drawing/2010/main",
        "http://schemas.microsoft.com/office/drawing/2014/main",
        "http://schemas.microsoft.com/office/drawing/2007/8/2/chart",
    ];

    public static void Resolve(XElement root)
    {
        // 入れ子のものは、外側を選んだ後に内側を見る
        var pending = new Stack<XElement>();
        pending.Push(root);
        while (pending.Count > 0)
        {
            var element = pending.Pop();
            for (var node = element.FirstNode; node is not null;)
            {
                var next = node.NextNode;
                if (node is XElement child)
                {
                    if (child.Name.LocalName == "AlternateContent" && Choose(child) is var chosen)
                    {
                        var content = chosen?.Nodes().ToList() ?? [];
                        foreach (var item in content) item.Remove();
                        child.AddAfterSelf(content);
                        next = child.NextNode;
                        child.Remove();
                    }
                    else
                    {
                        pending.Push(child);
                    }
                }
                node = next;
            }
        }
    }

    private static XElement? Choose(XElement alternate)
    {
        foreach (var choice in alternate.Children("Choice"))
        {
            var prefixes = (choice.Attr("Requires") ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (prefixes.Length > 0 && prefixes.All(p => choice.GetNamespaceOfPrefix(p) is { } ns && Understood.Contains(ns.NamespaceName))) return choice;
        }
        return alternate.Child("Fallback");
    }
}
