using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Glasstake.Core;
using Glasstake.Direct;
using Glasstake.Editing;
using Glasstake.Editing.Shots;
using Glasstake.Editing.Zoom;
using Glasstake.Studio.Localization;
using Wpf.Ui.Controls;
using TextBlock = System.Windows.Controls.TextBlock;

namespace Glasstake.Studio.Editor;

/// <summary>
/// The ZOOM panel (A2): the same zooms the agent proposes with add_zoom. In a take filmed from a shot list a zoom is
/// anchored to steps ("zoom on the element of step 4, hold until step 6") and saved in the shot list's edits.json, so
/// every re-shoot zooms on the element where it is in the new build; in a hand recording it is an area at fixed times,
/// saved in zooms.json of the original recording. Zooms are painted on export (before the look); the take is never
/// changed. The user is the reviewer here, so changes are saved at once.
/// </summary>
public partial class EditorWindow
{
    private const int ManualZoomMs = 3000;

    private readonly DispatcherTimer _zoomTimer = new() { Interval = TimeSpan.FromMilliseconds(150) };

    private ZoomSource? _zoomSource;
    private bool _fillingZoom;
    private bool _zoomBaked;
    private int _zoomRender;
    private static bool _screenshotTaken;

    /// <summary>
    /// Shows the zooms of the opened recording. Called when a recording opens.
    /// </summary>
    private void FillZoom(Recording project)
    {
        _fillingZoom = true;

        try
        {
            try
            {
                _zoomSource = ZoomPlan.Locate(project);
                _zoomBaked = ZoomPlan.IsBaked(project);
            }
            catch (Exception ex) when (ex is IOException or JsonException or ArgumentException or UnauthorizedAccessException)
            {
                _zoomSource = null;
            }

            ZoomPanel.Visibility = _zoomSource == null || project.Width < 1 ? Visibility.Collapsed : Visibility.Visible;

            if (_zoomSource == null)
                return;

            var steps = _zoomSource.Take != null && _take != null;
            ZoomStepControls.Visibility = steps ? Visibility.Visible : Visibility.Collapsed;
            ZoomHintText.Text = _zoomBaked ? Strings.ZoomBaked : steps ? Strings.ZoomHintSteps : Strings.ZoomHintManual;
            ZoomAreaHint.Text = steps ? Strings.ZoomAreaHintSteps : Strings.ZoomAreaHintManual;
            ZoomWhereText.Text = steps ? Text.Format(Strings.ZoomSavedShotList, _zoomSource.ShotList) : Strings.ZoomSavedRecording;
            ZoomAddButton.IsEnabled = !_zoomBaked;

            ZoomFromBox.Items.Clear();
            ZoomUntilBox.Items.Clear();

            if (steps)
            {
                foreach (var step in _steps.Where(w => w.Step.Played))
                {
                    ZoomFromBox.Items.Add(new ComboBoxItem { Content = StepName(step), Tag = step.Step.StepId });
                    ZoomUntilBox.Items.Add(new ComboBoxItem { Content = StepName(step), Tag = step.Step.StepId });
                }

                //The step at the playhead, else the first one with an element.
                var at = _take!.StepAt(PlayheadMs())?.StepId ?? _steps.FirstOrDefault(f => f.Step.Element != null)?.Step.StepId;
                ZoomFromBox.SelectedItem = ZoomFromBox.Items.Cast<ComboBoxItem>().FirstOrDefault(f => (string)f.Tag == at) ?? ZoomFromBox.Items.Cast<ComboBoxItem>().FirstOrDefault();
                ZoomUntilBox.SelectedIndex = ZoomFromBox.SelectedIndex;
            }

            ZoomXBox.Text = ZoomYBox.Text = ZoomWidthBox.Text = ZoomHeightBox.Text = "";
        }
        finally
        {
            _fillingZoom = false;
        }

        FillZoomList(project);
        UpdateZoomValues();
        QueueZoomPreview();
        TakeScreenshotIfAsked();
    }

    private static string StepName(PlacedStep step) => step.Label == step.Step.StepId ? step.Step.StepId : $"{step.Step.StepId} · {step.Label}";

