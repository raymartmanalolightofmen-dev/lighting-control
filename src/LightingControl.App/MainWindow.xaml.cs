using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using LightingControl.Engine;
using LightingControl.Remote;
using ShowEffect = LightingControl.Engine.Effect;

namespace LightingControl.App;

public partial class MainWindow : Window
{
    private static readonly string[] SwatchColors =
    {
        "#FFFFFF", "#FF2A2A", "#FF8C1A", "#FFE11A", "#2AFF5A", "#1AE0FF", "#2A5BFF", "#B42AFF",
        "#FF2AD4", "#FFD8A8", "#A8D8FF", "#FF6F6F", "#8CFF6F", "#6F8CFF", "#FFB36F", "#000000",
    };

    private readonly LightingController _controller = new();
    private readonly DispatcherTimer _uiTimer;
    private readonly HashSet<int> _selected = new();
    private RemoteServer? _remote;
    private StateSnapshot? _state;
    private bool _syncing;
    private bool _padDragging;

    public MainWindow()
    {
        InitializeComponent();
        BuildSwatches();
        BuildEffectButtons();

        try
        {
            _controller.SetOutput(new OutputSettings(Engine.OutputMode.SacnMulticast));
        }
        catch (Exception e)
        {
            OutputError.Text = $"Network output unavailable: {e.Message}";
            _controller.SetOutput(new OutputSettings(Engine.OutputMode.DryRun));
            OutputModeBox.SelectedIndex = 0;
        }
        _controller.Start();

        Stage.FixtureClicked += OnFixtureClicked;
        _uiTimer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(33) };
        _uiTimer.Tick += (_, _) => Refresh();
        _uiTimer.Start();

