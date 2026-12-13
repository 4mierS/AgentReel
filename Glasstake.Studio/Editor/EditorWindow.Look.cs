using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Glasstake.Core;
using Glasstake.Editing.Style;
using Glasstake.Studio.Localization;
using Wpf.Ui.Controls;

namespace Glasstake.Studio.Editor;

/// <summary>
/// The LOOK panel: the same look the agent sets with set_style (background, padding, corners, shadow, shape), kept in
/// style.json of the shot list or the hand recording and painted on export. Changes are saved at once; the take is
/// never changed, so there is nothing to undo in the recording.
/// </summary>
public partial class EditorWindow
{
    private const string CustomBackground = "custom";

    private readonly DispatcherTimer _lookTimer = new() { Interval = TimeSpan.FromMilliseconds(150) };

    private StyleLocation? _lookLocation;
    private VideoStyle _lookBase = VideoStyle.Default;
    private bool _fillingLook;
    private int _lookRender;

    /// <summary>
    /// Shows the look of the opened recording. Called when a recording opens.
    /// </summary>
    private void FillLook(Recording project)
    {
        _fillingLook = true;

        try
        {
            try
            {
                _lookLocation = StyleLocation.Of(project);
            }
            catch (ArgumentException)
            {
                _lookLocation = new StyleLocation(project.Folder, null);
            }

            var style = _lookLocation.Load();
            _lookBase = style ?? VideoStyle.Default;

            LookBackgroundBox.Items.Clear();

            foreach (var (id, _, _) in VideoStyle.Backgrounds)
                LookBackgroundBox.Items.Add(new ComboBoxItem { Content = BackgroundName(id), Tag = id });

            var named = VideoStyle.Backgrounds.FirstOrDefault(f => f.Color == _lookBase.Background && f.To == _lookBase.BackgroundTo);

            if (named.Id == null)
            {
                //A color the agent or style.json chose: keep it selectable.
                var colors = _lookBase.BackgroundTo == null ? _lookBase.Background : $"{_lookBase.Background} → {_lookBase.BackgroundTo}";
                LookBackgroundBox.Items.Add(new ComboBoxItem { Content = Text.Format(Strings.LookBackgroundCustom, colors), Tag = CustomBackground });
            }

            LookBackgroundBox.SelectedItem = LookBackgroundBox.Items.Cast<ComboBoxItem>().First(f => (string)f.Tag == (named.Id ?? CustomBackground));
            LookPaddingSlider.Value = Math.Min(LookPaddingSlider.Maximum, _lookBase.Padding);
            LookCornersSlider.Value = Math.Min(LookCornersSlider.Maximum, _lookBase.CornerRadius);
            LookShadowSlider.Value = _lookBase.Shadow;
            LookShapeBox.SelectedItem = LookShapeBox.Items.Cast<ComboBoxItem>().FirstOrDefault(f => (string)f.Tag == (_lookBase.Aspect ?? "")) ?? LookShapeBox.Items[0];
            LookSwitch.IsChecked = style != null;
            LookWhereText.Text = _lookLocation.ShotList != null ? Text.Format(Strings.LookSavedShotList, _lookLocation.ShotList) : Strings.LookSavedRecording;
        }
        finally
        {
            _fillingLook = false;
        }

        UpdateLookValues();
        QueueLookPreview();
    }

    private void Look_Changed(object sender, RoutedEventArgs e)
    {
        if (_fillingLook || _lookLocation == null || !IsInitialized)
            return;

        UpdateLookValues();
        var style = LookFromControls();

        try
        {
            if (style == null)
                _lookLocation.Delete();
            else
                _lookLocation.Save(style);

            if (style != null)
                _lookBase = style;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            Notify(Strings.LookSaveFailed, ex.Message, ControlAppearance.Danger);
        }

        QueueLookPreview();
    }

    /// <summary>
    /// The look the controls show, null when it is switched off. Values without a control (gradient angle, shadow
    /// softness and offset) are kept from the saved look.
    /// </summary>
    private VideoStyle? LookFromControls()
    {
        if (LookSwitch.IsChecked != true)
            return null;

        var style = _lookBase;

        if (LookBackgroundBox.SelectedItem is ComboBoxItem { Tag: string id } && id != CustomBackground)
        {
            var named = VideoStyle.Backgrounds.First(f => f.Id == id);
            style = style with { Background = named.Color, BackgroundTo = named.To };
        }

        var aspect = (LookShapeBox.SelectedItem as ComboBoxItem)?.Tag as string;

        return style with
        {
            Padding = (int)LookPaddingSlider.Value,
            CornerRadius = (int)LookCornersSlider.Value,
            Shadow = (int)LookShadowSlider.Value,
            Aspect = string.IsNullOrEmpty(aspect) ? null : aspect
        };
    }

    private void UpdateLookValues()
    {
        LookControls.Visibility = LookSwitch.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        LookPaddingValue.Text = Text.Format(Strings.LookPixels, (int)LookPaddingSlider.Value);
        LookCornersValue.Text = Text.Format(Strings.LookPixels, (int)LookCornersSlider.Value);
        LookShadowValue.Text = Text.Format(Strings.LookPercent, (int)LookShadowSlider.Value);
    }

    private void QueueLookPreview()
    {
        _lookTimer.Stop();
        _lookTimer.Tick -= LookTimer_Tick;
        _lookTimer.Tick += LookTimer_Tick;
        _lookTimer.Start();
    }

    private async void LookTimer_Tick(object? sender, EventArgs e)
    {
        _lookTimer.Stop();

        if (_item == null || LookSwitch.IsChecked != true)
        {
            LookPreview.Source = null;
            return;
        }

        var frames = _item.Project.Frames;
        var path = _shownPath ?? (frames.Count > 0 ? frames[frames.Count / 2].Path : null);
        var style = LookFromControls();
        var render = ++_lookRender;

        if (path == null || style == null)
            return;

        try
        {
            var bitmap = await Task.Run(() => StylePreview.Render(path, style, 560));

            //A newer change or another recording won.
            if (render == _lookRender)
                LookPreview.Source = bitmap;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException or InvalidOperationException)
        {
            if (render == _lookRender)
                LookPreview.Source = null;
        }
    }

    private static string BackgroundName(string id) => id switch
    {
        "indigo" => Strings.LookBackgroundIndigo,
        "ocean" => Strings.LookBackgroundOcean,
        "sunset" => Strings.LookBackgroundSunset,
        "mint" => Strings.LookBackgroundMint,
        "light" => Strings.LookBackgroundLight,
        "dark" => Strings.LookBackgroundDark,
        "white" => Strings.LookBackgroundWhite,
        "black" => Strings.LookBackgroundBlack,
        _ => id
    };
}