    private void FillZoomList(Recording project)
    {
        List<ZoomEntry> entries;

        try
        {
            entries = _zoomBaked ? [] : ZoomPlan.List(project);
        }
        catch (Exception ex) when (ex is IOException or JsonException or ArgumentException or InvalidOperationException or UnauthorizedAccessException)
        {
            entries = [];
        }

        NoZoomsText.Visibility = entries.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        ZoomList.ItemsSource = entries.Select(ZoomRow).ToList();
    }

    private FrameworkElement ZoomRow(ZoomEntry entry)
    {
        var row = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };

        var remove = new Wpf.Ui.Controls.Button
        {
            Content = new SymbolIcon { Symbol = SymbolRegular.Dismiss16, FontSize = 12 },
            Appearance = ControlAppearance.Transparent,
            Padding = new Thickness(4),
            Focusable = false,
            VerticalAlignment = VerticalAlignment.Top,
            ToolTip = Strings.ZoomRemoveTip
        };
        remove.Click += (_, _) => RemoveZoom(entry);
        DockPanel.SetDock(remove, Dock.Right);
        row.Children.Add(remove);

        var mark = new Border { Width = 4, Height = 14, CornerRadius = new CornerRadius(2), Margin = new Thickness(2, 2, 10, 0), VerticalAlignment = VerticalAlignment.Top };
        mark.SetResourceReference(Border.BackgroundProperty, entry.Anchored ? "Step.Brush" : "Change.Highlight");
        DockPanel.SetDock(mark, Dock.Left);
        row.Children.Add(mark);

        var lines = new StackPanel();
        var text = new TextBlock { Text = entry.Description, FontSize = 12, TextWrapping = TextWrapping.Wrap };
        text.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
        lines.Children.Add(text);

        if (entry.StartMs == null)
        {
            var note = new TextBlock { Text = Text.Format(Strings.ZoomNotPlaying, entry.Note), FontSize = 11, TextWrapping = TextWrapping.Wrap };
            note.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorTertiaryBrush");
            lines.Children.Add(note);
        }

