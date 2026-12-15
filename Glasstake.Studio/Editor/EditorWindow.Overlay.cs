using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using Glasstake.Core;
using Glasstake.Editing;
using Glasstake.Editing.Style;
using Glasstake.Studio.Localization;
using Wpf.Ui.Controls;
using TextBlock = System.Windows.Controls.TextBlock;
using TextBox = System.Windows.Controls.TextBox;

namespace Glasstake.Studio.Editor;

/// <summary>
/// A3: the style of the selected caption, highlight, arrow or number badge (font, size, colors, box or shadow, line,
/// dim strength, fades), adding arrows and badges, and the BRAND panel. The same values the agent sets with add_caption,
/// add_highlight, add_arrow, add_badge and set_style. The controls are built here, so EditorWindow.xaml only holds
/// three empty panels.
/// </summary>
public partial class EditorWindow
{
    private static readonly string[] OverlayFonts = ["Segoe UI", "Arial", "Calibri", "Verdana", "Georgia", "Consolas", "Bahnschrift"];
    private static readonly string[] OverlayColors = ["#FFFFFF", "#000000", "#E5484D", "#F5A524", "#FACC15", "#22C55E", "#14B8A6", "#3B82F6", "#8B5CF6", "#EC4899"];
    private static readonly string[] OverlayBoxColors = ["#B4000000", "#E6FFFFFF", "#CC1E293B", "#CC5B6CF9", "#CCE5484D", "#00000000"];

    private bool _styleBuilt;
    private bool _fillingStyle;
    private OverlayStyle? _brandOverlays;

    private TextBlock _styleTitle = null!;
    private ComboBox _fontBox = null!;
    private Slider _sizeSlider = null!;
    private TextBlock _sizeValue = null!;
    private ComboBox _textColorBox = null!;
    private ComboBox _backdropBox = null!;
    private ComboBox _boxColorBox = null!;
    private ComboBox _colorBox = null!;
    private Slider _thicknessSlider = null!;
    private TextBlock _thicknessValue = null!;
    private Slider _dimSlider = null!;
    private TextBlock _dimValue = null!;
    private Slider _fadeInSlider = null!;
    private TextBlock _fadeInValue = null!;
    private Slider _fadeOutSlider = null!;
    private TextBlock _fadeOutValue = null!;
    private TextBox _badgeTextBox = null!;
    private TextBlock _styleHint = null!;
    private System.Windows.Controls.Button _resetPositionButton = null!;
    private Wpf.Ui.Controls.Button _removeMarkButton = null!;
    private TextBlock _removeMarkText = null!;
    private readonly List<FrameworkElement> _captionRows = [];
    private readonly List<FrameworkElement> _colorRows = [];
    private readonly List<FrameworkElement> _thicknessRows = [];
    private readonly List<FrameworkElement> _dimRows = [];
    private readonly List<FrameworkElement> _sizeRows = [];
    private readonly List<FrameworkElement> _badgeRows = [];

    private ComboBox? _brandBox;
    private TextBox? _brandNameBox;
    private bool _fillingBrand;

    #region Building

