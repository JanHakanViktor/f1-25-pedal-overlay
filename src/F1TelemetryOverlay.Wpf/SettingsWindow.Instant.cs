using System.Windows;
using System.Windows.Controls;
using F1TelemetryOverlay.Core;
using CheckBox = System.Windows.Controls.CheckBox;
using TextBox = System.Windows.Controls.TextBox;

namespace F1TelemetryOverlay.Wpf;

public partial class SettingsWindow
{
    private bool _loadingForm;
    private bool _applyingInstant;
    private bool _instantReady;

    private void WireInstantChanges()
    {
        SaveButton.Visibility = Visibility.Collapsed;
        SaveButton.IsDefault = false;
        CancelButton.Content = "Close";
        FooterHintText.MaxWidth = 430;
        FooterHintText.Text = "Changes apply and save immediately.";
        foreach (CheckBox box in new[] { _pedalsEnabled, _pedalsLocked, _tyreWearEnabled, _tyreWearLocked,
            _temperatureEnabled, _temperatureLocked, _steeringDefault }
            .Concat(_drivingEditors.Values.SelectMany(e => new[] { e.Enabled, e.Locked })))
        {
            box.Checked += (_, _) => ApplyInstantly();
            box.Unchecked += (_, _) => ApplyInstantly();
        }
        foreach (Slider slider in new[] { _transparency, _pedalsScale, _tyreWearOpacity, _tyreWearScale,
            _temperatureOpacity, _temperatureScale, _sensitivity, _duration }
            .Concat(_drivingEditors.Values.SelectMany(e => new[] { e.Opacity, e.Scale })))
            slider.ValueChanged += (_, _) => ApplyInstantly();
        foreach (TextBox box in new[] { _udpPort, _singleColor, _toggleVisibility, _toggleLock, _toggleDemo, _toggleSteering, _quit })
            box.TextChanged += (_, _) => ApplyInstantly();
        _steeringPosition.SelectionChanged += (_, _) => ApplyInstantly();
        _layoutMode.SelectionChanged += (_, _) =>
        {
            if (!_instantReady || _loadingForm || _applyingInstant || _layoutMode.SelectedIndex < 0) return;
            if (_arranging) _endArrange?.Invoke();
            LayoutMode mode = (LayoutMode)_layoutMode.SelectedIndex;
            ApplyInstantly();
            if (_selectLayout?.Invoke(mode) == true)
            {
                _initial = _currentSettings?.Invoke() ?? _initial;
                PopulateFromSettings(_initial);
            }
            else FooterHintText.Text = "Could not switch layout. The previous layout is still active.";
        };
        _instantReady = true;
    }

    private void ApplyInstantly()
    {
        if (!_instantReady || _loadingForm || _applyingInstant) return;
        _applyingInstant = true;
        try { SavePending(false); }
        finally { _applyingInstant = false; }
    }
}
