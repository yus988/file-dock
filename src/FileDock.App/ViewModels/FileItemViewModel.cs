using System.IO;
using System.Windows.Media;
using FileDock.App.Services;
using FileDock.Core.Models;
using FileDock.Core.Preview;
using FileDock.Core.Text;
using FileDock.Shell;

namespace FileDock.App.ViewModels;

/// <summary>一覧の 1 行。バックグラウンドで作ってよい（DispatcherObject を持たない）。</summary>
public sealed class FileItemViewModel : ObservableBase
{
    private readonly FileItemContext _context;
    private FileEntry _entry;
    private IReadOnlyList<long> _tagIds;
    private IReadOnlyList<TagInfo>? _tags;
    private ImageSource? _icon;
    private bool _iconRequested;
    private string? _typeName;
    private bool _isRenaming;
    private string _editName = string.Empty;
    private bool _isDropTarget;
    private bool _isMissing;

    public FileItemViewModel(FileItemContext context, FileEntry entry, IReadOnlyList<long>? tagIds, bool isMissing = false)
    {
        _context = context;
        _entry = entry;
        _tagIds = tagIds ?? [];
        _isMissing = isMissing;
        _icon = context.Icons.TryGetCached(entry.FullPath, entry.IsDirectory, IconSize.Small);
        _iconRequested = _icon is not null;
    }

    public FileEntry Entry => _entry;
    public string FullPath => _entry.FullPath;
    public string Name => _entry.Name;
    public bool IsDirectory => _entry.IsDirectory;
    public bool IsHidden => _entry.IsHidden;
    public long Size => _entry.Size;
    public DateTime LastWriteTime => _entry.LastWriteTime;

    /// <summary>拡張子を隠す設定ならファイルの拡張子を除く。</summary>
    public string DisplayName
        => _context.ShowExtensions || _entry.IsDirectory || _isMissing
            ? _entry.Name
            : Path.GetFileNameWithoutExtension(_entry.Name) is { Length: > 0 } n ? n : _entry.Name;

    public string DateText => _isMissing ? string.Empty : _entry.LastWriteTime.ToString("yyyy/MM/dd HH:mm");

    /// <summary>作成日時の列。</summary>
    public string CreatedText => _isMissing ? string.Empty : _entry.CreationTime.ToString("yyyy/MM/dd HH:mm");

    /// <summary>拡張子の列（先頭の「.」を除く。フォルダは空欄）。</summary>
    public string ExtensionText => _entry.Extension.TrimStart('.');

    public string TypeName => _typeName ??= _isMissing ? "見つかりません" : _context.Icons.GetTypeName(_entry.FullPath, _entry.IsDirectory);

    public string SizeText => _entry.IsDirectory || _isMissing ? string.Empty : SizeFormatter.FormatKilobytes(_entry.Size);

    /// <summary>サイズの列（SizeCell が幅に合わせて表記を選ぶ）。フォルダ・見つからない項目は null（空欄）。</summary>
    public long? SizeBytes => _entry.IsDirectory || _isMissing ? null : _entry.Size;

    /// <summary>親フォルダ（タグ結果モードの「場所」列）。</summary>
    public string Location => Path.GetDirectoryName(_entry.FullPath) ?? string.Empty;

    /// <summary>実体が見つからない（タグ結果モード）。灰色表示。</summary>
    public bool IsMissing
    {
        get => _isMissing;
        set
        {
            if (Set(ref _isMissing, value))
            {
                _typeName = null;
                OnPropertyChanged(nameof(TypeName));
                OnPropertyChanged(nameof(DateText));
                OnPropertyChanged(nameof(CreatedText));
                OnPropertyChanged(nameof(SizeText));
                OnPropertyChanged(nameof(SizeBytes));
            }
        }
    }

    /// <summary>表示されたとき（= バインディングが読んだとき）に初めて非同期で取得する。仮想化で画面内の行だけが要求する。</summary>
    public ImageSource? Icon
    {
        get
        {
            if (!_iconRequested)
            {
                _iconRequested = true;
                _ = LoadIconAsync();
            }
            return _icon;
        }
    }

