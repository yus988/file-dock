using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using MiruDock.App.Services;
using MiruDock.Documents;

namespace MiruDock.App.Views.Extras;

/// <summary>フォントの見本: 書体の名前・スタイル・字の数と、大きさを変えた文字・英数字と記号の一覧。</summary>
public partial class FontView : UserControl
{
    private const string JapaneseSentence = "あのイーハトーヴォのすきとおった風";
    private const string JapaneseShort = "永あアA1";
    private const string LatinSentence = "The quick brown fox jumps over the lazy dog";
    private const string LatinShort = "AaBbGg123";

    private static readonly string[] Characters =
    [
        "ABCDEFGHIJKLMNOPQRSTUVWXYZ",
        "abcdefghijklmnopqrstuvwxyz",
        "0123456789",
        "!\"#$%&'()*+,-./:;<=>?@[\\]^_`{|}~",
    ];

    private int _version;

    public FontView()
    {
        InitializeComponent();
        Clear();
    }

    /// <summary>読み込んで表示する（読み取りは UI スレッドの外。元のファイルは掴まない）。</summary>
    public async Task<PreviewLoadResult> LoadAsync(string path, CancellationToken ct)
    {
        Clear();
        var version = _version;
        try
        {
            var faces = await Task.Run(() => FontFaces.Load(path, ct), ct);
            if (version != _version || ct.IsCancellationRequested) return PreviewLoadResult.Cancelled;
            Header.Visibility = Visibility.Visible;
            FaceBox.Visibility = faces.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
            FaceBox.ItemsSource = faces;
            FaceBox.SelectedIndex = 0;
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
        FaceBox.ItemsSource = null;
        FamilyText.Text = DetailText.Text = string.Empty;
        Samples.Children.Clear();
        SampleScroll.ScrollToTop();
    }

    private void OnFaceChanged(object sender, SelectionChangedEventArgs e)
    {
        if (FaceBox.SelectedItem is not FontFaces.Face face) return;
        Show(face);
    }

    private void Show(FontFaces.Face face)
    {
        var typeface = face.Typeface;
        var map = typeface.CharacterToGlyphMap;
        FamilyText.Text = face.Family;
        FamilyText.ToolTip = face.Family;
        DetailText.Text = $"{face.Style}・{map.Count.ToString("#,0", CultureInfo.InvariantCulture)} 文字（グリフ {typeface.GlyphCount.ToString("#,0", CultureInfo.InvariantCulture)}）";
        Samples.Children.Clear();
        SampleScroll.ScrollToTop();

        var japanese = map.ContainsKey('あ') && map.ContainsKey('永');
        var latin = map.ContainsKey('A') && map.ContainsKey('a');
        if (!japanese && !latin)
        {
            Add(typeface, GlyphSample.FirstCharacters(typeface, 200), 32);
            return;
        }
        Add(typeface, japanese ? JapaneseShort : LatinShort, 64);
        foreach (var size in new[] { 36.0, 24, 18, 14, 11 })
        {
            Label($"{size.ToString(CultureInfo.InvariantCulture)} px");
            Add(typeface, japanese ? JapaneseSentence : LatinSentence, size);
        }
        Label("英数字・記号");
        foreach (var line in Characters) Add(typeface, line, 20);
    }

    private void Add(GlyphTypeface typeface, string text, double size) => Samples.Children.Add(new GlyphSample(typeface, text, size));

    private void Label(string text)
    {
        var label = new TextBlock { Text = text, FontSize = 10, Margin = new Thickness(0, 10, 0, 1) };
        label.SetResourceReference(TextBlock.ForegroundProperty, "HintTextBrush");
        Samples.Children.Add(label);
    }
}
