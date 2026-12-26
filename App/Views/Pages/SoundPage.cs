
using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Iris.Core.Config;
using Iris.Core.Overlay;

namespace Iris.App.Views.Pages;

internal sealed class SoundPage : IIoPage
{
    public const string PageId = "sound";

    private static readonly string[] IconParts = { "M 3.5 9.5 H 7 L 12 5 V 19 L 7 14.5 H 3.5 Z", "M 15.5 9 A 4 4 0 0 1 15.5 15", "M 18 6.5 A 7.5 7.5 0 0 1 18 17.5" };

    private static readonly string CooldownError = $"Only {SoundConfig.CooldownSecondsMin}-{SoundConfig.CooldownSecondsMax} is accepted.";
    private static readonly string QualityError = $"Only a number from {SoundConfig.QualityMin} to {SoundConfig.QualityMax} that no other rule has is accepted.";

    private readonly IoPageKit _kit;
    private ScrollViewer? _scroll;
    private string _soundAddError = string.Empty;
    private readonly Dictionary<string, string> _nameErrors = new(StringComparer.Ordinal);

    public SoundPage(IoPageKit kit) => _kit = kit;

    public string Id => PageId;

    public string Label => "SOUND";

    public IReadOnlyList<string> Icon => IconParts;

    public bool IsAvailable(AppSettings settings) => true;

    public FrameworkElement Build()
    {
        var font = _kit.Font;
        var config = _kit.Host.SoundSettings;
        var left = new StackPanel();
        var right = new StackPanel();
        left.Children.Add(_kit.Box("Sound Volume", font, VolumeRows(font)));
        left.Children.Add(IoPageKit.Aligned(_kit.Box("Name Brackets", font, NameRuleRows(config, font))));
        left.Children.Add(IoPageKit.Aligned(_kit.Box("Mining Signal", font, MiningRuleRows(config, font))));
        right.Children.Add(_kit.Box("Sounds", font, BuiltInRows(config, font)));
        right.Children.Add(IoPageKit.Aligned(_kit.Box("Your Sounds", font, UserSoundRows(config, font))));

        var page = _kit.Page(Label, _kit.TwoColumns(left, right), out var scroll);
        _scroll = scroll;
        return page;
    }

    public void Rebuild()
    {
        var offset = _scroll?.VerticalOffset ?? 0;
        if (_kit.Rebuild(this))
            _scroll?.ScrollToVerticalOffset(offset);
    }

    public void Shown()
    {
    }

    public void Hidden()
    {
    }

    private void ChangeSound(Func<SoundConfig, SoundConfig> change)
    {
        _soundAddError = string.Empty;
        if (_kit.Host.ChangeSoundSettings(change))
            Rebuild();
    }

    private IEnumerable<UIElement> VolumeRows(double font)
    {
        var global = _kit.Stepper("Global", _kit.Host.Settings.SoundVolumePercent, AppSettings.SoundVolumePercentMin, AppSettings.SoundVolumePercentMax,
            AppSettings.SoundVolumePercentStep, "%", font, value =>
            {
                if (_kit.Host.ChangeSettings(s => s with { SoundVolumePercent = value }))
                    Rebuild();
            });
        yield return WithPreview(global, font, _kit.Host.PreviewMasterVolume, "Preview the Interactive Overlay's opening sound");
    }

    private IEnumerable<UIElement> NameRuleRows(SoundConfig config, double font)
    {
        yield return CooldownRow(config.NameCooldownSeconds, font, value => s => s with { NameCooldownSeconds = value });
        foreach (var rule in config.NameRules)
        {
            yield return IoPageKit.Columns("NameRule",
                _kit.Picker(rule.Kind.ToString(), font, () => KindChoices(config, rule)),
                _kit.Picker(rule.Color.ToString(), font, () => ColourChoices(config, rule)),
                SoundPicker(config, rule.Sound, font, sound => ChangeSound(s => s with
                {
                    NameRules = s.NameRules.Select(r => r == rule ? r with { Sound = sound } : r).ToArray(),
                })),
                PreviewButton(font, () => _kit.Host.PreviewSound(rule.Sound), "Preview the sound"),
                _kit.RemoveButton(font, "Remove the rule", () => ChangeSound(s => s with { NameRules = s.NameRules.Where(r => r != rule).ToArray() })));
        }
        var free = FreeColours(config).FirstOrDefault(f => f.Colours.Count > 0);
        var add = _kit.GlassButton("ADD RULE", font, free.Colours is { Count: > 0 }
            ? () => ChangeSound(s => s with { NameRules = [.. s.NameRules, new NameSoundRule(free.Kind, free.Colours[0], UiSounds.NameOf(AlertSound.Blip))] })
            : null);
        add.HorizontalAlignment = HorizontalAlignment.Left;
        add.ToolTip = free.Colours is { Count: > 0 } ? "Add a sound for a bracket colour" : "Every colour of your lists has a rule";
        yield return add;
    }

