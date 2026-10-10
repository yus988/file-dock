using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using FileDock.App.Services;
using FileDock.Core.Tags;

namespace FileDock.App.Views;

/// <summary>
/// 「新しいタグ…」: 名前と色を選ぶ小さなダイアログ。作成まで行い、作ったタグを返す。
/// Edit では既存タグの名前・色を変更する（タグパネルの「名前の変更」「色の変更」）。
/// </summary>
public sealed class NewTagDialog : Window
{
    private readonly ITagStore _store;
    private readonly TextBox _name;
    private readonly TextBlock _error;
    private readonly List<RadioButton> _colorButtons = [];
    private readonly TagDefinition? _editing;

    public TagDefinition? Created { get; private set; }

    private NewTagDialog(ITagStore store, string? initialName, TagColor initialColor, TagDefinition? editing = null)
    {
        _store = store;
        _editing = editing;
        Title = editing is null ? "新しいタグ" : "タグの編集";
        Width = 360;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        FontFamily = new FontFamily("Segoe UI, Yu Gothic UI");
        FontSize = 13;
        SetResourceReference(BackgroundProperty, "ContentBackgroundBrush");
        SetResourceReference(ForegroundProperty, "TextBrush");

        var root = new StackPanel { Margin = new Thickness(16) };
        root.Children.Add(new TextBlock { Text = "名前", Margin = new Thickness(0, 0, 0, 4) });
        _name = new TextBox { Text = initialName ?? string.Empty, Padding = new Thickness(4, 3, 4, 3) };
        _name.TextChanged += (_, _) => _error!.Text = string.Empty;
        root.Children.Add(_name);

        root.Children.Add(new TextBlock { Text = "色", Margin = new Thickness(0, 12, 0, 4) });
        var colors = new WrapPanel();
        foreach (var color in Enum.GetValues<TagColor>().Where(c => c != TagColor.None).Append(TagColor.None))
        {
            var content = new StackPanel { Orientation = Orientation.Horizontal };
            var dot = new Ellipse
            {
                Width = 12,
                Height = 12,
                StrokeThickness = 1,
                Margin = new Thickness(0, 0, 5, 0),
                VerticalAlignment = VerticalAlignment.Center,
            };
            if (color == TagColor.None)
            {
                dot.SetResourceReference(Shape.FillProperty, "TagNoneFillBrush");
                dot.SetResourceReference(Shape.StrokeProperty, "TagNoneStrokeBrush");
            }
            else
            {
                dot.Fill = TagPalette.ToBrush(color);
            }
            content.Children.Add(dot);
            content.Children.Add(new TextBlock { Text = TagPalette.ToJapanese(color), VerticalAlignment = VerticalAlignment.Center });
            var rb = new RadioButton
            {
                Content = content,
                Tag = color,
                GroupName = "TagColor",
                Margin = new Thickness(0, 3, 12, 3),
                IsChecked = color == initialColor,
                VerticalContentAlignment = VerticalAlignment.Center,
            };
            _colorButtons.Add(rb);
            colors.Children.Add(rb);
        }
        root.Children.Add(colors);

        _error = new TextBlock { Margin = new Thickness(0, 8, 0, 0), TextWrapping = TextWrapping.Wrap, MinHeight = 18 };
        _error.SetResourceReference(TextBlock.ForegroundProperty, "ErrorTextBrush");
        root.Children.Add(_error);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 8, 0, 0) };
        var ok = new Button { Content = editing is null ? "作成" : "保存", IsDefault = true, MinWidth = 84, Padding = new Thickness(8, 3, 8, 3) };
        ok.Click += (_, _) => TryCreate();
        var cancel = new Button { Content = "キャンセル", IsCancel = true, MinWidth = 84, Margin = new Thickness(8, 0, 0, 0), Padding = new Thickness(8, 3, 8, 3) };
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);
        root.Children.Add(buttons);

        Content = root;
        Loaded += (_, _) =>
        {
            _name.Focus();
            Keyboard.Focus(_name);
            _name.SelectAll();
        };
    }

    private void TryCreate()
    {
        var name = _name.Text.Trim();
        if (name.Length == 0)
        {
            _error.Text = "名前を入力してください。";
            return;
        }
        var color = _colorButtons.FirstOrDefault(b => b.IsChecked == true)?.Tag is TagColor c ? c : TagColor.None;
        try
        {
            if (_editing is { } tag)
            {
                _store.UpdateTag(tag.Id, name, color);
                Created = tag with { Name = name, Color = color };
            }
            else
            {
                Created = _store.CreateTag(name, color);
            }
            DialogResult = true;
        }
        catch (ArgumentException)
        {
            _error.Text = "同じ名前のタグがあります。";
        }
        catch (Exception ex)
        {
            AppLog.Error("タグの作成に失敗", ex);
            _error.Text = $"保存できませんでした: {ex.Message}";
        }
    }

    /// <summary>モーダルで表示し、作成したタグ（キャンセルなら null）を返す。</summary>
    public static TagDefinition? Prompt(Window owner, ITagStore store, string? initialName = null, TagColor initialColor = TagColor.Blue)
    {
        var dlg = new NewTagDialog(store, initialName, initialColor) { Owner = owner };
        return dlg.ShowDialog() == true ? dlg.Created : null;
    }

    /// <summary>既存タグの名前と色を変更する。変更したら true。</summary>
    public static bool Edit(Window owner, ITagStore store, TagDefinition tag, bool focusColor = false)
    {
        var dlg = new NewTagDialog(store, tag.Name, tag.Color, tag) { Owner = owner };
        if (focusColor)
        {
            dlg.Loaded += (_, _) => dlg._colorButtons.FirstOrDefault(b => b.IsChecked == true)?.Focus();
        }
        return dlg.ShowDialog() == true;
    }
}
