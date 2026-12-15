using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Glasstake.Core;
using Glasstake.Editing.Cursor;
using Glasstake.Studio.Localization;
using Wpf.Ui.Controls;

namespace Glasstake.Studio.Editor;

/// <summary>
/// The CURSOR panel (A4): the same cursor settings the agent sets with set_cursor (on/off, size, smoothing, click
/// effect), kept in cursor.json next to the look (shot list or hand recording) or for this video only, and painted on
/// export. Changes are saved at once; the take is never changed.
/// </summary>
public partial class EditorWindow
{
    private readonly DispatcherTimer _cursorTimer = new() { Interval = TimeSpan.FromMilliseconds(150) };

    private Recording? _cursorRecording;
    private CursorLocation? _cursorLocation;
    private CursorSettings _cursorBase = CursorSettings.Default;
    private bool _fillingCursor;
    private int _cursorRender;

    /// <summary>
    /// Shows the cursor settings of the opened recording. Called when a recording opens.
    /// </summary>
    private void FillCursor(Recording project)
    {
        _cursorRecording = project;
        _cursorLocation = CursorLocation.Of(project);

        CursorOnlyThisCheck.Visibility = _cursorLocation.OwnFolder == null ? Visibility.Collapsed : Visibility.Visible;
        ShowCursorSettings(_cursorLocation.HasOverride);

        var kind = SafeKind(project);
        CursorSourceText.Text = kind switch
        {
            "clicks" => Text.Format(Strings.CursorFromClicks, CursorSource.MotionFor(project, 50)?.Clicks.Count ?? 0),
            "track" => Strings.CursorFromTrack,
            _ => Strings.CursorNoPositions
        };
    }

    /// <summary>
    /// Puts the saved settings (the override, or the shared ones) into the controls.
    /// </summary>
    private void ShowCursorSettings(bool own)
    {
        if (_cursorLocation == null)
            return;

        _fillingCursor = true;

        try
        {
            var settings = own && _cursorLocation.OwnFolder != null ? CursorSettings.Load(_cursorLocation.OwnFolder) : CursorSettings.Load(_cursorLocation.Folder);
            _cursorBase = settings ?? CursorSettings.Default;

            CursorOnlyThisCheck.IsChecked = own;
            CursorSwitch.IsChecked = settings is { Enabled: true };
            CursorScaleSlider.Value = Math.Clamp(_cursorBase.Scale, CursorScaleSlider.Minimum, CursorScaleSlider.Maximum);
            CursorSmoothingSlider.Value = _cursorBase.Smoothing;
            CursorEffectBox.SelectedItem = CursorEffectBox.Items.Cast<ComboBoxItem>().FirstOrDefault(f => (string)f.Tag == _cursorBase.ClickEffect) ?? CursorEffectBox.Items[0];
            CursorWhereText.Text = own ? Strings.CursorSavedOverride : _cursorLocation.ShotList != null ? Text.Format(Strings.CursorSavedShotList, _cursorLocation.ShotList) : Strings.CursorSavedRecording;
        }
        finally
        {
            _fillingCursor = false;
        }

        UpdateCursorValues();
        QueueCursorPreview();
    }

    private void Cursor_Changed(object sender, RoutedEventArgs e)
    {
        if (_fillingCursor || _cursorLocation == null || !IsInitialized)
            return;

        UpdateCursorValues();
        SaveCursor();
        QueueCursorPreview();
    }

    private void CursorOnlyThis_Changed(object sender, RoutedEventArgs e)
    {
        if (_fillingCursor || _cursorLocation?.OwnFolder is not { } own || !IsInitialized)
            return;

        if (CursorOnlyThisCheck.IsChecked == true)
        {
            //Starts from what the video shows now.
            SaveCursor();
            ShowCursorSettings(true);
            return;
        }

        try
        {
            CursorSettings.Delete(own);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Notify(Strings.CursorSaveFailed, ex.Message, ControlAppearance.Danger);
        }

        ShowCursorSettings(false);
    }

    /// <summary>
    /// Saves the controls: switched off, the shared settings are removed (exports show the frames as filmed), an
    /// override is kept switched off (so it can turn one video's cursor off).
    /// </summary>
    private void SaveCursor()
    {
        if (_cursorLocation == null)
            return;

        var own = CursorOnlyThisCheck.IsChecked == true && _cursorLocation.OwnFolder != null;
        var folder = own ? _cursorLocation.OwnFolder! : _cursorLocation.Folder;
        var settings = CursorFromControls();

        try
        {
            if (settings.Enabled || own)
                settings.Save(folder);
            else
                CursorSettings.Delete(folder);

            _cursorBase = settings;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            Notify(Strings.CursorSaveFailed, ex.Message, ControlAppearance.Danger);
        }
    }

    /// <summary>
    /// The settings the controls show. The click color has no control and is kept from the saved settings.
    /// </summary>
    private CursorSettings CursorFromControls() => _cursorBase with
    {
        Enabled = CursorSwitch.IsChecked == true,
        Scale = CursorScaleSlider.Value,
        Smoothing = (int)CursorSmoothingSlider.Value,
        ClickEffect = (CursorEffectBox.SelectedItem as ComboBoxItem)?.Tag as string ?? CursorSettings.Ripple
    };

    private void UpdateCursorValues()
    {
        CursorControls.Visibility = CursorSwitch.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        CursorScaleValue.Text = Text.Format(Strings.CursorScaleValue, CursorScaleSlider.Value.ToString("0.##", CultureInfo.CurrentCulture));
        CursorSmoothingValue.Text = Text.Format(Strings.LookPercent, (int)CursorSmoothingSlider.Value);
    }

    private void QueueCursorPreview()
    {
        _cursorTimer.Stop();
        _cursorTimer.Tick -= CursorTimer_Tick;
        _cursorTimer.Tick += CursorTimer_Tick;
        _cursorTimer.Start();
    }

    private async void CursorTimer_Tick(object? sender, EventArgs e)
    {
        _cursorTimer.Stop();

        if (_cursorRecording is not { } recording || CursorSwitch.IsChecked != true)
        {
            CursorPreviewImage.Source = null;
            return;
        }

        var settings = CursorFromControls();
        var render = ++_cursorRender;

        try
        {
            var preview = await Task.Run(() => CursorPreview.Render(recording, settings, 560));

            //A newer change or another recording won.
            if (render == _cursorRender)
                CursorPreviewImage.Source = preview?.Image;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException or InvalidOperationException)
        {
            if (render == _cursorRender)
                CursorPreviewImage.Source = null;
        }
    }

    private static string? SafeKind(Recording project)
    {
        try
        {
            return CursorSource.KindOf(project);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }
}
