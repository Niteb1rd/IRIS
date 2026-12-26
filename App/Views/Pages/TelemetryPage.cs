
using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Shapes;
using System.Windows.Threading;
using Iris.Core.Config;
using Iris.Core.Telemetry;

namespace Iris.App.Views.Pages;

internal sealed class TelemetryPage : IIoPage
{
    public const string PageId = "telemetry";

    private static readonly string[] IconParts =
    {
        "M 4.6 18.5 A 9 9 0 1 1 19.4 18.5",
        "M 12 13.5 L 16.2 8.8",
        "M 13.4 13.5 A 1.4 1.4 0 1 1 10.6 13.5 A 1.4 1.4 0 1 1 13.4 13.5 Z",
        "M 12 4.4 V 6.2 M 5.6 8.3 L 7 9.4",
    };

    private static readonly TimeSpan ReadEvery = TimeSpan.FromMilliseconds(500);

    private readonly IoPageKit _kit;
    private readonly Dictionary<TelemetryValue, TextBlock> _readings = new();
    private ScrollViewer? _scroll;
    private DispatcherTimer? _timer;

    public TelemetryPage(IoPageKit kit) => _kit = kit;

    public string Id => PageId;

    public string Label => "TELEMETRY";

    public IReadOnlyList<string> Icon => IconParts;

    public bool IsAvailable(AppSettings settings) => settings.TelemetryEnabled;

    public FrameworkElement Build()
    {
        var font = _kit.Font;
        var view = _kit.Host.TelemetryView;
        var left = new StackPanel();
        var right = new StackPanel();
        left.Children.Add(_kit.Box("Values", font, ValueRows(view, font)));
        right.Children.Add(_kit.Box("On Screen", font, ScreenRows(view, font)));
        right.Children.Add(_kit.Box("Look", font, LookRows(view, font)));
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
        if (_timer is null)
        {
            _timer = new DispatcherTimer { Interval = ReadEvery };
            _timer.Tick += (_, _) => ReadValues();
        }
        _timer.Start();
    }

    public void Hidden() => _timer?.Stop();

    private void Change(Func<TelemetryView, TelemetryView> change)
    {
        if (_kit.Host.ChangeTelemetryView(change))
            Rebuild();
    }

    private IEnumerable<UIElement> ValueRows(TelemetryView view, double font)
    {
        _readings.Clear();
        TelemetrySection? section = null;
        foreach (var info in TelemetryValues.All)
        {
            if (info.Section != section)
            {
                yield return Heading(info.Section.ToString().ToUpperInvariant(), first: section is null, font);
                section = info.Section;
            }
            var reading = _kit.Text(string.Empty, font * 0.9, regular: true);
            reading.MaxWidth = font * 16 / _kit.Scale;
            _readings[info.Value] = reading;
            var value = info.Value;
            yield return _kit.Switch(info.PageName, view.IsShown(value), 0, true, font, on => Change(v => v.WithShown(value, on)), reading);
        }
        ReadValues();
    }

    private UIElement Heading(string text, bool first, double font)
    {
        var row = new DockPanel { Margin = new Thickness(0, first ? 0 : font * 0.45 / _kit.Scale, 0, 0) };
        var label = _kit.Text(text, font * 0.75, GlassParts.SecondaryBrush);
        label.Margin = new Thickness(0, 0, font * 0.6 / _kit.Scale, 0);
        row.Children.Add(label);
        row.Children.Add(new Rectangle { Height = Math.Max(1, _kit.Look), Fill = GlassParts.TextBrush, Opacity = 0.18, VerticalAlignment = VerticalAlignment.Center });
        return row;
    }

    private void ReadValues()
    {
        var frame = _kit.Host.Telemetry;
        var amber = _kit.Host.TelemetryView.AmberWarnings;
        foreach (var (value, block) in _readings)
        {
            var reading = TelemetryValues.Read(value, frame);
            var text = TelemetryValues.PageText(value, reading);
            if (block is not CutTextBlock { FullText: var shown } || shown != text)
                block.Text = text;
            block.Foreground = reading.Bad && amber ? GlassParts.WarningBrush : GlassParts.OrgTextBrush;
        }
    }

    private IEnumerable<UIElement> ScreenRows(TelemetryView view, double font)
    {
        yield return new TelemetryMap(view, _kit.Host.Settings, _kit.Opened.UiAccentColor, _kit.Host.Telemetry, _kit.BoundsWidth, _kit.BoundsHeight);
        var row = new DockPanel();
        var arrange = _kit.AccentButton("ARRANGE ON SCREEN", font, _kit.StartArranging);
        arrange.Margin = new Thickness(0, 0, font * 0.9 / _kit.Scale, 0);
        row.Children.Add(arrange);
        var hint = _kit.Hint("Opens the game view: drag each value to where you want it.", font);
        hint.VerticalAlignment = VerticalAlignment.Center;
        row.Children.Add(hint);
        yield return row;
    }

    private IEnumerable<UIElement> LookRows(TelemetryView view, double font)
    {
        yield return _kit.Stepper("Text Size", view.TextSizePercent, TelemetryView.TextSizePercentMin, TelemetryView.TextSizePercentMax, TelemetryView.TextSizePercentStep, "%", font,
            size => Change(v => v with { TextSizePercent = size }));
        yield return _kit.Choice("Background", new[] { ("GLASS", TelemetryBackground.Glass), ("NONE", TelemetryBackground.None) }, view.Background, font,
            background => Change(v => v with { Background = background }));
        yield return _kit.Switch("Amber Warnings", view.AmberWarnings, 0, true, font, on => Change(v => v with { AmberWarnings = on }));
        yield return _kit.Hint(
            $"A value turns amber when it is bad: packet loss above 0 %, server FPS below {TelemetryValues.BadServerFps}, CrimeStat above 0, shields or health below {TelemetryValues.BadPercent} %.", font);
    }
}
