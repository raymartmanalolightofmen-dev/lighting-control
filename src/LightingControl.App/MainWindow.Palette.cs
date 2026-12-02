using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using LightingControl.Engine;

namespace LightingControl.App;

/// <summary>Preset palette: presets and sequences organised in folders.</summary>
public partial class MainWindow
{
    private sealed record FolderChoice(Guid? Id, string Name);

    private sealed record PaletteNode(TreeViewItem Item, Ellipse ActiveDot);

    private readonly Dictionary<Guid, PaletteNode> _paletteNodes = new();
    private readonly HashSet<Guid> _collapsedFolders = new();
    private string _paletteSignature = "";
    private Guid? _paletteSelectedId;
    private bool _paletteSyncing;
    private int _presetCounter = 1;
    private int _sequenceCounter = 1;
    private int _folderCounter = 1;

    private PaletteState? PaletteItem(Guid? id) =>
        id is { } g ? _state?.Palette.FirstOrDefault(p => p.Id == g) : null;

    private void RefreshPalette()
    {
        if (_state is null) return;
        string signature = string.Join("|", _state.Palette.Select(p =>
            $"{p.Id}:{p.Name}:{p.Kind}:{p.ParentId}:{string.Join(",", p.Steps)}"));
        if (signature != _paletteSignature)
        {
            _paletteSignature = signature;
            if (_paletteSelectedId is { } sel && PaletteItem(sel) is null) _paletteSelectedId = null;
            RebuildPaletteTree();
            ShowPaletteDetails();
        }

        foreach (var p in _state.Palette)
            if (_paletteNodes.TryGetValue(p.Id, out var node))
                node.ActiveDot.Fill = p.Active ? ActiveBrush : Brushes.Transparent;
        if (PaletteItem(_paletteSelectedId) is { Kind: "sequence" } seq)
            RecallButton.Content = seq.Active ? "Stop" : "Play";
    }

    private static readonly Brush ActiveBrush = new SolidColorBrush(Color.FromRgb(0x5B, 0xFF, 0x9C));

    private void RebuildPaletteTree()
    {
        _paletteSyncing = true;
        try
        {
            PaletteTree.Items.Clear();
            _paletteNodes.Clear();
            if (_state!.Palette.Count == 0)
            {
                PaletteTree.Items.Add(new TreeViewItem
                {
                    Header = new TextBlock
                    {
                        Text = "No presets yet. Select some lights, set a look, then press + Preset.",
                        TextWrapping = TextWrapping.Wrap, Width = 240, Foreground = (Brush)FindResource("Muted"), FontSize = 12,
                    },
                    Focusable = false,
                });
                return;
            }
            AddPaletteChildren(PaletteTree.Items, null);
        }
        finally
        {
            _paletteSyncing = false;
        }
    }

