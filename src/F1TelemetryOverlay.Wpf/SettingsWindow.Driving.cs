using System.Windows;
using System.Windows.Controls;
using F1TelemetryOverlay.Core;
using CheckBox = System.Windows.Controls.CheckBox;
using ComboBox = System.Windows.Controls.ComboBox;
using Button = System.Windows.Controls.Button;

namespace F1TelemetryOverlay.Wpf;

public partial class SettingsWindow
{
    private readonly Dictionary<DrivingWidget, DrivingEditor> _drivingEditors = [];
    private readonly ComboBox _layoutMode = new();
    private readonly TextBlock _layoutDescription = new();
    private Func<LayoutMode, bool>? _selectLayout;
    private AppSettings? _layoutBaseline;

    private sealed class DrivingEditor
    {
        public CheckBox Enabled { get; } = new();
        public CheckBox Locked { get; } = new();
        public Slider Opacity { get; } = new();
        public Slider Scale { get; } = new();
        public OverlayWidgetSettings Pending { get; set; } = DrivingWidgets.Default.Timing;
        public bool Reset { get; set; }
    }

    private void BuildDrivingOptions()
    {
        foreach (string mode in new[] { "Automatic by session", "Practice", "Qualifying", "Race" }) _layoutMode.Items.Add(mode);
        RegisterDynamicName("LayoutModeSelector", _layoutMode);
        _layoutMode.Margin = new Thickness(0, 0, 0, 8);
        _layoutDescription.Foreground = Brush("#AAB5C2");
        _layoutDescription.TextWrapping = TextWrapping.Wrap;
        OverlaysPage.Children.Insert(0, Section("Session layouts",
            "Each layout remembers enabled widgets, positions, scale and opacity. Automatic switching waits while this hub is open.",
            _layoutDescription, _layoutMode));

        foreach (DrivingWidget kind in Enum.GetValues<DrivingWidget>())
        {
            DrivingEditor editor = new();
            _drivingEditors.Add(kind, editor);
            OverlayWidgetSettings value = _initial.Driving.Get(kind);
            ConfigureSlider(editor.Opacity, 0.2, 1, 0.01, 0.1, value.Opacity);
            ConfigureSlider(editor.Scale, 0.5, 2, 0.01, 0.1, value.Scale);
            (string title, string description, string preview) = kind switch
            {
                DrivingWidget.Timing => ("LAP & SECTORS", "Live delta against your fastest valid lap recorded this session. Faster is green; invalid laps are marked clearly.", "SESSION BEST\n−0.25\nS1 −0.12  S2 −0.13"),
                DrivingWidget.Fuel => ("FUEL", "Race fuel surplus or deficit in laps, fuel used last lap, and the per-lap target to finish. When under-fuelled it shows how much to save each lap.", "−0.40 LAPS\nLAST 1.64 kg/lap\nTARGET 1.58 kg/lap"),
                DrivingWidget.Ers => ("ERS", "Current deploy mode, always visible, plus battery charge and energy used and generated (MGU-K + MGU-H) this lap against the standard 4 MJ allowance.", "OVERTAKE\nBATTERY 62%\nUSED 2.30 / 4.00 MJ"),
                _ => ("WEATHER & TYRES", "Forecast for this session with rain risk, estimated track wetness, and the tyre and pit lap to use, from forecast, tyre wear, laps left and what the field is running. Amber slots show rain the forecast does not show but could still arrive.", "BOX IN 2 LAPS\n→ INTERS"),
            };
            FrameworkElement visual = new TextBlock
            {
                Text = preview, FontSize = 13, Foreground = Brush("#D7DEE6"),
                VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap,
            };
            if (kind == DrivingWidget.Weather)
            {
                WeatherTimeline timeline = new() { Width = 138 };
                timeline.SetSlots(WeatherTimeline.DemoSlots.Take(5).ToArray());
                StackPanel stack = new() { VerticalAlignment = VerticalAlignment.Center };
                stack.Children.Add(timeline);
                stack.Children.Add(new TextBlock { Text = preview, FontSize = 12, Foreground = Brush("#FFD84A"), Margin = new Thickness(0, 6, 0, 0), TextWrapping = TextWrapping.Wrap });
                visual = stack;
            }
            OverlaysPage.Children.Insert(1 + (int)kind, CreateOverlayCard(title, description, kind.ToString(), visual,
                editor.Enabled, editor.Locked, editor.Opacity, editor.Scale,
                () => editor.Pending, v => editor.Pending = v, () => editor.Reset = true));
        }
    }

    private void PopulateDriving(AppSettings settings)
    {
        bool wasLoading = _loadingForm;
        _loadingForm = true;
        _layoutBaseline = settings;
        _layoutMode.SelectedIndex = (int)settings.LayoutMode;
        _layoutDescription.Text = $"Editing: {settings.ActiveLayout}. Changes apply immediately to this layout.";
        foreach ((DrivingWidget kind, DrivingEditor editor) in _drivingEditors)
        {
            OverlayWidgetSettings value = settings.Driving.Get(kind);
            editor.Pending = value;
            editor.Reset = false;
            editor.Enabled.IsChecked = value.Enabled;
            editor.Locked.IsChecked = value.Locked;
            editor.Opacity.Value = value.Opacity;
            editor.Scale.Value = value.Scale;
        }
        _loadingForm = wasLoading;
    }

    private AppSettings WithDrivingSettings(AppSettings candidate)
    {
        AppSettings baseline = _layoutBaseline ?? _initial;
        AppSettings current = _currentSettings?.Invoke() ?? baseline;
        DrivingWidgets driving = baseline.Driving;
        foreach ((DrivingWidget kind, DrivingEditor editor) in _drivingEditors)
        {
            OverlayWidgetSettings position = editor.Reset ? editor.Pending : current.Driving.Get(kind);
            driving = driving.Set(kind, editor.Pending with
            {
                Enabled = editor.Enabled.IsChecked == true, Locked = editor.Locked.IsChecked == true,
                Opacity = editor.Opacity.Value, Scale = editor.Scale.Value,
                Left = position.Left, Top = position.Top,
            });
        }
        return candidate with { Driving = driving, LayoutMode = baseline.LayoutMode,
            ActiveLayout = baseline.ActiveLayout, Layouts = baseline.Layouts };
    }
}
