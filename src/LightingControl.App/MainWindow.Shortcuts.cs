using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using LightingControl.Engine;

namespace LightingControl.App;

/// <summary>Keyboard shortcuts, and the panel that lists the ones that apply right now.</summary>
public partial class MainWindow
{
    private enum ShortcutContext { Stage, Design, Palette, Panel }

    public sealed record Shortcut(string Keys, string Action);

    private ShortcutContext _context = ShortcutContext.Stage;
    private ShortcutContext? _shownContext;

    private static readonly Shortcut[] Always =
    {
        new("B", "Blackout on / off"),
        new("T", "Tap tempo"),
        new("R", "Release all presets and sequences"),
        new("1 - 9", "Trigger control panel button"),
        new("D", "Design stage on / off"),
        new("Ctrl+S", "Save show"),
        new("Ctrl+O", "Open show"),
    };

    private static IEnumerable<Shortcut> ContextShortcuts(ShortcutContext context) => context switch
    {
        ShortcutContext.Design => new Shortcut[]
        {
            new("Drag", "Move fixtures"),
            new("Arrows", "Nudge selected fixtures"),
            new("Delete", "Remove selected fixtures"),
            new("Ctrl+A", "Select all fixtures"),
            new("Esc", "Clear selection"),
            new("Ctrl+N", "New empty show"),
        },
        ShortcutContext.Palette => new Shortcut[]
        {
            new("Enter", "Recall preset / play sequence"),
            new("F2", "Rename"),
            new("Delete", "Delete item"),
            new("Ctrl+P", "New preset from selection"),
            new("Ctrl+Shift+N", "New folder"),
        },
        ShortcutContext.Panel => new Shortcut[]
        {
            new("E", "Edit panel on / off"),
            new("Click", "Toggle a cue button"),
        },
        _ => new Shortcut[]
        {
            new("Ctrl+Click", "Add to selection"),
            new("Ctrl+A", "Select all fixtures"),
            new("Esc", "Clear selection"),
            new("Ctrl+P", "Save selection as preset"),
        },
    };

    private void RefreshShortcuts()
    {
        if (_shownContext == _context) return;
        _shownContext = _context;
        ShortcutsTitle.Text = _context switch
        {
            ShortcutContext.Design => "SHORTCUTS · DESIGN",
            ShortcutContext.Palette => "SHORTCUTS · PALETTE",
            ShortcutContext.Panel => "SHORTCUTS · CONTROL PANEL",
            _ => "SHORTCUTS · LIVE",
        };
        ShortcutList.ItemsSource = ContextShortcuts(_context).Concat(Always).ToList();
    }

    private void OnWindowKeyDown(object sender, KeyEventArgs e)
    {
        // Typing in a box (names, BPM, addresses) must never fire shortcuts.
        if (Keyboard.FocusedElement is TextBox) return;
        if (_design) _context = ShortcutContext.Design;

        var mods = Keyboard.Modifiers;
        bool ctrl = mods.HasFlag(ModifierKeys.Control);
        bool shift = mods.HasFlag(ModifierKeys.Shift);
        var key = e.Key == Key.System ? e.SystemKey : e.Key;

        e.Handled = true;
        switch (key)
        {
            case Key.S when ctrl: OnSaveShow(sender, e); return;
            case Key.O when ctrl: OnOpenShow(sender, e); return;
            case Key.N when ctrl && shift: OnNewFolder(sender, e); return;
            case Key.N when ctrl: OnNewShow(sender, e); return;
            case Key.P when ctrl: OnNewPreset(sender, e); return;
            case Key.A when ctrl && _context != ShortcutContext.Palette: SelectAll(); return;
        }

        if (mods is ModifierKeys.None)
        {
            if (_context == ShortcutContext.Palette && HandlePaletteKey(key)) return;
            if (_design && HandleDesignKey(key)) return;

            switch (key)
            {
                case Key.B: OnBlackout(sender, e); return;
                case Key.T: _controller.TapTempo(); return;
                case Key.R: _controller.ReleaseAll(); return;
                case Key.D: OnToggleDesign(sender, e); return;
                case Key.E: OnToggleEditPanel(sender, e); return;
                case Key.Escape:
                    _selected.Clear();
                    SelectionChanged();
                    return;
                case >= Key.D1 and <= Key.D9: TriggerPanelButton(key - Key.D0); return;
                case >= Key.NumPad1 and <= Key.NumPad9: TriggerPanelButton(key - Key.NumPad0); return;
            }
        }
        e.Handled = false;
    }

    private bool HandlePaletteKey(Key key)
    {
        if (_paletteSelectedId is not { } id) return false;
        switch (key)
        {
            case Key.Enter:
                _controller.RecallPaletteItem(id);
                return true;
            case Key.F2:
                PaletteNameBox.Focus();
                PaletteNameBox.SelectAll();
                return true;
            case Key.Delete:
                OnDeletePalette(this, new RoutedEventArgs());
                return true;
        }
        return false;
    }

    private bool HandleDesignKey(Key key)
    {
        // Don't steal arrows from lists the person is navigating.
        bool inList = Keyboard.FocusedElement is ListBoxItem or TreeViewItem or Selector or RangeBase;
        const double step = 0.005;
        switch (key)
        {
            case Key.Delete when _selected.Count > 0:
                OnDeleteFixtures(this, new RoutedEventArgs());
                return true;
            case Key.Left when !inList && _selected.Count > 0: _controller.MoveFixtures(_selected, -step, 0); return true;
            case Key.Right when !inList && _selected.Count > 0: _controller.MoveFixtures(_selected, step, 0); return true;
            case Key.Up when !inList && _selected.Count > 0: _controller.MoveFixtures(_selected, 0, -step); return true;
            case Key.Down when !inList && _selected.Count > 0: _controller.MoveFixtures(_selected, 0, step); return true;
        }
        return false;
    }

    private void SelectAll()
    {
        if (_state is null) return;
        _selected.Clear();
        foreach (var f in _state.Fixtures) _selected.Add(f.Id);
        SelectionChanged();
    }
}