        Loaded += async (_, _) => await StartRemoteAsync();
    }

    private async Task StartRemoteAsync()
    {
        foreach (int port in new[] { 8080, 8081, 8090, 0 })
        {
            try
            {
                _remote = await RemoteServer.StartAsync(_controller, port);
                var urls = RemoteServer.LanAddresses().Select(ip => $"http://{ip}:{_remote.Port}").ToList();
                RemoteUrls.Text = urls.Count > 0 ? string.Join(Environment.NewLine, urls) : $"http://localhost:{_remote.Port} (no network found)";
                return;
            }
            catch (Exception)
            {
                // Port busy; try the next one.
            }
        }
        RemoteUrls.Text = "Could not start the remote server.";
    }

    protected override async void OnClosing(CancelEventArgs e)
    {
        _uiTimer.Stop();
        _controller.Dispose();
        if (_remote is not null) await _remote.DisposeAsync();
        base.OnClosing(e);
    }

    // ---------- refresh ----------

    private void Refresh()
    {
        _state = _controller.Snapshot();
        var stats = _state.Stats;
        FpsText.Text = $"{stats.Fps:F0} fps";
        LoadText.Text = $"{stats.FrameMs:F1} ms/frame";
        UniversesText.Text = $"{stats.UniversesInUse} / {stats.UniverseCount} universes";
        OutputText.Text = $"Output: {stats.Output}";
        RemoteText.Text = $"Remotes: {_remote?.ClientCount ?? 0}";
        Stage.Update(_state, _selected);

        _syncing = true;
        try
        {
            var show = _state.Show;
            SyncSlider(MasterSlider, MasterValue, show.Master);
            SyncSlider(SpeedSlider, SpeedValue, show.Speed);
            foreach (Button b in EffectButtons.Children)
            {
                bool active = (string)b.Tag == show.Effect;
                b.Background = active ? (Brush)FindResource("Accent") : (Brush)FindResource("ButtonBg");
            }
            BlackoutButton.Content = show.Blackout ? "Blackout on: click to restore" : "Blackout";
            BlackoutButton.Background = new SolidColorBrush(show.Blackout ? Color.FromRgb(0xFF, 0x4D, 0x5E) : Color.FromRgb(0x2A, 0x14, 0x18));
            BlackoutButton.Foreground = show.Blackout ? Brushes.White : new SolidColorBrush(Color.FromRgb(0xFF, 0x9A, 0xA5));

            var first = _selected.Count > 0 ? _state.Fixtures.ElementAtOrDefault(_selected.Min()) : null;
            if (first is not null)
            {
                SyncSlider(DimmerSlider, DimmerValue, first.Dimmer);
                if (first.HasPosition && !_padDragging) PlaceDot(first.Pan, first.Tilt);
            }
        }
        finally
        {
            _syncing = false;
        }
    }

    private static void SyncSlider(Slider slider, TextBlock label, double value)
    {
        if (slider.IsMouseCaptureWithin || slider.IsKeyboardFocusWithin) return;
        slider.Value = value;
        label.Text = $"{Math.Round(value * 100)}%";
    }

    // ---------- selection ----------

    private void OnFixtureClicked(int? id, bool additive)
    {
        if (id is null)
        {
            if (!additive) _selected.Clear();
        }
        else if (additive)
        {
            if (!_selected.Remove(id.Value)) _selected.Add(id.Value);
        }
        else
        {
            _selected.Clear();
            _selected.Add(id.Value);
        }
        SelectionChanged();
    }

    private void OnSelectGroup(object sender, RoutedEventArgs e)
    {
        if (_state is null) return;
        string kind = (string)((Button)sender).Tag;
        _selected.Clear();
        if (kind != "none")
            foreach (var f in _state.Fixtures.Where(f => kind == "all" || f.Kind == kind)) _selected.Add(f.Id);
        SelectionChanged();
    }

    private void SelectionChanged()
    {
        SelectionCount.Text = $"{_selected.Count} selected";
        bool heads = _state is not null && _selected.Any(id => _state.Fixtures.ElementAtOrDefault(id)?.HasPosition == true);
        PositionCard.Visibility = heads ? Visibility.Visible : Visibility.Collapsed;
        Refresh();
    }

    /// <summary>Selected fixtures, or every fixture when nothing is selected.</summary>
    private List<int>? Targets() => _selected.Count > 0 ? _selected.ToList() : null;

    // ---------- fixture controls ----------

    private void BuildSwatches()
    {
        foreach (string hex in SwatchColors)
        {
            var color = (Color)ColorConverter.ConvertFromString(hex);
            var b = new Button
            {
                Background = new SolidColorBrush(color),
                Height = 30,
                Margin = new Thickness(0, 0, 5, 5),
                Padding = new Thickness(0),
                ToolTip = hex,
            };
            b.Click += (_, _) => _controller.Apply(new FixtureChange(Targets(), new Rgb(color.R / 255.0, color.G / 255.0, color.B / 255.0)));
            Swatches.Children.Add(b);
        }
    }

    private void OnDimmerChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (DimmerValue is null) return;
        DimmerValue.Text = $"{Math.Round(e.NewValue * 100)}%";
        if (!_syncing) _controller.Apply(new FixtureChange(Targets(), Dimmer: e.NewValue));
    }

    private void OnPadDown(object sender, MouseButtonEventArgs e)
    {
        _padDragging = true;
        XYPad.CaptureMouse();
        MovePad(e.GetPosition(XYPad));
    }

    private void OnPadMove(object sender, MouseEventArgs e)
    {
        if (_padDragging) MovePad(e.GetPosition(XYPad));
    }

    private void OnPadUp(object sender, MouseButtonEventArgs e)
    {
        _padDragging = false;
        XYPad.ReleaseMouseCapture();
    }

    private void MovePad(Point p)
    {
        double pan = Math.Clamp(p.X / XYPad.ActualWidth, 0, 1);
        double tilt = Math.Clamp(p.Y / XYPad.ActualHeight, 0, 1);
        PlaceDot(pan, tilt);
        _controller.Apply(new FixtureChange(HeadTargets(), Pan: pan, Tilt: tilt));
    }

    private void OnCentre(object sender, RoutedEventArgs e)
    {
        PlaceDot(0.5, 0.5);
        _controller.Apply(new FixtureChange(HeadTargets(), Pan: 0.5, Tilt: 0.5));
    }

    private List<int> HeadTargets() =>
        _selected.Where(id => _state?.Fixtures.ElementAtOrDefault(id)?.HasPosition == true).ToList();

    private void PlaceDot(double pan, double tilt)
    {
        Canvas.SetLeft(XYDot, pan * XYPad.ActualWidth - XYDot.Width / 2);
        Canvas.SetTop(XYDot, tilt * XYPad.ActualHeight - XYDot.Height / 2);
    }

    // ---------- show controls ----------

    private void BuildEffectButtons()
    {
        foreach (var effect in Enum.GetValues<ShowEffect>())
        {
            var b = new Button
            {
                Content = effect == ShowEffect.None ? "Off" : effect.ToString(),
                Tag = effect.ToString().ToLowerInvariant(),
                Margin = new Thickness(0, 0, 4, 4),
                Padding = new Thickness(4, 7, 4, 7),
            };
            b.Click += (_, _) => _controller.Apply(new ShowChange(Effect: effect));
            EffectButtons.Children.Add(b);
        }
    }

    private void OnSpeedChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (SpeedValue is null) return;
        SpeedValue.Text = $"{Math.Round(e.NewValue * 100)}%";
        if (!_syncing) _controller.Apply(new ShowChange(Speed: e.NewValue));
    }

    private void OnMasterChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (MasterValue is null) return;
        MasterValue.Text = $"{Math.Round(e.NewValue * 100)}%";
        if (!_syncing) _controller.Apply(new ShowChange(Master: e.NewValue));
    }

    private void OnBlackout(object sender, RoutedEventArgs e) =>
        _controller.Apply(new ShowChange(Blackout: !(_state?.Show.Blackout ?? false)));

    // ---------- output ----------

    private void OnApplyOutput(object sender, RoutedEventArgs e)
    {
        var mode = OutputModeBox.SelectedIndex switch
        {
            0 => Engine.OutputMode.DryRun,
            2 => Engine.OutputMode.SacnUnicast,
            3 => Engine.OutputMode.ArtNet,
            _ => Engine.OutputMode.SacnMulticast,
        };
        string? target = string.IsNullOrWhiteSpace(TargetBox.Text) ? null : TargetBox.Text.Trim();
        if (target is not null && !System.Net.IPAddress.TryParse(target, out _))
        {
            OutputError.Text = "That isn't a valid IP address, for example 192.168.1.50.";
            return;
        }
        try
        {
            _controller.SetOutput(new OutputSettings(mode, target));
            OutputError.Text = "";
        }
        catch (Exception ex)
        {
            OutputError.Text = ex.Message;
        }
    }
}
