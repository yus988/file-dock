namespace FileDock.Core.Text;

/// <summary>パネルのドライブの表示名（DESIGN 4.8）。ドライブ文字を先に、続けてラベル（"C: ローカル ディスク"、"Y: backup"）。</summary>
public static class DriveLabel
{
    /// <summary>
    /// root はドライブのルート（"C:\"）、shellDisplayName はシェルの表示名（"ローカル ディスク (C:)"、"backup (\nas) (Y:)"）。
    /// 末尾の "(C:)" と、ネットワークドライブのサーバー部分 "(\…)" を外してラベルにする。ドライブ文字で始まらない root は表示名をそのまま返す。
    /// </summary>
    public static string Build(string root, string? shellDisplayName)
    {
        if (root.Length < 2 || !char.IsAsciiLetter(root[0]) || root[1] != ':')
            return string.IsNullOrWhiteSpace(shellDisplayName) ? root : shellDisplayName.Trim();
        var letter = char.ToUpperInvariant(root[0]) + ":";
        var label = (shellDisplayName ?? string.Empty).Trim();
        label = StripTrailingGroup(label, g => string.Equals(g, letter, StringComparison.OrdinalIgnoreCase));
        label = StripTrailingGroup(label, g => g.StartsWith(@"\\", StringComparison.Ordinal));
        return label.Length == 0 || string.Equals(label, letter, StringComparison.OrdinalIgnoreCase) ? letter : $"{letter} {label}";
    }

    /// <summary>末尾の "(…)" の中身が match に当たれば、その括弧（と前の空白）を外す。</summary>
    private static string StripTrailingGroup(string text, Func<string, bool> match)
    {
        if (!text.EndsWith(')')) return text;
        var open = text.LastIndexOf('(');
        if (open < 0 || !match(text[(open + 1)..^1])) return text;
        return text[..open].TrimEnd();
    }
}
