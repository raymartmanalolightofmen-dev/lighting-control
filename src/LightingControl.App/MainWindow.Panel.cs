using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using LightingControl.Engine;

namespace LightingControl.App;

/// <summary>Control panel: cue buttons, faders, master and tempo.</summary>
public partial class MainWindow
{
    private sealed record PanelWidget(Guid Id, string Kind, Button? Button, Slider? Fader, TextBlock? Value);

    private readonly List<PanelWidget> _panelWidgets = new();
    private string _panelSignature = "";
    private bool _editPanel;
    private int _faderCounter = 1;

    private void RefreshPanel()
    {
        if (_state is null) return;
        string signature = _editPanel + "|" + string.Join("|", _state.Panel.Select(c => $"{c.Id}:{c.Name}:{c.TargetName}"));
        if (signature != _panelSignature)
        {
            _panelSignature = signature;
            RebuildPanel();
        }

        foreach (var w in _panelWidgets)
        {
            var c = _state.Panel.FirstOrDefault(x => x.Id == w.Id);
            if (c is null) continue;
            if (w.Button is { } b)
            {
                b.Background = c.Active ? (Brush)FindResource("Accent") : (Brush)FindResource("ButtonBg");
                b.BorderBrush = c.Active ? Brushes.White : (Brush)FindResource("Line");
            }
            if (w.Fader is { } f && w.Value is { } label && !f.IsMouseCaptureWithin && !f.IsKeyboardFocusWithin)
            {
                _syncing = true;
                try { f.Value = c.Value; }
                finally { _syncing = false; }
                label.Text = $"{Math.Round(c.Value * 100)}%";
            }
        }
    }