    private void OverlayStylePanel_Loaded(object sender, RoutedEventArgs e)
    {
        if (_styleBuilt)
            return;

        _styleBuilt = true;
        var panel = OverlayStylePanel;

        _styleTitle = new TextBlock { Text = Strings.OverlayStyleSection, Style = (Style)FindResource("Section") };
        panel.Children.Add(_styleTitle);

        //Badge label.
        var badgeLabel = Row(Strings.OverlayBadgeText, out _);
        _badgeTextBox = new TextBox { MaxLength = OverlayItems.MaxBadgeText };
        _badgeTextBox.TextChanged += (_, _) =>
        {
            if (!string.IsNullOrWhiteSpace(_badgeTextBox.Text) && SelectedItem is BadgeItem badge && badge.Text != _badgeTextBox.Text.Trim() && !_fillingStyle && !_filling)
                _document?.Update(badge with { Text = _badgeTextBox.Text.Trim() });
        };
        Add(panel, _badgeRows, badgeLabel, _badgeTextBox);

        //Caption: font, text color, backdrop, box color.
        _fontBox = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
        _fontBox.Items.Add(new ComboBoxItem { Content = Strings.OverlayFromBrand, Tag = null });

        foreach (var font in OverlayFonts)
            _fontBox.Items.Add(new ComboBoxItem { Content = font, Tag = font, FontFamily = new FontFamily(font) });

        _fontBox.SelectionChanged += (_, _) => ChangeStyle(s => s with { Font = (_fontBox.SelectedItem as ComboBoxItem)?.Tag as string });
        Add(panel, _captionRows, Row(Strings.OverlayFont, out _), _fontBox);

        //Size (captions and badges).
        _sizeSlider = StyleSlider(0, 96, 2, value => s => s with { FontSize = value <= 0 ? null : value });
        Add(panel, _sizeRows, Row(Strings.OverlaySize, out _sizeValue), _sizeSlider);

        _textColorBox = ColorBox(OverlayColors, value => s => s with { TextColor = value });
        Add(panel, _captionRows, Row(Strings.OverlayTextColor, out _), _textColorBox);

        _backdropBox = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
        _backdropBox.Items.Add(new ComboBoxItem { Content = Strings.OverlayFromBrand, Tag = null });
        _backdropBox.Items.Add(new ComboBoxItem { Content = Strings.OverlayBackdropBox, Tag = CaptionBackdrop.Box });
        _backdropBox.Items.Add(new ComboBoxItem { Content = Strings.OverlayBackdropShadow, Tag = CaptionBackdrop.Shadow });
        _backdropBox.Items.Add(new ComboBoxItem { Content = Strings.OverlayBackdropNone, Tag = CaptionBackdrop.None });
        _backdropBox.SelectionChanged += (_, _) => ChangeStyle(s => s with { Backdrop = (_backdropBox.SelectedItem as ComboBoxItem)?.Tag as CaptionBackdrop? });
        Add(panel, _captionRows, Row(Strings.OverlayBackdrop, out _), _backdropBox);

        _boxColorBox = ColorBox(OverlayBoxColors, value => s => s with { BoxColor = value });
        Add(panel, _captionRows, Row(Strings.OverlayBoxColor, out _), _boxColorBox);

        //Highlights, arrows, badges: color, line, dim strength.
        _colorBox = ColorBox(OverlayColors, value => s => s with { Color = value });
        Add(panel, _colorRows, Row(Strings.OverlayColor, out _), _colorBox);

        _thicknessSlider = StyleSlider(0, 24, 1, value => s => s with { Thickness = value <= 0 ? null : value });
        Add(panel, _thicknessRows, Row(Strings.OverlayThickness, out _thicknessValue), _thicknessSlider);

        _dimSlider = StyleSlider(0, 100, 5, value => s => s with { Dim = Math.Round(value / 100, 2) });
        Add(panel, _dimRows, Row(Strings.OverlayDimStrength, out _dimValue), _dimSlider);

        //Fades for all.
        _fadeInSlider = StyleSlider(0, 2000, 100, value => s => s with { FadeInMs = (int)value });
        Add(panel, null, Row(Strings.OverlayFadeIn, out _fadeInValue), _fadeInSlider);
        _fadeOutSlider = StyleSlider(0, 2000, 100, value => s => s with { FadeOutMs = (int)value });
        Add(panel, null, Row(Strings.OverlayFadeOut, out _fadeOutValue), _fadeOutSlider);

        _resetPositionButton = new System.Windows.Controls.Button { Content = Strings.OverlayResetPosition, Margin = new Thickness(0, 12, 0, 0), HorizontalAlignment = HorizontalAlignment.Left, Padding = new Thickness(10, 4, 10, 4) };
        _resetPositionButton.Click += (_, _) => ChangeStyle(s => s with { X = null, Y = null });
        panel.Children.Add(_resetPositionButton);

        _styleHint = new TextBlock { Style = (Style)FindResource("Hint"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 0) };
        panel.Children.Add(_styleHint);

        _removeMarkText = new TextBlock();
        _removeMarkButton = new Wpf.Ui.Controls.Button
        {
            Margin = new Thickness(0, 14, 0, 0),
            Appearance = ControlAppearance.Transparent,
            HorizontalAlignment = HorizontalAlignment.Left,
            Padding = new Thickness(8, 4, 8, 4),
            Content = new StackPanel { Orientation = Orientation.Horizontal, Children = { new SymbolIcon { Symbol = SymbolRegular.Delete20, FontSize = 14, Margin = new Thickness(0, 0, 6, 0) }, _removeMarkText } }
        };
        _removeMarkButton.Click += DeleteOverlay_Click;
        panel.Children.Add(_removeMarkButton);

        //Picking top, center or bottom ends a free position.
        foreach (var radio in new[] { TopRadio, CenterRadio, BottomRadio })
            radio.Checked += (_, _) =>
            {
                if (SelectedItem is CaptionItem { Style: { } style } && (style.X != null || style.Y != null))
                    ChangeStyle(s => s with { X = null, Y = null });
            };

        Layer.PositionChanged += (item, point) =>
        {
            if (SelectedItem?.Id != item.Id)
                SelectOverlay(item.Id);

            ChangeStyle(s => s with { X = point.X, Y = point.Y });
        };

        FillOverlayStyle(SelectedItem);
    }