        row.Children.Add(lines);
        return row;
    }

    private void RemoveZoom(ZoomEntry entry)
    {
        if (_zoomSource == null || _item == null)
            return;

        try
        {
            if (entry.Anchored && _zoomSource.ShotListFolder is { } folder)
                ShotEdits.Load(folder).Remove(entry.Id).Save(folder);
            else
                ManualZooms.Load(_zoomSource.ManualFolder).Remove(entry.Id).Save(_zoomSource.ManualFolder);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            Notify(Strings.ZoomSaveFailed, ex.Message, ControlAppearance.Danger);
            return;
        }

        FillZoomList(_item.Project);
        FillShotEdits();
        QueueZoomPreview();
    }

    private void Zoom_Changed(object sender, RoutedEventArgs e)
    {
        if (_fillingZoom || !IsInitialized)
            return;

        UpdateZoomValues();
        QueueZoomPreview();
    }

    private void UpdateZoomValues()
    {
        ZoomLevelValue.Text = ZoomLevelSlider.Value <= 0 ? Strings.ZoomLevelFit : Text.Format(Strings.ZoomLevelValue, ZoomLevelSlider.Value.ToString("0.##", CultureInfo.CurrentCulture));
        ZoomPaddingValue.Text = Text.Format(Strings.ZoomPixels, (int)ZoomPaddingSlider.Value);
        ZoomEaseValue.Text = Text.Format(Strings.ZoomMs, (int)ZoomEaseSlider.Value);
    }

    private double? ZoomLevelChoice => ZoomLevelSlider.Value <= 0 ? null : ZoomLevelSlider.Value;

    /// <summary>
    /// The area typed into the four boxes, null unless all four are whole numbers with a positive size.
    /// </summary>
    private Box? ZoomAreaChoice()
    {
        static int? Parse(string text) => int.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.CurrentCulture, out var value) ? value : null;

        return Parse(ZoomXBox.Text) is { } x && Parse(ZoomYBox.Text) is { } y && Parse(ZoomWidthBox.Text) is { } w && Parse(ZoomHeightBox.Text) is { } h && w > 0 && h > 0
            ? new Box(x, y, w, h)
            : null;
    }

    private string? ZoomStep(ComboBox box) => (box.SelectedItem as ComboBoxItem)?.Tag as string;

    /// <summary>
    /// What the zoom being set up would show while it holds: the typed area, else the element of the picked step.
    /// </summary>
    private ZoomRect? CandidateView(Recording project)
    {
        if (ZoomAreaChoice() is { } area)
            return ZoomGeometry.View(new ZoomRect(area.X, area.Y, area.Width, area.Height), ZoomPaddingSlider.Value, ZoomLevelChoice, project.Width, project.Height);

        if (_zoomSource?.Take is { } take && ZoomStep(ZoomFromBox) is { } stepId && take.Find(stepId)?.Element is { IsEmpty: false } element)
            return ZoomGeometry.View(new ZoomRect(element.X, element.Y, element.Width, element.Height), ZoomPaddingSlider.Value, ZoomLevelChoice, project.Width, project.Height);

        return null;
    }

    private int PlayheadMs() => _clips.Count == 0 ? 0 : Clips.SourceTime(_clips, (int)Math.Max(0, _position));

    private void ZoomAdd_Click(object sender, RoutedEventArgs e)
    {
        if (_zoomSource is not { } source || _item == null)
            return;

        var project = _item.Project;
        var area = ZoomAreaChoice();
        var padding = (int)ZoomPaddingSlider.Value;
        var ease = (int)ZoomEaseSlider.Value;

        try
        {
            if (source.Take != null && source.ShotListFolder is { } folder && ZoomStep(ZoomFromBox) is { } from)
            {
                var until = ZoomStep(ZoomUntilBox);
                var element = source.Take.Find(from)?.Element;

                if (area == null && element is not { IsEmpty: false })
                {
                    Notify(Strings.ZoomNoTarget, Text.Format(Strings.ZoomNoElement, from), ControlAppearance.Caution);
                    return;
                }

                var edit = new AnchoredEdit(AnchoredEdit.NewId(), AnchorKind.Zoom, new StepAnchor(from, EndStepId: until == null || until == from ? null : until),
                    Area: area, FollowElement: area == null, Padding: padding, ZoomLevel: ZoomLevelChoice, EaseMs: ease);

                ShotEdits.Load(folder).Add(edit).Save(folder);
                FillShotEdits();
            }
            else
            {
                if (area is not { } box)
                {
                    Notify(Strings.ZoomNoTarget, Strings.ZoomNoArea, ControlAppearance.Caution);
                    return;
                }

                var (start, end) = OverlayRange();
                var (sourceStart, sourceEnd) = SourceRange(start, Math.Min(Duration, Math.Max(end, start + 1)));
                var originalStart = ZoomPlan.ToOriginal(project, source, sourceStart);
                var originalEnd = ZoomPlan.ToOriginal(project, source, sourceEnd);

                if (originalEnd <= originalStart)
                    originalEnd = originalStart + Math.Max(1, sourceEnd - sourceStart);

                var zoom = new ManualZoom(AnchoredEdit.NewId(), originalStart, originalEnd, box, ZoomLevelChoice, ease, padding);
                ManualZooms.Load(source.ManualFolder).Add(zoom).Save(source.ManualFolder);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
        {
            Notify(Strings.ZoomSaveFailed, ex.Message, ControlAppearance.Danger);
            return;
        }

        FillZoomList(project);
        QueueZoomPreview();
        Notify(Strings.ZoomAdded, Strings.ZoomAddedDetail, ControlAppearance.Success);
    }

    private void QueueZoomPreview()
    {
        _zoomTimer.Stop();
        _zoomTimer.Tick -= ZoomTimer_Tick;
        _zoomTimer.Tick += ZoomTimer_Tick;
        _zoomTimer.Start();
    }

    /// <summary>
    /// The frame at the playhead with the zoom being set up (held), else with the saved zooms as exported.
    /// </summary>
    private async void ZoomTimer_Tick(object? sender, EventArgs e)
    {
        _zoomTimer.Stop();

        if (_item == null || ZoomPanel.Visibility != Visibility.Visible)
        {
            ZoomPreview.Source = null;
            return;
        }

        var project = _item.Project;
        var frames = project.Frames;
        var path = _shownPath ?? (frames.Count > 0 ? frames[frames.Count / 2].Path : null);
        var render = ++_zoomRender;

        if (path == null)
            return;

        ZoomRect? view;

        try
        {
            view = CandidateView(project) ?? (_zoomBaked ? null : ZoomPlan.For(project)?.ViewAt(PlayheadMs()));
        }
        catch (Exception ex) when (ex is IOException or JsonException or ArgumentException or InvalidOperationException)
        {
            view = null;
        }

        try
        {
            var bitmap = await Task.Run(() => ZoomStage.Preview(path, view, 560));

            //A newer change or another recording won.
            if (render == _zoomRender)
                ZoomPreview.Source = bitmap;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException or InvalidOperationException)
        {
            if (render == _zoomRender)
                ZoomPreview.Source = null;
        }
    }

    #region Screenshots for CI

    /// <summary>
    /// With GLASSTAKE_SCREENSHOT set to a PNG path, saves the window (with the inspector scrolled to the panel named by
    /// GLASSTAKE_SCREENSHOT_PANEL, default ZoomPanel) and the panel alone (path with "-panel"), then quits. Used by
    /// the desktop test that shows Amir the new controls in both languages; Studio has no other use for it.
    /// </summary>
    private void TakeScreenshotIfAsked()
    {
        var path = Environment.GetEnvironmentVariable("GLASSTAKE_SCREENSHOT");

        if (string.IsNullOrWhiteSpace(path) || _screenshotTaken)
            return;

        _screenshotTaken = true;
        var name = Environment.GetEnvironmentVariable("GLASSTAKE_SCREENSHOT_PANEL") is { Length: > 0 } panel ? panel : nameof(ZoomPanel);

        //Large enough for the stage, the timeline and the inspector next to each other.
        WindowState = WindowState.Normal;
        Left = 0;
        Top = 0;
        Width = 1600;
        Height = 1000;

        //Give the frame, the timeline and the previews time to load.
        var wait = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        wait.Tick += (_, _) =>
        {
            wait.Stop();

            try
            {
                if (FindName(name) is FrameworkElement element)
                {
                    element.BringIntoView();
                    UpdateLayout();
                }

                Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                SavePng(this, path);

                if (FindName(name) is FrameworkElement shown && shown.ActualWidth > 0)
                    SavePng(shown, Path.Combine(Path.GetDirectoryName(path) ?? ".", Path.GetFileNameWithoutExtension(path) + "-panel.png"));
            }
            catch (Exception ex)
            {
                File.WriteAllText(path + ".error.txt", ex.ToString());
            }

            Application.Current.Shutdown();
        };
        wait.Start();
    }

    private static void SavePng(FrameworkElement element, string path)
    {
        var source = element is Window { Content: FrameworkElement content } ? content : element;
        var dpi = VisualTreeHelper.GetDpi(source);
        var width = Math.Max(1, source.ActualWidth);
        var height = Math.Max(1, source.ActualHeight);

        //Mica is not drawn by RenderTargetBitmap: paint the theme's window background first.
        var visual = new DrawingVisual();

        using (var context = visual.RenderOpen())
        {
            var background = source.TryFindResource("ApplicationBackgroundBrush") as Brush ?? Brushes.Black;
            context.DrawRectangle(background, null, new Rect(0, 0, width, height));
            context.DrawRectangle(new VisualBrush(source) { Stretch = Stretch.None, AlignmentX = AlignmentX.Left, AlignmentY = AlignmentY.Top }, null, new Rect(0, 0, width, height));
        }

        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(width * dpi.DpiScaleX), (int)Math.Ceiling(height * dpi.DpiScaleY), dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
        bitmap.Render(visual);

        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);

        using var stream = File.Create(path);
        encoder.Save(stream);
    }

    #endregion
}
