
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using Iris.Core.Config;
using Iris.Core.Overlay;

namespace Iris.App.Views;

public sealed partial class InteractiveWindow
{
    private static readonly string CooldownError = $"Only {SoundConfig.CooldownSecondsMin}-{SoundConfig.CooldownSecondsMax} is accepted.";

    private ScrollViewer? _soundScroll;
    private string _soundAddError = string.Empty;
    private readonly Dictionary<string, string> _nameErrors = new(StringComparer.Ordinal);

    public bool IsShowingDialog { get; private set; }

    private FrameworkElement MakeSoundPage()
    {
        var place = DossierPx();
        var font = FontPx;
        var gap = font * 0.8 / Scale;
        var content = new DockPanel { LastChildFill = true };
        var header = PageHeader("SOUND", font);
        header.Margin = new Thickness(0, 0, 0, gap);
        DockPanel.SetDock(header, Dock.Top);
        content.Children.Add(header);

        var config = _host.SoundSettings;
        var left = new StackPanel();
        var right = new StackPanel();
        left.Children.Add(SettingsBox("Sound Volume", font, VolumeRows(font)));
        left.Children.Add(Aligned(SettingsBox("Name Brackets", font, NameRuleRows(config, font))));
        left.Children.Add(Aligned(SettingsBox("Mining Signal", font, MiningRuleRows(config, font))));
        right.Children.Add(SettingsBox("Sounds", font, BuiltInRows(config, font)));
        right.Children.Add(Aligned(SettingsBox("Your Sounds", font, UserSoundRows(config, font))));

        var pad = PanelLook.FramePadPx * PanelLook.Scale(_bounds.Height);
        var inner = place.Width - 2 * pad - font;
        var columns = new Grid();
        if (inner >= 2 * font * SettingsColumnLines + gap * Scale)
        {
            columns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            columns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(gap) });
            columns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            Grid.SetColumn(right, 2);
            columns.Children.Add(left);
            columns.Children.Add(right);
        }
        else
        {
            var one = new StackPanel();
            one.Children.Add(left);
            one.Children.Add(right);
            columns.Children.Add(one);
        }

        var scroll = new ScrollViewer
        {
            Content = columns,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            PanningMode = PanningMode.VerticalOnly,
            Padding = new Thickness(0, 0, font * 0.5 / Scale, 0),
        };
        _soundScroll = scroll;
        content.Children.Add(scroll);
        return PageFrame(content, place);
    }

    private void ChangeSound(Func<SoundConfig, SoundConfig> change)
    {
        _soundAddError = string.Empty;
        if (_host.ChangeSoundSettings(change))
            RebuildSoundPage();
    }

    private void RebuildSoundPage()
    {
        if (_page != IoPage.Sound || _pageFrame is null)
            return;
        var offset = _soundScroll?.VerticalOffset ?? 0;
        _dossierHost.Children.Remove(_pageFrame);
        _pageFrame = MakeSoundPage();
        _dossierHost.Children.Add(_pageFrame);
        _soundScroll?.ScrollToVerticalOffset(offset);
    }


    private IEnumerable<UIElement> VolumeRows(double font)
    {
        var global = Stepper("Global", _host.Settings.SoundVolumePercent, AppSettings.SoundVolumePercentMin, AppSettings.SoundVolumePercentMax,
            AppSettings.SoundVolumePercentStep, "%", font, value =>
            {
                if (_host.ChangeSettings(s => s with { SoundVolumePercent = value }))
                    RebuildSoundPage();
            });
        yield return WithPreview(global, font, _host.PreviewMasterVolume, "Preview the Interactive Overlay's opening sound");
    }

    private IEnumerable<UIElement> NameRuleRows(SoundConfig config, double font)
    {
        yield return CooldownRow(config.NameCooldownSeconds, font, value => s => s with { NameCooldownSeconds = value });
        foreach (var rule in config.NameRules)
        {
            yield return Columns("NameRule",
                Picker(rule.Kind.ToString(), font, () => KindChoices(config, rule)),
                Picker(rule.Color.ToString(), font, () => ColourChoices(config, rule)),
                SoundPicker(config, rule.Sound, font, sound => ChangeSound(s => s with
                {
                    NameRules = s.NameRules.Select(r => r == rule ? r with { Sound = sound } : r).ToArray(),
                })),
                PreviewButton(font, () => _host.PreviewSound(rule.Sound), "Preview the sound"),
                RemoveButton(font, "Remove the rule", () => ChangeSound(s => s with { NameRules = s.NameRules.Where(r => r != rule).ToArray() })));
        }
        var free = FreeColours(config).FirstOrDefault(f => f.Colours.Count > 0);
        var add = GlassButton("ADD RULE", font, free.Colours is { Count: > 0 }
            ? () => ChangeSound(s => s with { NameRules = [.. s.NameRules, new NameSoundRule(free.Kind, free.Colours[0], UiSounds.NameOf(AlertSound.Blip))] })
            : null);
        add.HorizontalAlignment = HorizontalAlignment.Left;
        add.ToolTip = free.Colours is { Count: > 0 } ? "Add a sound for a bracket colour" : "Every colour of your lists has a rule";
        yield return add;
    }

    private IEnumerable<UIElement> MiningRuleRows(SoundConfig config, double font)
    {
        yield return CooldownRow(config.MiningCooldownSeconds, font, value => s => s with { MiningCooldownSeconds = value });
        var ores = _host.MiningOres();
        foreach (var rule in config.MiningRules)
        {
            yield return Columns("MiningRule",
                Picker(rule.Ore, font, () => ores
                .Where(o => string.Equals(o, rule.Ore, StringComparison.OrdinalIgnoreCase) || !config.MiningRules.Any(r => string.Equals(r.Ore, o, StringComparison.OrdinalIgnoreCase)))
                .Select(o => new ColourMenus.Choice(o, null, string.Equals(o, rule.Ore, StringComparison.OrdinalIgnoreCase),
                    () => ChangeSound(s => s with { MiningRules = s.MiningRules.Select(r => r == rule ? r with { Ore = o } : r).ToArray() })))),
                SoundPicker(config, rule.Sound, font, sound => ChangeSound(s => s with
                {
                    MiningRules = s.MiningRules.Select(r => r == rule ? r with { Sound = sound } : r).ToArray(),
                })),
                PreviewButton(font, () => _host.PreviewSound(rule.Sound), "Preview the sound"),
                RemoveButton(font, "Remove the rule", () => ChangeSound(s => s with { MiningRules = s.MiningRules.Where(r => r != rule).ToArray() })));
        }
        var ore = ores.FirstOrDefault(o => !config.MiningRules.Any(r => string.Equals(r.Ore, o, StringComparison.OrdinalIgnoreCase)));
        var add = GlassButton("ADD RULE", font, ore is not null
            ? () => ChangeSound(s => s with { MiningRules = [.. s.MiningRules, new MiningSoundRule(ore, UiSounds.NameOf(AlertSound.Blip))] })
            : null);
        add.HorizontalAlignment = HorizontalAlignment.Left;
        yield return add;
    }

    private IEnumerable<UIElement> BuiltInRows(SoundConfig config, double font)
    {
        foreach (var sound in BuiltInByName())
        {
            var name = UiSounds.NameOf(sound);
            var volume = Stepper(name, config.VolumeOf(sound), 0, 100, SoundConfig.VolumePercentStep, "%", font,
                value => ChangeSound(s => s.WithVolume(sound, value)));
            yield return WithPreview(volume, font, () => _host.PreviewSound(name), "Preview " + name);
        }
    }

    private IEnumerable<UIElement> UserSoundRows(SoundConfig config, double font)
    {
        foreach (var user in config.UserSounds)
        {
            var block = new StackPanel();
            var refused = _nameErrors.TryGetValue(user.File, out var typed) ? typed : null;
            var error = Hint(string.Empty, font);
            error.Foreground = GlassParts.WarningBrush;
            error.Visibility = Visibility.Collapsed;
            var volume = StepperControls(user.VolumePercent, 0, 100, SoundConfig.VolumePercentStep, "%", font,
                value => ChangeSound(s => s with { UserSounds = s.UserSounds.Select(u => u == user ? u with { VolumePercent = value } : u).ToArray() }));
            volume.Margin = new Thickness(0, 0, font * 0.3 / Scale, 0);
            var name = NameBox(config, user, refused, font, error);
            name.Margin = new Thickness(0, 0, font * 0.5 / Scale, 0);
            name.ToolTip = $"Sound name (letters and digits); file {user.File}";
            block.Children.Add(Columns("UserSound",
                name,
                volume,
                PreviewButton(font, () => _host.PreviewSound(user.Name), "Preview " + user.Name),
                RemoveButton(font, "Remove " + user.Name, () =>
                {
                    _soundAddError = string.Empty;
                    _nameErrors.Remove(user.File);
                    if (_host.RemoveUserSound(user))
                        RebuildSoundPage();
                })));
            block.Children.Add(error);
            if (refused is not null)
            {
                error.Text = config.NameProblem(refused, user) ?? string.Empty;
                error.Visibility = error.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            }
            yield return block;
        }
        if (_soundAddError.Length > 0)
        {
            var problem = Hint(_soundAddError, font);
            problem.Foreground = GlassParts.WarningBrush;
            yield return problem;
        }
        var add = GlassButton("+ SOUND", font, AddSoundFile);
        add.HorizontalAlignment = HorizontalAlignment.Left;
        add.ToolTip = "Add a WAV file of up to 5 seconds";
        yield return add;
    }


    private UIElement CooldownRow(int seconds, double font, Func<int, Func<SoundConfig, SoundConfig>> change)
    {
        var error = Hint(CooldownError, font);
        error.Foreground = GlassParts.WarningBrush;
        error.Visibility = Visibility.Collapsed;
        var box = NumberBox(seconds, SoundConfig.CooldownSecondsMin, SoundConfig.CooldownSecondsMax, font, error,
            $"After a rule plays, it stays silent this many seconds ({SoundConfig.CooldownSecondsMin}-{SoundConfig.CooldownSecondsMax})",
            value => _host.ChangeSoundSettings(change(value)));
        var controls = new StackPanel { Orientation = Orientation.Horizontal };
        controls.Children.Add(box);
        var unit = Text("Seconds", font * 0.85, GlassParts.SecondaryBrush, regular: true);
        unit.VerticalAlignment = VerticalAlignment.Center;
        unit.Margin = new Thickness(font * 0.4 / Scale, 0, 0, 0);
        controls.Children.Add(unit);
        var row = new StackPanel();
        row.Children.Add(Labelled("Sound Notification Cooldown", controls, font));
        row.Children.Add(error);
        return row;
    }

    private TextBox NameBox(SoundConfig config, UserSound user, string? refused, double font, TextBlock error)
    {
        var box = new TextBox
        {
            Text = refused ?? user.Name,
            MaxLength = SoundConfig.NameMaxLength,
            Width = font * 9 / Scale,
            Background = GlassParts.PillBrush,
            Foreground = GlassParts.TextBrush,
            CaretBrush = GlassParts.TextBrush,
            BorderBrush = GlassParts.SecondaryBrush,
            BorderThickness = new Thickness(Math.Max(1, PanelLook.SelectedRingPx * Look)),
            FontFamily = OverlayFonts.Bold.FontFamily,
            FontWeight = FontWeights.Bold,
            FontSize = Math.Max(1, font * 0.85 / Scale),
            Padding = new Thickness(font * 0.3 / Scale, font * 0.25 / Scale, font * 0.3 / Scale, font * 0.25 / Scale),
            VerticalAlignment = VerticalAlignment.Center,
            ToolTip = "Sound name (letters and digits)",
        };
        InputMethod.SetIsInputMethodEnabled(box, false);
        box.PreviewTextInput += (_, e) => e.Handled = !e.Text.All(char.IsAsciiLetterOrDigit);
        void Commit()
        {
            var name = box.Text.Trim();
            if (string.Equals(name, user.Name, StringComparison.Ordinal))
            {
                _nameErrors.Remove(user.File);
                error.Visibility = Visibility.Collapsed;
                return;
            }
            if (config.NameProblem(name, user) is { } problem)
            {
                _nameErrors[user.File] = name;
                error.Text = problem;
                error.Visibility = Visibility.Visible;
                return;
            }
            _nameErrors.Remove(user.File);
            if (_host.ChangeSoundSettings(s => s.FindUserSound(user.Name) is { } found ? s.Rename(found, name) : s))
                Dispatcher.BeginInvoke(new Action(RebuildSoundPage), System.Windows.Threading.DispatcherPriority.Background);
        }
        box.LostKeyboardFocus += (_, _) => Commit();
        box.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter)
                return;
            e.Handled = true;
            Commit();
        };
        return box;
    }

    private static Grid Columns(string group, params FrameworkElement[] cells)
    {
        var grid = new Grid();
        for (var c = 0; c < cells.Length; c++)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto, SharedSizeGroup = group + c.ToString(System.Globalization.CultureInfo.InvariantCulture) });
            cells[c].HorizontalAlignment = HorizontalAlignment.Left;
            cells[c].VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(cells[c], c);
            grid.Children.Add(cells[c]);
        }
        return grid;
    }

    private static Border Aligned(Border box)
    {
        Grid.SetIsSharedSizeScope(box, true);
        return box;
    }

    private Border Picker(string current, double font, Func<IEnumerable<ColourMenus.Choice>> choices)
    {
        Border? button = null;
        button = GlassButton(current + "  ▾", font, () =>
        {
            var menu = ColourMenus.Choices(choices(), "No other choice");
            menu.PlacementTarget = button;
            menu.Placement = PlacementMode.MousePoint;
            ShowMenu(menu);
        });
        button.Margin = new Thickness(0, 0, font * 0.3 / Scale, 0);
        return button;
    }

    private Border SoundPicker(SoundConfig config, string current, double font, Action<string> set) =>
        Picker(current, font, () =>
        {
            ColourMenus.Choice Of(string name) => new(name, null, string.Equals(name, current, StringComparison.OrdinalIgnoreCase), () => set(name));
            var users = config.UserSounds.Select(u => u.Name).OrderBy(n => n, StringComparer.OrdinalIgnoreCase).Select(Of).ToList();
            var builtIn = BuiltInByName().Select(s => Of(UiSounds.NameOf(s)));
            return users.Count == 0 ? builtIn : users.Append(ColourMenus.Choice.Line).Concat(builtIn);
        });

    private static IEnumerable<AlertSound> BuiltInByName() =>
        Enum.GetValues<AlertSound>().OrderBy(UiSounds.NameOf, StringComparer.OrdinalIgnoreCase);

    private IEnumerable<ColourMenus.Choice> KindChoices(SoundConfig config, NameSoundRule rule)
    {
        foreach (var (kind, colours) in FreeColours(config, rule))
        {
            if (kind != rule.Kind && colours.Count == 0)
                continue;
            if (kind == rule.Kind)
            {
                yield return new ColourMenus.Choice(kind.ToString(), null, true, () => { });
                continue;
            }
            yield return new ColourMenus.Choice(kind.ToString(), null, false, () => ChangeSound(s => s with
            {
                NameRules = s.NameRules.Select(r => r == rule ? r with { Kind = kind, Color = colours[0] } : r).ToArray(),
            }));
        }
    }

    private IEnumerable<ColourMenus.Choice> ColourChoices(SoundConfig config, NameSoundRule rule)
    {
        var free = FreeColours(config, rule).First(f => f.Kind == rule.Kind).Colours;
        foreach (var colour in free.Append(rule.Color).Distinct())
        {
            yield return new ColourMenus.Choice(colour.ToString(), colour, colour == rule.Color, () => ChangeSound(s => s with
            {
                NameRules = s.NameRules.Select(r => r == rule ? r with { Color = colour } : r).ToArray(),
            }));
        }
    }

    private IEnumerable<(SoundRuleKind Kind, IReadOnlyList<OverlayColor> Colours)> FreeColours(SoundConfig config, NameSoundRule? except = null)
    {
        var list = _host.Config;
        var used = config.NameRules.Where(r => r != except).ToList();
        IEnumerable<OverlayColor> Of(SoundRuleKind kind) => kind switch
        {
            SoundRuleKind.Player => list.Players.Select(p => p.Color),
            SoundRuleKind.Org => list.Orgs.Select(o => o.Color),
            _ => list.OrgRules.Select(r => r.Color),
        };
        foreach (var kind in Enum.GetValues<SoundRuleKind>())
        {
            var colours = Of(kind).Distinct().Where(c => !used.Any(r => r.Kind == kind && r.Color == c)).OrderBy(c => c).ToList();
            yield return (kind, colours);
        }
    }

    private UIElement WithPreview(UIElement row, double font, Action play, string tip)
    {
        var panel = new DockPanel { LastChildFill = true };
        var preview = PreviewButton(font, play, tip);
        DockPanel.SetDock(preview, Dock.Right);
        panel.Children.Add(preview);
        panel.Children.Add(row);
        return panel;
    }

    private Border PreviewButton(double font, Action play, string tip)
    {
        var button = GlassButton("▶", font, play);
        button.ToolTip = tip;
        button.Margin = new Thickness(font * 0.3 / Scale, 0, 0, 0);
        return button;
    }

    private Border RemoveButton(double font, string tip, Action remove)
    {
        var button = GlassParts.CloseButton(font * 1.5 / Scale, tip, remove);
        button.Margin = new Thickness(font * 0.3 / Scale, 0, 0, 0);
        button.VerticalAlignment = VerticalAlignment.Center;
        return button;
    }

    private void AddSoundFile()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Add a sound (WAV, up to 5 seconds)",
            Filter = "WAV sound (*.wav)|*.wav",
            CheckFileExists = true,
            Multiselect = false,
        };
        bool? chosen;
        IsShowingDialog = true;
        try
        {
            chosen = dialog.ShowDialog(this);
        }
        finally
        {
            IsShowingDialog = false;
        }
        Activate();
        if (chosen != true)
            return;
        _soundAddError = _host.AddUserSound(dialog.FileName) ?? string.Empty;
        RebuildSoundPage();
    }
}