    private IEnumerable<UIElement> MiningRuleRows(SoundConfig config, double font)
    {
        yield return CooldownRow(config.MiningCooldownSeconds, font, value => s => s with { MiningCooldownSeconds = value });
        var ores = _kit.Host.MiningOres();
        foreach (var rule in config.MiningRules)
        {
            yield return MiningRuleRow(config, rule, ores, font, out var error);
            if (error is not null)
                yield return error;
        }
        var add = _kit.GlassButton("ADD RULE", font, config.FreeQuality() is not null
            ? () => ChangeSound(s => s.FreeQuality() is { } free
                ? s with { MiningRules = [.. s.MiningRules, MiningSoundRule.Quality(free, UiSounds.NameOf(AlertSound.Blip))] }
                : s)
            : null);
        add.HorizontalAlignment = HorizontalAlignment.Left;
        add.ToolTip = "Add a sound for a scan quality or an ore";
        yield return add;
    }

    private Grid MiningRuleRow(SoundConfig config, MiningSoundRule rule, IReadOnlyList<string> ores, double font, out TextBlock? error)
    {
        var saved = rule;
        void Change(Func<MiningSoundRule, MiningSoundRule> change) =>
            ChangeSound(s => s with { MiningRules = s.MiningRules.Select(r => r == saved ? change(r) : r).ToArray() });

        error = null;
        FrameworkElement number = new Border();
        if (rule.QualityAtLeast is { } atLeast)
        {
            var note = _kit.Hint(QualityError, font);
            note.Foreground = GlassParts.WarningBrush;
            note.Visibility = Visibility.Collapsed;
            error = note;
            var began = atLeast;
            bool Type(int? typed)
            {
                var now = saved.QualityAtLeast ?? atLeast;
                var number = _kit.Host.SoundSettings.QualityWhileTyped(typed, now, began);
                if (typed is not null && typed != number)
                    note.Visibility = Visibility.Visible;
                if (number == now)
                    return true;
                var before = saved;
                var after = saved with { QualityAtLeast = number };
                if (!_kit.Host.ChangeSoundSettings(s => s with { MiningRules = s.MiningRules.Select(r => r == before ? after : r).ToArray() }))
                    return false;
                saved = after;
                return true;
            }

            var box = _kit.NumberBox(atLeast, SoundConfig.QualityMin, SoundConfig.QualityMax, font, note,
                $"The sound plays when the highest quality of a scan is at least this ({SoundConfig.QualityMin}-{SoundConfig.QualityMax})",
                value => Type(value), () => Type(null));
            box.GotKeyboardFocus += (_, _) => began = saved.QualityAtLeast ?? began;
            var sign = _kit.Text(">=", font * 0.85, GlassParts.SecondaryBrush);
            sign.VerticalAlignment = VerticalAlignment.Center;
            sign.Margin = new Thickness(0, 0, font * 0.3 / _kit.Scale, 0);
            var cell = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, font * 0.3 / _kit.Scale, 0) };
            cell.Children.Add(sign);
            cell.Children.Add(box);
            number = cell;
        }

        return IoPageKit.Columns("MiningRule",
            _kit.Picker(rule.IsQuality ? SoundConfig.QualityChoice : rule.Ore, font, () => MiningChoices(rule, ores, Change)),
            number,
            SoundPicker(config, rule.Sound, font, sound => Change(r => r with { Sound = sound })),
            PreviewButton(font, () => _kit.Host.PreviewSound(saved.Sound), "Preview the sound"),
            _kit.RemoveButton(font, "Remove the rule", () => ChangeSound(s => s with { MiningRules = s.MiningRules.Where(r => r != saved).ToArray() })));
    }

    private IEnumerable<ColourMenus.Choice> MiningChoices(MiningSoundRule rule, IReadOnlyList<string> ores, Action<Func<MiningSoundRule, MiningSoundRule>> change)
    {
        var config = _kit.Host.SoundSettings;
        if (rule.IsQuality)
            yield return new ColourMenus.Choice(SoundConfig.QualityChoice, null, true, () => { });
        else if (config.FreeQuality() is { } free)
            yield return new ColourMenus.Choice(SoundConfig.QualityChoice, null, false, () => change(r => MiningSoundRule.Quality(free, r.Sound)));
        var first = true;
        foreach (var ore in ores)
        {
            var own = !rule.IsQuality && string.Equals(ore, rule.Ore, StringComparison.OrdinalIgnoreCase);
            if (!own && config.MiningRules.Any(r => !r.IsQuality && string.Equals(r.Ore, ore, StringComparison.OrdinalIgnoreCase)))
                continue;
            if (first)
                yield return ColourMenus.Choice.Line;
            first = false;
            yield return new ColourMenus.Choice(ore, null, own, () => change(r => new MiningSoundRule(ore, r.Sound)));
        }
    }

    private IEnumerable<UIElement> BuiltInRows(SoundConfig config, double font)
    {
        foreach (var sound in BuiltInByName())
        {
            var name = UiSounds.NameOf(sound);
            var volume = _kit.Stepper(name, config.VolumeOf(sound), 0, 100, SoundConfig.VolumePercentStep, "%", font,
                value => ChangeSound(s => s.WithVolume(sound, value)));
            yield return WithPreview(volume, font, () => _kit.Host.PreviewSound(name), "Preview " + name);
        }
    }

    private IEnumerable<UIElement> UserSoundRows(SoundConfig config, double font)
    {
        foreach (var user in config.UserSounds)
        {
            var block = new StackPanel();
            var refused = _nameErrors.TryGetValue(user.File, out var typed) ? typed : null;
            var error = _kit.Hint(string.Empty, font);
            error.Foreground = GlassParts.WarningBrush;
            error.Visibility = Visibility.Collapsed;
            var volume = _kit.StepperControls(user.VolumePercent, 0, 100, SoundConfig.VolumePercentStep, "%", font,
                value => ChangeSound(s => s with { UserSounds = s.UserSounds.Select(u => u == user ? u with { VolumePercent = value } : u).ToArray() }));
            volume.Margin = new Thickness(0, 0, font * 0.3 / _kit.Scale, 0);
            var name = NameBox(config, user, refused, font, error);
            name.Margin = new Thickness(0, 0, font * 0.5 / _kit.Scale, 0);
            name.ToolTip = $"Sound name (letters and digits); file {user.File}";
            block.Children.Add(IoPageKit.Columns("UserSound",
                name,
                volume,
                PreviewButton(font, () => _kit.Host.PreviewSound(user.Name), "Preview " + user.Name),
                _kit.RemoveButton(font, "Remove " + user.Name, () =>
                {
                    _soundAddError = string.Empty;
                    _nameErrors.Remove(user.File);
                    if (_kit.Host.RemoveUserSound(user))
                        Rebuild();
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
            var problem = _kit.Hint(_soundAddError, font);
            problem.Foreground = GlassParts.WarningBrush;
            yield return problem;
        }
        var add = _kit.GlassButton("+ SOUND", font, AddSoundFile);
        add.HorizontalAlignment = HorizontalAlignment.Left;
        add.ToolTip = "Add a WAV file of up to 5 seconds";
        yield return add;
    }

    private UIElement CooldownRow(int seconds, double font, Func<int, Func<SoundConfig, SoundConfig>> change)
    {
        var error = _kit.Hint(CooldownError, font);
        error.Foreground = GlassParts.WarningBrush;
        error.Visibility = Visibility.Collapsed;
        var box = _kit.NumberBox(seconds, SoundConfig.CooldownSecondsMin, SoundConfig.CooldownSecondsMax, font, error,
            $"After a rule plays, it stays silent this many seconds ({SoundConfig.CooldownSecondsMin}-{SoundConfig.CooldownSecondsMax})",
            value => _kit.Host.ChangeSoundSettings(change(value)));
        var controls = new StackPanel { Orientation = Orientation.Horizontal };
        controls.Children.Add(box);
        var unit = _kit.Text("Seconds", font * 0.85, GlassParts.SecondaryBrush, regular: true);
        unit.VerticalAlignment = VerticalAlignment.Center;
        unit.Margin = new Thickness(font * 0.4 / _kit.Scale, 0, 0, 0);
        controls.Children.Add(unit);
        var row = new StackPanel();
        row.Children.Add(_kit.Labelled("Sound Notification Cooldown", controls, font));
        row.Children.Add(error);
        return row;
    }

    private TextBox NameBox(SoundConfig config, UserSound user, string? refused, double font, TextBlock error)
    {
        var box = new TextBox
        {
            Text = refused ?? user.Name,
            MaxLength = SoundConfig.NameMaxLength,
            Width = font * 9 / _kit.Scale,
            Background = GlassParts.PillBrush,
            Foreground = GlassParts.TextBrush,
            CaretBrush = GlassParts.TextBrush,
            BorderBrush = GlassParts.SecondaryBrush,
            BorderThickness = new Thickness(Math.Max(1, PanelLook.SelectedRingPx * _kit.Look)),
            FontFamily = OverlayFonts.Bold.FontFamily,
            FontWeight = FontWeights.Bold,
            FontSize = Math.Max(1, font * 0.85 / _kit.Scale),
            Padding = new Thickness(font * 0.3 / _kit.Scale, font * 0.25 / _kit.Scale, font * 0.3 / _kit.Scale, font * 0.25 / _kit.Scale),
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
            if (_kit.Host.ChangeSoundSettings(s => s.FindUserSound(user.Name) is { } found ? s.Rename(found, name) : s))
                _kit.RunLater(Rebuild);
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

    private Border SoundPicker(SoundConfig config, string current, double font, Action<string> set) =>
        _kit.Picker(current, font, () =>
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
        var list = _kit.Host.Config;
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
        var button = _kit.GlassButton("▶", font, play);
        button.ToolTip = tip;
        button.Margin = new Thickness(font * 0.3 / _kit.Scale, 0, 0, 0);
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
        if (_kit.ShowDialog(dialog) != true)
            return;
        _soundAddError = _kit.Host.AddUserSound(dialog.FileName) ?? string.Empty;
        Rebuild();
    }
}