    private void AddPaletteChildren(ItemCollection items, Guid? parent)
    {
        var children = _state!.Palette.Where(p => p.ParentId == parent)
            .OrderBy(p => p.Kind == "folder" ? 0 : 1).ThenBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase);
        foreach (var p in children)
        {
            var dot = new Ellipse { Width = 8, Height = 8, Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center };
            var header = new StackPanel { Orientation = Orientation.Horizontal };
            header.Children.Add(dot);
            header.Children.Add(new TextBlock { Text = KindIcon(p.Kind), Width = 20, Foreground = KindBrush(p.Kind) });
            header.Children.Add(new TextBlock { Text = p.Name });
            if (p.Kind == "sequence")
                header.Children.Add(new TextBlock { Text = $"  {p.Steps.Count} steps", Foreground = (Brush)FindResource("Muted"), FontSize = 11, VerticalAlignment = VerticalAlignment.Center });
            else if (p.Kind == "preset")
                header.Children.Add(new TextBlock { Text = $"  {p.Fixtures} lights", Foreground = (Brush)FindResource("Muted"), FontSize = 11, VerticalAlignment = VerticalAlignment.Center });

            var item = new TreeViewItem { Header = header, Tag = p.Id, Padding = new Thickness(2, 3, 2, 3) };
            if (p.Kind == "folder")
            {
                item.IsExpanded = !_collapsedFolders.Contains(p.Id);
                item.Expanded += (_, e) => { _collapsedFolders.Remove(p.Id); e.Handled = true; };
                item.Collapsed += (_, e) => { _collapsedFolders.Add(p.Id); e.Handled = true; };
                AddPaletteChildren(item.Items, p.Id);
            }
            items.Add(item);
            _paletteNodes[p.Id] = new PaletteNode(item, dot);
            if (_paletteSelectedId == p.Id) item.IsSelected = true;
        }
    }

    private static string KindIcon(string kind) => kind switch
    {
        "folder" => "▸",
        "sequence" => "↻",
        _ => "●",
    };

    private static Brush KindBrush(string kind) => kind switch
    {
        "folder" => new SolidColorBrush(Color.FromRgb(0xF9, 0xD8, 0x71)),
        "sequence" => new SolidColorBrush(Color.FromRgb(0xB4, 0x8C, 0xFF)),
        _ => new SolidColorBrush(Color.FromRgb(0x5B, 0x8C, 0xFF)),
    };

    private void OnPaletteSelected(object sender, RoutedPropertyChangedEventArgs<object> e)
    {
        if (_paletteSyncing) return;
        _paletteSelectedId = (e.NewValue as TreeViewItem)?.Tag as Guid?;
        _context = ShortcutContext.Palette;
        ShowPaletteDetails();
    }

    private void OnPaletteFocus(object sender, RoutedEventArgs e) => _context = ShortcutContext.Palette;

    private void OnPaletteDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (PaletteItem(_paletteSelectedId) is { Kind: not "folder" } p)
        {
            _controller.RecallPaletteItem(p.Id);
            e.Handled = true;
        }
    }

    private void ShowPaletteDetails()
    {
        var p = PaletteItem(_paletteSelectedId);
        PaletteDetails.Visibility = p is null ? Visibility.Collapsed : Visibility.Visible;
        if (p is null || _state is null) return;

        _paletteSyncing = true;
        try
        {
            if (!PaletteNameBox.IsKeyboardFocusWithin) PaletteNameBox.Text = p.Name;

            // Folders a item can move into: the top level and any folder that isn't itself or inside it.
            var folders = new List<FolderChoice> { new(null, "(top level)") };
            foreach (var f in _state.Palette.Where(x => x.Kind == "folder" && !IsInside(x.Id, p.Id)))
                folders.Add(new FolderChoice(f.Id, FolderPath(f.Id)));
            PaletteFolderBox.ItemsSource = folders;
            PaletteFolderBox.SelectedItem = folders.FirstOrDefault(f => f.Id == p.ParentId);

            RecallButton.Visibility = p.Kind == "folder" ? Visibility.Collapsed : Visibility.Visible;
            AddToPanelButton.Visibility = p.Kind == "folder" ? Visibility.Collapsed : Visibility.Visible;
            RecallButton.Content = p.Kind == "sequence" ? (p.Active ? "Stop" : "Play") : "Recall";

            SequenceEditor.Visibility = p.Kind == "sequence" ? Visibility.Visible : Visibility.Collapsed;
            if (p.Kind == "sequence")
            {
                StepList.ItemsSource = p.Steps.Select((s, i) => $"{i + 1}. {PaletteItem(s)?.Name ?? "(missing)"}").ToList();
                StepPresetBox.ItemsSource = _state.Palette.Where(x => x.Kind == "preset").ToList();
                if (StepPresetBox.SelectedIndex < 0 && StepPresetBox.Items.Count > 0) StepPresetBox.SelectedIndex = 0;
                LoopBox.IsChecked = p.Loop;
                BeatSyncBox.IsChecked = p.BeatSync;
                StepTimeLabel.Text = p.BeatSync ? "Beats per step" : "Seconds per step";
                if (!StepTimeBox.IsKeyboardFocusWithin)
                    StepTimeBox.Text = (p.BeatSync ? p.StepBeats : p.HoldSeconds).ToString("0.###", CultureInfo.CurrentCulture);
                FadeSlider.Value = p.Fade;
            }
        }
        finally
        {
            _paletteSyncing = false;
        }
    }

    /// <summary>True when <paramref name="id"/> is <paramref name="ancestor"/> or sits somewhere inside it.</summary>
    private bool IsInside(Guid id, Guid ancestor)
    {
        for (Guid? cur = id; cur is { } c; cur = PaletteItem(c)?.ParentId)
            if (c == ancestor) return true;
        return false;
    }

    private string FolderPath(Guid id)
    {
        var parts = new List<string>();
        for (Guid? cur = id; cur is { } c && parts.Count < 32; cur = PaletteItem(c)?.ParentId)
            parts.Insert(0, PaletteItem(c)?.Name ?? "?");
        return string.Join(" / ", parts);
    }

    /// <summary>Folder for a new item: the selected folder, or the folder holding the selected item.</summary>
    private Guid? TargetFolder()
    {
        var p = PaletteItem(_paletteSelectedId);
        return p is null ? null : p.Kind == "folder" ? p.Id : p.ParentId;
    }

    private void SelectPaletteItem(Guid id)
    {
        _paletteSelectedId = id;
        if (TargetFolder() is { } folder) _collapsedFolders.Remove(folder);
        _state = _controller.Snapshot();
        _paletteSignature = "";
        RefreshPalette();
    }

    private string UniqueName(string prefix, ref int counter)
    {
        var names = _state?.Palette.Select(p => p.Name).ToHashSet() ?? new HashSet<string>();
        string name;
        do name = $"{prefix} {counter++}"; while (names.Contains(name));
        return name;
    }

    private void OnNewPreset(object sender, RoutedEventArgs e)
    {
        if (_state is null || _state.Fixtures.Count == 0) return;
        var id = _controller.CapturePreset(UniqueName("Preset", ref _presetCounter), _selected.Count > 0 ? _selected.ToList() : null, TargetFolder());
        SelectPaletteItem(id);
        PaletteNameBox.Focus();
        PaletteNameBox.SelectAll();
    }

    private void OnNewSequence(object sender, RoutedEventArgs e)
    {
        var steps = PaletteItem(_paletteSelectedId) is { Kind: "preset" } p ? new[] { p.Id } : Array.Empty<Guid>();
        var id = _controller.AddSequence(UniqueName("Sequence", ref _sequenceCounter), steps, TargetFolder());
        SelectPaletteItem(id);
    }

    private void OnNewFolder(object sender, RoutedEventArgs e)
    {
        var id = _controller.AddFolder(UniqueName("Folder", ref _folderCounter), TargetFolder());
        SelectPaletteItem(id);
        PaletteNameBox.Focus();
        PaletteNameBox.SelectAll();
    }

    private void OnPaletteNameKey(object sender, KeyEventArgs e)
    {
        if (_paletteSelectedId is not { } id) return;
        if (e.Key == Key.Enter)
        {
            _controller.RenamePaletteItem(id, PaletteNameBox.Text);
            PaletteTree.Focus();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            PaletteNameBox.Text = PaletteItem(id)?.Name ?? "";
            PaletteTree.Focus();
            e.Handled = true;
        }
    }

    private void OnPaletteFolderChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_paletteSyncing || _paletteSelectedId is not { } id || PaletteFolderBox.SelectedItem is not FolderChoice f) return;
        if (PaletteItem(id)?.ParentId == f.Id) return;
        _controller.MovePaletteItem(id, f.Id);
        if (f.Id is { } folder) _collapsedFolders.Remove(folder);
    }

    private void OnRecallPalette(object sender, RoutedEventArgs e)
    {
        if (_paletteSelectedId is { } id) _controller.RecallPaletteItem(id);
    }

    private void OnAddPaletteToPanel(object sender, RoutedEventArgs e)
    {
        if (PaletteItem(_paletteSelectedId) is not { Kind: not "folder" } p) return;
        _controller.AddButton(p.Name, p.Id);
    }

    private void OnDeletePalette(object sender, RoutedEventArgs e)
    {
        if (PaletteItem(_paletteSelectedId) is not { } p) return;
        string what = p.Kind == "folder" ? $"the folder \"{p.Name}\" and everything in it" : $"\"{p.Name}\"";
        if (MessageBox.Show(this, $"Delete {what}?", "Delete", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
        _controller.RemovePaletteItem(p.Id);
        _paletteSelectedId = null;
        ShowPaletteDetails();
    }

    // ---------- sequence editor ----------

    private void OnAddStep(object sender, RoutedEventArgs e)
    {
        if (PaletteItem(_paletteSelectedId) is not { Kind: "sequence" } seq || StepPresetBox.SelectedItem is not PaletteState preset) return;
        _controller.EditSequence(seq.Id, steps: seq.Steps.Append(preset.Id).ToList());
    }

    private void OnRemoveStep(object sender, RoutedEventArgs e)
    {
        if (PaletteItem(_paletteSelectedId) is not { Kind: "sequence" } seq || seq.Steps.Count == 0) return;
        int index = StepList.SelectedIndex >= 0 ? StepList.SelectedIndex : seq.Steps.Count - 1;
        var steps = seq.Steps.ToList();
        steps.RemoveAt(index);
        _controller.EditSequence(seq.Id, steps: steps);
    }

    private void OnSequenceSettings(object sender, RoutedEventArgs e)
    {
        if (_paletteSyncing || PaletteItem(_paletteSelectedId) is not { Kind: "sequence" } seq) return;
        bool beat = BeatSyncBox.IsChecked == true;
        double? time = double.TryParse(StepTimeBox.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out double t) && t > 0 ? t : null;
        // The time box shows the unit the sequence had before this change, so only keep it when the unit is unchanged.
        bool sameUnit = beat == seq.BeatSync;
        _controller.EditSequence(seq.Id,
            loop: LoopBox.IsChecked == true,
            beatSync: beat,
            stepBeats: sameUnit && beat ? time : null,
            holdSeconds: sameUnit && !beat ? time : null);
        _state = _controller.Snapshot();
        ShowPaletteDetails();
    }

    private void OnSequenceTimeKey(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        OnSequenceSettings(sender, e);
        PaletteTree.Focus();
        e.Handled = true;
    }

    private void OnFadeChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_paletteSyncing || _paletteSelectedId is not { } id) return;
        _controller.EditSequence(id, fade: e.NewValue);
    }
}