    private async Task LoadIconAsync()
    {
        try
        {
            var path = _entry.FullPath;
            var icon = await _context.Icons.GetIconAsync(path, _entry.IsDirectory, IconSize.Small);
            if (!string.Equals(path, _entry.FullPath, StringComparison.OrdinalIgnoreCase)) return;
            _icon = icon;
            _context.Post(() => OnPropertyChanged(nameof(Icon)));
        }
        catch (Exception ex)
        {
            AppLog.Error("アイコンの取得に失敗", ex);
        }
    }

    public IReadOnlyList<long> TagIds => _tagIds;

    /// <summary>名前の後ろの色の点（並び順）。</summary>
    public IReadOnlyList<TagInfo> Tags => _tags ??= _tagIds
        .Select(id => _context.Tags.Find(id))
        .OfType<TagInfo>()
        .OrderBy(t => t.SortOrder)
        .ToList();

    public string TagText => string.Join(", ", Tags.Select(t => t.Name));

    /// <summary>タグの色点を出すか（無ければ点の並びの要素を作らない）。</summary>
    public bool HasTags => Tags.Count > 0;

    /// <summary>音声・動画のファイルか（一覧の ▶ ボタンはこの項目にだけ作る。DESIGN 4.14）。</summary>
    public bool IsMedia => !_entry.IsDirectory && PreviewClassifier.FromExtension(_entry.FullPath) is { } kind && PreviewClassifier.IsMedia(kind);

    public bool HasTag(long tagId) => _tagIds.Contains(tagId);

    public void SetTagIds(IReadOnlyList<long> ids)
    {
        _tagIds = ids;
        RefreshTagDisplay();
    }

    /// <summary>タグ定義（名前・色・順）が変わったとき。</summary>
    public void RefreshTagDisplay()
    {
        _tags = null;
        OnPropertyChanged(nameof(Tags));
        OnPropertyChanged(nameof(TagText));
        OnPropertyChanged(nameof(HasTags));
    }

    /// <summary>拡張子表示の切替。</summary>
    public void RefreshDisplayName() => OnPropertyChanged(nameof(DisplayName));

    /// <summary>同じパス（大文字小文字の違いを含む）またはリネーム後のエントリで更新する。</summary>
    public void Update(FileEntry entry)
    {
        var old = _entry;
        _entry = entry;
        var pathChanged = !string.Equals(old.FullPath, entry.FullPath, StringComparison.Ordinal);
        if (pathChanged || old.IsDirectory != entry.IsDirectory || old.Attributes != entry.Attributes)
        {
            // 拡張子・属性でアイコンが変わりうる
            var cached = _context.Icons.TryGetCached(entry.FullPath, entry.IsDirectory, IconSize.Small);
            _icon = cached;
            _iconRequested = cached is not null;
            _typeName = null;
            OnPropertyChanged(nameof(Icon));
            OnPropertyChanged(nameof(TypeName));
        }
        OnPropertyChanged(nameof(Entry));
        OnPropertyChanged(nameof(FullPath));
        OnPropertyChanged(nameof(Name));
        OnPropertyChanged(nameof(DisplayName));
        OnPropertyChanged(nameof(IsHidden));
        OnPropertyChanged(nameof(DateText));
        OnPropertyChanged(nameof(CreatedText));
        OnPropertyChanged(nameof(ExtensionText));
        OnPropertyChanged(nameof(SizeText));
        OnPropertyChanged(nameof(SizeBytes));
        OnPropertyChanged(nameof(Location));
        OnPropertyChanged(nameof(IsMedia));
    }

    // ---- インライン名前変更 ----

    public bool IsRenaming
    {
        get => _isRenaming;
        set => Set(ref _isRenaming, value);
    }

    public string EditName
    {
        get => _editName;
        set => Set(ref _editName, value);
    }

    /// <summary>ドラッグ中のドロップ先の強調。</summary>
    public bool IsDropTarget
    {
        get => _isDropTarget;
        set => Set(ref _isDropTarget, value);
    }

    public override string ToString() => _entry.Name;
}

/// <summary>行が共有する表示状態とサービス（行ごとに参照を持たないため）。</summary>
public sealed class FileItemContext(IIconProvider icons, TagCatalog tags, Action<Action> post)
{
    public IIconProvider Icons { get; } = icons;
    public TagCatalog Tags { get; } = tags;
    public bool ShowExtensions { get; set; } = true;

    /// <summary>UI スレッドへ投げる。</summary>
    public void Post(Action action) => post(action);
}