    private void RebuildPanel()
    {
        PanelItems.Children.Clear();
        _panelWidgets.Clear();
        PanelEmpty.Visibility = _state!.Panel.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        int buttonNumber = 0;
        foreach (var c in _state.Panel)
        {
            var box = new StackPanel { Margin = new Thickness(0, 0, 8, 8) };
            if (c.Kind == "button")
            {
                buttonNumber++;
                string key = buttonNumber <= 9 ? buttonNumber.ToString(CultureInfo.InvariantCulture) : "";
                var content = new StackPanel();
                content.Children.Add(new TextBlock { Text = c.Name, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, FontWeight = FontWeights.SemiBold });
                if (key != "")
                    content.Children.Add(new TextBlock { Text = key, FontSize = 10, Foreground = (Brush)FindResource("Muted"), HorizontalAlignment = HorizontalAlignment.Center });
                var b = new Button { Content = content, Width = 96, Height = 64, Margin = new Thickness(0), ToolTip = c.TargetName is null ? "Missing preset" : $"Toggle {c.TargetName}" };
                var id = c.Id;
                b.Click += (_, _) => { _controller.OperateControl(id); _context = ShortcutContext.Panel; };
                box.Children.Add(b);
                _panelWidgets.Add(new PanelWidget(c.Id, c.Kind, b, null, null));
            }
            else
            {
                box.Width = 70;
                box.Children.Add(new TextBlock { Text = c.Name, FontSize = 11, TextTrimming = TextTrimming.CharacterEllipsis, HorizontalAlignment = HorizontalAlignment.Center, ToolTip = c.Name });
                var fader = new Slider { Orientation = Orientation.Vertical, Height = 120, Value = c.Value, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 4, 0, 2) };
                var label = new TextBlock { Text = $"{Math.Round(c.Value * 100)}%", FontSize = 11, HorizontalAlignment = HorizontalAlignment.Center };
                var id = c.Id;
                fader.ValueChanged += (_, e) =>
                {
                    label.Text = $"{Math.Round(e.NewValue * 100)}%";
                    if (!_syncing) _controller.OperateControl(id, e.NewValue);
                };
                box.Children.Add(fader);
                box.Children.Add(label);
                _panelWidgets.Add(new PanelWidget(c.Id, c.Kind, null, fader, label));
            }

            if (_editPanel) box.Children.Add(EditStrip(c));
            PanelItems.Children.Add(box);
        }
    }

    private StackPanel EditStrip(ControlState c)
    {
        var strip = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 4, 0, 0) };
        Button Small(string text, string tip, Action act)
        {
            var b = new Button { Content = text, ToolTip = tip, Padding = new Thickness(5, 1, 5, 1), Margin = new Thickness(1), FontSize = 11 };
            b.Click += (_, _) => act();
            return b;
        }
        var id = c.Id;
        strip.Children.Add(Small("◀", "Move left", () => _controller.MoveControl(id, -1)));
        strip.Children.Add(Small("✎", "Rename", () => RenameControl(id, c.Name)));
        strip.Children.Add(Small("✕", "Remove", () => _controller.RemoveControl(id)));
        strip.Children.Add(Small("▶", "Move right", () => _controller.MoveControl(id, 1)));
        return strip;
    }

    private void RenameControl(Guid id, string current)
    {
        var box = new TextBox { Text = current, Margin = new Thickness(12), MinWidth = 240 };
        var ok = new Button { Content = "Rename", IsDefault = true, Margin = new Thickness(12, 0, 6, 12), HorizontalAlignment = HorizontalAlignment.Right };
        var dialog = new Window
        {
            Title = "Rename control", Owner = this, SizeToContent = SizeToContent.WidthAndHeight, ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, Background = (Brush)FindResource("Panel"),
            Content = new StackPanel { Children = { box, ok } },
        };
        ok.Click += (_, _) => dialog.DialogResult = true;
        dialog.Loaded += (_, _) => { box.Focus(); box.SelectAll(); };
        if (dialog.ShowDialog() == true) _controller.RenameControl(id, box.Text);
    }

    private void OnToggleEditPanel(object sender, RoutedEventArgs e)
    {
        _editPanel = !_editPanel;
        EditPanelButton.Content = _editPanel ? "Done editing" : "Edit panel";
        EditPanelButton.Background = _editPanel ? (Brush)FindResource("Accent") : (Brush)FindResource("ButtonBg");
        _context = ShortcutContext.Panel;
    }

    private void OnAddGroupFader(object sender, RoutedEventArgs e)
    {
        if (_selected.Count == 0)
        {
            MessageBox.Show(this, "Select some lights on the stage first. The fader will dim just those lights.", "Fader for selection",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        string name = _selected.Count == 1 && Fixture(_selected.First()) is { } f ? f.Name : $"Group {_faderCounter++}";
        _controller.AddFader(name, ControlKind.GroupFader, _selected.ToList());
    }

    private void OnAddSpeedFader(object sender, RoutedEventArgs e) =>
        _controller.AddFader("Speed", ControlKind.SpeedFader);

    private void OnPanelFocus(object sender, RoutedEventArgs e) => _context = ShortcutContext.Panel;

    private void OnReleaseAll(object sender, RoutedEventArgs e) => _controller.ReleaseAll();

    /// <summary>Toggles the n-th cue button (1-based), as the number keys do.</summary>
    private void TriggerPanelButton(int number)
    {
        var buttons = _state?.Panel.Where(c => c.Kind == "button").ToList();
        if (buttons is not null && number >= 1 && number <= buttons.Count) _controller.OperateControl(buttons[number - 1].Id);
    }

    // ---------- tempo ----------

    private void RefreshTempo()
    {
        if (_state is null) return;
        var show = _state.Show;
        BeatLight.Fill = show.BeatPhase < 0.2 ? (Brush)FindResource("Accent") : new SolidColorBrush(Color.FromRgb(0x3A, 0x42, 0x56));
        if (!BpmBox.IsKeyboardFocusWithin) BpmBox.Text = show.Bpm.ToString("0.#", CultureInfo.CurrentCulture);
        SyncEffectsBox.IsChecked = show.SyncEffectsToBeat;
    }

    private void OnTap(object sender, RoutedEventArgs e) => _controller.TapTempo();

    private void OnBpmKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            OnBpmCommit(sender, e);
            Keyboard.ClearFocus();
            e.Handled = true;
        }
    }

    private void OnBpmCommit(object sender, RoutedEventArgs e)
    {
        if (double.TryParse(BpmBox.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out double bpm) && double.IsFinite(bpm))
            _controller.SetTempo(bpm: bpm);
    }

    private void OnSyncEffects(object sender, RoutedEventArgs e) =>
        _controller.SetTempo(syncEffects: SyncEffectsBox.IsChecked == true);
}