    /// <summary>
    /// The step panel's buttons that add an arrow or a number badge on the picked step's element.
    /// </summary>
    private void MarkButtons_Loaded(object sender, RoutedEventArgs e)
    {
        if (sender is not Panel { Children.Count: 0 } panel)
            return;

        panel.Children.Add(MarkButton(SymbolRegular.ArrowUpLeft20, Strings.OverlayAddArrow, Strings.OverlayAddArrowTip, new Thickness(0, 8, 4, 0), () => AddMark(badge: false, element: true)));
        panel.Children.Add(MarkButton(SymbolRegular.NumberCircle120, Strings.OverlayAddBadge, Strings.OverlayAddBadgeTip, new Thickness(4, 8, 0, 0), () => AddMark(badge: true, element: true)));
    }

    /// <summary>
    /// Toolbar: on the picked step's element when it has one, else in the middle of the picture.
    /// </summary>
    private void Arrow_Click(object sender, RoutedEventArgs e) => AddMark(badge: false, element: PickedStep?.Step.Element is { IsEmpty: false });

    private void Badge_Click(object sender, RoutedEventArgs e) => AddMark(badge: true, element: PickedStep?.Step.Element is { IsEmpty: false });

    private static Wpf.Ui.Controls.Button MarkButton(SymbolRegular symbol, string text, string tip, Thickness margin, Action click)
    {
        var button = new Wpf.Ui.Controls.Button
        {
            Margin = margin,
            Appearance = ControlAppearance.Secondary,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            ToolTip = tip,
            Content = new StackPanel { Orientation = Orientation.Horizontal, Children = { new SymbolIcon { Symbol = symbol, FontSize = 14, Margin = new Thickness(0, 0, 6, 0) }, new TextBlock { Text = text } } }
        };

        button.Click += (_, _) => click();
        return button;
    }

    private Grid Row(string label, out TextBlock value)
    {
        var grid = new Grid { Margin = new Thickness(0, 10, 0, 4) };
        grid.Children.Add(new TextBlock { Text = label, Style = (Style)FindResource("Key") });
        value = new TextBlock { Style = (Style)FindResource("Value") };
        grid.Children.Add(value);
        return grid;
    }

    private static void Add(Panel panel, List<FrameworkElement>? rows, params FrameworkElement[] elements)
    {
        foreach (var element in elements)
        {
            panel.Children.Add(element);
            rows?.Add(element);
        }
    }

    /// <summary>
    /// A slider that previews while its thumb is dragged and changes the edit (one undo step) when it is let go.
    /// </summary>
    private Slider StyleSlider(double minimum, double maximum, double step, Func<double, Func<OverlayStyle, OverlayStyle>> change)
    {
        var slider = new Slider { Minimum = minimum, Maximum = maximum, TickFrequency = step, IsSnapToTickEnabled = true, SmallChange = step, LargeChange = step * 4 };

        slider.ValueChanged += (_, _) =>
        {
            if (_fillingStyle || _filling)
                return;

            ShowStyleValues();
            ChangeStyle(change(slider.Value), preview: slider.IsMouseCaptureWithin);
        };

        slider.AddHandler(Thumb.DragCompletedEvent, new DragCompletedEventHandler((_, _) => ChangeStyle(change(slider.Value))));
        return slider;
    }

    private ComboBox ColorBox(string[] colors, Func<string?, Func<OverlayStyle, OverlayStyle>> change)
    {
        var box = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
        box.Items.Add(new ComboBoxItem { Content = Strings.OverlayFromBrand, Tag = null });

        foreach (var color in colors)
            box.Items.Add(ColorItem(color));

        box.SelectionChanged += (_, _) => ChangeStyle(change((box.SelectedItem as ComboBoxItem)?.Tag as string));
        return box;
    }

    private static ComboBoxItem ColorItem(string color)
    {
        var swatch = new Border
        {
            Width = 22,
            Height = 14,
            CornerRadius = new CornerRadius(3),
            Margin = new Thickness(0, 0, 8, 0),
            BorderThickness = new Thickness(1),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x60, 0x80, 0x80, 0x80)),
            Background = new SolidColorBrush(OverlayStyle.ParseColor(color))
        };

        return new ComboBoxItem { Tag = color, Content = new StackPanel { Orientation = Orientation.Horizontal, Children = { swatch, new TextBlock { Text = color, VerticalAlignment = VerticalAlignment.Center } } } };
    }

    #endregion

    #region Filling

    /// <summary>
    /// Shows the style of the selected overlay. Called by UpdateInspector.
    /// </summary>
    private void FillOverlayStyle(OverlayItem? selected)
    {
        if (!_styleBuilt)
            return;

        var own = selected?.OwnStyle ?? OverlayStyle.Empty;

        if (selected is not (CaptionItem or HighlightItem or ArrowItem or BadgeItem))
        {
            OverlayStylePanel.Visibility = Visibility.Collapsed;
            return;
        }

        _fillingStyle = true;

        try
        {
            OverlayStylePanel.Visibility = Visibility.Visible;
            var caption = selected is CaptionItem;
            var mark = selected is ArrowItem or BadgeItem;

            _styleTitle.Text = selected switch
            {
                ArrowItem => Strings.OverlayArrow,
                BadgeItem => Strings.OverlayBadge,
                _ => Strings.OverlayStyleSection
            };

            Show(_captionRows, caption);
            Show(_sizeRows, selected is CaptionItem or BadgeItem);
            Show(_colorRows, !caption);
            Show(_thicknessRows, selected is HighlightItem or ArrowItem);
            Show(_dimRows, selected is HighlightItem);
            Show(_badgeRows, selected is BadgeItem);
            _dimSlider.IsEnabled = selected is HighlightItem { DimOutside: true };
            _resetPositionButton.Visibility = (caption || selected is ArrowItem) && (own.X != null || own.Y != null) ? Visibility.Visible : Visibility.Collapsed;
            _removeMarkButton.Visibility = mark ? Visibility.Visible : Visibility.Collapsed;
            _removeMarkText.Text = selected is ArrowItem ? Strings.OverlayRemoveArrow : Strings.OverlayRemoveBadge;
            _styleHint.Text = caption ? Strings.OverlayCaptionDragHint : selected is ArrowItem ? Strings.OverlayArrowHint : "";
            _styleHint.Visibility = _styleHint.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

            if (selected is BadgeItem badge && !_badgeTextBox.IsKeyboardFocusWithin)
                _badgeTextBox.Text = badge.Text;

            Select(_fontBox, own.Font);
            Select(_backdropBox, own.Backdrop);
            SelectColor(_textColorBox, own.TextColor);
            SelectColor(_boxColorBox, own.BoxColor);
            SelectColor(_colorBox, own.Color);

            var effective = own.Over(_brandOverlays);
            _sizeSlider.Value = effective.FontSize ?? 0;
            _thicknessSlider.Value = effective.Thickness ?? 0;
            _dimSlider.Value = Math.Round((effective.Dim ?? OverlayStyle.DefaultDim) * 100);
            _fadeInSlider.Value = effective.FadeInMs ?? 0;
            _fadeOutSlider.Value = effective.FadeOutMs ?? 0;
            ShowStyleValues();
        }
        finally
        {
            _fillingStyle = false;
        }
    }

    private static void Show(List<FrameworkElement> rows, bool visible)
    {
        foreach (var row in rows)
            row.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
    }

    private static void Select(ComboBox box, object? tag) =>
        box.SelectedItem = box.Items.Cast<ComboBoxItem>().FirstOrDefault(f => Equals(f.Tag, tag)) ?? box.Items[0];

    private static void SelectColor(ComboBox box, string? color)
    {
        if (color != null && box.Items.Cast<ComboBoxItem>().All(a => !string.Equals(a.Tag as string, color, StringComparison.OrdinalIgnoreCase)))
            box.Items.Add(ColorItem(color));

        box.SelectedItem = box.Items.Cast<ComboBoxItem>().FirstOrDefault(f => string.Equals(f.Tag as string, color, StringComparison.OrdinalIgnoreCase)) ?? box.Items[0];
    }

    private void ShowStyleValues()
    {
        _sizeValue.Text = _sizeSlider.Value <= 0 ? Strings.OverlayAuto : Text.Format(Strings.OverlayPixels, _sizeSlider.Value);
        _thicknessValue.Text = _thicknessSlider.Value <= 0 ? Strings.OverlayAuto : Text.Format(Strings.OverlayPixels, _thicknessSlider.Value);
        _dimValue.Text = Text.Format(Strings.OverlayPercent, _dimSlider.Value);
        _fadeInValue.Text = _fadeInSlider.Value <= 0 ? Strings.OverlayOff : Text.Format(Strings.OverlayMs, _fadeInSlider.Value);
        _fadeOutValue.Text = _fadeOutSlider.Value <= 0 ? Strings.OverlayOff : Text.Format(Strings.OverlayMs, _fadeOutSlider.Value);
    }

    #endregion

    #region Changing

    /// <summary>
    /// Changes the style of the selected overlay: a caption being typed gets it in its draft, anything else as one undo
    /// step (or only on the stage while <paramref name="preview"/>).
    /// </summary>
    private void ChangeStyle(Func<OverlayStyle, OverlayStyle> change, bool preview = false)
    {
        if (_fillingStyle || _filling || _document == null || SelectedItem is not { } item || WithStyle(item, change) is not { } changed)
            return;

        if (_draft != null && _draft.Id == item.Id && changed is CaptionItem draft)
        {
            _draft = draft;
            Layer.Preview(_draft);
            UpdateInspector();
            return;
        }

        if (preview)
        {
            Layer.Preview(changed);
            return;
        }

        Layer.Preview(null);

        if (!Equals(changed, item))
            _document.Update(changed);
    }

    private static OverlayItem? WithStyle(OverlayItem item, Func<OverlayStyle, OverlayStyle> change)
    {
        static OverlayStyle? Clean(OverlayStyle style) => style.IsEmpty ? null : style;

        return item switch
        {
            CaptionItem caption => caption with { Style = Clean(change(caption.Style ?? OverlayStyle.Empty)) },
            HighlightItem highlight => highlight with { Style = Clean(change(highlight.Style ?? OverlayStyle.Empty)) },
            ArrowItem arrow => arrow with { Style = Clean(change(arrow.Style ?? OverlayStyle.Empty)) },
            BadgeItem badge => badge with { Style = Clean(change(badge.Style ?? OverlayStyle.Empty)) },
            _ => null
        };
    }

    /// <summary>
    /// Adds an arrow or a number badge for the selection (or a few seconds from the playhead): on the picked step's
    /// element with <paramref name="element"/> (it then follows the element in later takes), else in the middle.
    /// </summary>
    private void AddMark(bool badge, bool element)
    {
        if (_document == null || _clips.Count == 0)
            return;

        CommitDraft();
        var width = _document.Source.Width;
        var height = _document.Source.Height;
        var area = new Rect(Math.Round(width * 0.42), Math.Round(height * 0.42), Math.Round(width * 0.16), Math.Round(height * 0.16));
        var follow = false;

        if (element && _take != null && PickedStep is { } step)
        {
            if (_take.ElementArea(step.Step.StepId, 6, width, height) is not { } found)
            {
                Notify(Strings.EditorNoElement, Strings.EditorNoElementDetail, ControlAppearance.Secondary);
                return;
            }

            area = found;
            follow = true;
        }

        var (start, end) = OverlayRange();
        var (from, to) = SourceRange(start, end);
        var number = _document.State.Overlays.OfType<BadgeItem>().Count() + 1;
        OverlayItem item = badge
            ? new BadgeItem(Guid.NewGuid(), from, to, area, number.ToString(System.Globalization.CultureInfo.InvariantCulture))
            : new ArrowItem(Guid.NewGuid(), from, to, area);
        var anchor = DefaultAnchor(from);

        _selectedOverlay = item.Id;
        Timeline.Select(null);
        AddAnchored(item, anchor == null ? null : anchor with { FollowElement = follow });
    }

    #endregion

    #region Brand

    /// <summary>
    /// Loads the brand of the opened recording: its overlay style for the stage, the BRAND panel. Called when a
    /// recording opens (after the LOOK panel).
    /// </summary>
    private void FillBrand(Recording project)
    {
        _brandOverlays = StyleLocation.OverlaysOf(project);
        Layer.Defaults = _brandOverlays;

        if (_brandBox == null || _lookLocation == null)
            return;

        _fillingBrand = true;

        try
        {
            _brandBox.Items.Clear();
            _brandBox.Items.Add(new ComboBoxItem { Content = Strings.BrandNone, Tag = Brands.NoneName });

            foreach (var name in Brands.List())
                _brandBox.Items.Add(new ComboBoxItem { Content = name.Equals(Brands.DefaultName, StringComparison.OrdinalIgnoreCase) ? Text.Format(Strings.BrandAllVideos, name) : name, Tag = name });

            var named = VideoStyle.BrandOf(_lookLocation.Folder);

            if (named != null && _brandBox.Items.Cast<ComboBoxItem>().All(a => !string.Equals((string)a.Tag, named, StringComparison.OrdinalIgnoreCase)))
                _brandBox.Items.Add(new ComboBoxItem { Content = named.EndsWith(".json", StringComparison.OrdinalIgnoreCase) ? Text.Format(Strings.BrandFile, named) : named, Tag = named });

            var current = named ?? (Brands.Load(Brands.DefaultName) != null ? Brands.DefaultName : Brands.NoneName);
            _brandBox.SelectedItem = _brandBox.Items.Cast<ComboBoxItem>().FirstOrDefault(f => string.Equals((string)f.Tag, current, StringComparison.OrdinalIgnoreCase)) ?? _brandBox.Items[0];
        }
        finally
        {
            _fillingBrand = false;
        }
    }

    private void BrandPanel_Loaded(object sender, RoutedEventArgs e)
    {
        if (_brandBox != null)
            return;

        var panel = BrandPanel;
        panel.Children.Add(new TextBlock { Text = Strings.BrandSection, Style = (Style)FindResource("Section") });
        panel.Children.Add(new TextBlock { Text = Strings.BrandHint, Style = (Style)FindResource("Hint"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 10) });

        _brandBox = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
        _brandBox.SelectionChanged += Brand_Changed;
        panel.Children.Add(_brandBox);

        var save = new DockPanel { Margin = new Thickness(0, 10, 0, 0) };
        var button = new Wpf.Ui.Controls.Button { Content = Strings.BrandSave, ToolTip = Strings.BrandSaveTip, Appearance = ControlAppearance.Secondary, Margin = new Thickness(8, 0, 0, 0) };
        button.Click += SaveBrand_Click;
        DockPanel.SetDock(button, Dock.Right);
        save.Children.Add(button);
        _brandNameBox = new Wpf.Ui.Controls.TextBox { PlaceholderText = Strings.BrandNamePlaceholder };
        save.Children.Add(_brandNameBox);
        panel.Children.Add(save);

        if (_document != null)
            FillBrand(_document.Source);
    }

    private void Brand_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_fillingBrand || _lookLocation == null || _document == null || _brandBox?.SelectedItem is not ComboBoxItem { Tag: string brand })
            return;

        try
        {
            _lookLocation.UseBrand(brand);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            Notify(Strings.LookSaveFailed, ex.Message, ControlAppearance.Danger);
        }

        RefreshBrand();
    }

    private void SaveBrand_Click(object sender, RoutedEventArgs e)
    {
        if (_lookLocation == null || _document == null || _brandNameBox == null)
            return;

        var name = string.IsNullOrWhiteSpace(_brandNameBox.Text) ? Brands.DefaultName : _brandNameBox.Text.Trim();

        try
        {
            var brand = Brands.Load(name) ?? new Brand(name);
            var look = _lookLocation.Load();
            var own = SelectedItem?.OwnStyle is { } style ? style with { X = null, Y = null } : null;

            brand = brand with
            {
                Look = look == null ? brand.Look : look with { Brand = null },
                Overlays = OverlayStyle.Merge(own, brand.Overlays)?.Validate()
            };

            var path = Brands.Save(brand, name);
            _lookLocation.UseBrand(name);
            Notify(Strings.BrandSaved, path, ControlAppearance.Success);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            Notify(Strings.BrandFailed, ex.Message, ControlAppearance.Danger);
        }

        RefreshBrand();
    }

    /// <summary>
    /// After the brand changed: the LOOK panel, the brand list and the stage.
    /// </summary>
    private void RefreshBrand()
    {
        if (_document == null)
            return;

        FillLook(_document.Source);
        FillBrand(_document.Source);
        UpdateInspector();
    }

    #endregion
}
