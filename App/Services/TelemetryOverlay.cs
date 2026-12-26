using System;
using System.Collections.Generic;
using System.Windows.Threading;
using Iris.App.Views;
using Iris.Core.Config;
using Iris.Core.Overlay;
using Iris.Core.Telemetry;

namespace Iris.App.Services;

internal sealed class TelemetryOverlay : IDisposable
{
    private const int ChecksASecond = 4;

    private readonly Func<TelemetrySnapshot?> _latest;
    private readonly Action<string> _warn;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(1000.0 / ChecksASecond) };
    private readonly List<(DrawnWindow Window, Picture? Shown)> _windows = new();
    private TelemetryView _view = TelemetryView.Defaults;
    private PixelRect _bounds;
    private AccentColor _accent;
    private bool _visibleInCapture;
    private bool _active;
    private bool _failed;
    private bool _disposed;

    private sealed record Picture(TelemetryGroup Group, string Readings, PixelRect Bounds, TelemetryView Look, AccentColor Accent);

    public TelemetryOverlay(Func<TelemetrySnapshot?> latest, Action<string> warn, bool visibleInCapture)
    {
        _latest = latest;
        _warn = warn;
        _visibleInCapture = visibleInCapture;
        _timer.Tick += OnTick;
    }

    public void Show(PixelRect bounds, TelemetryView view, AccentColor accent)
    {
        if (_disposed || _failed)
            return;
        var moved = bounds != _bounds;
        (_bounds, _view, _accent) = (bounds, view, accent);
        _active = true;
        Refresh();
        if (!_active)
            return;
        if (moved)
        {
            foreach (var (window, _) in _windows)
                window.AssertTopmost();
        }
        if (!_timer.IsEnabled)
            _timer.Start();
    }

    public void Hide()
    {
        if (!_active)
            return;
        _active = false;
        _timer.Stop();
        for (var i = 0; i < _windows.Count; i++)
        {
            _windows[i].Window.Hide();
            _windows[i] = (_windows[i].Window, null);
        }
    }

    public void SetVisibleInCapture(bool visible)
    {
        if (visible == _visibleInCapture)
            return;
        _visibleInCapture = visible;
        foreach (var (window, _) in _windows)
            window.SetVisibleInCapture(visible);
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _active = false;
        _timer.Stop();
        _timer.Tick -= OnTick;
        foreach (var (window, _) in _windows)
            window.Dispose();
        _windows.Clear();
    }

    private void OnTick(object? sender, EventArgs e)
    {
        if (_active)
            Refresh();
    }

    private void Refresh()
    {
        try
        {
            ShowGroups();
        }
        catch (Exception ex)
        {
            _failed = true;
            _warn($"The telemetry values could not be shown ({ex.GetType().Name}: {ex.Message}); they stay off until IRIS starts again");
            Hide();
        }
    }

    private void ShowGroups()
    {
        var frame = _latest();
        var used = 0;
        foreach (var group in _view.Groups)
        {
            var shown = _view.ShownOf(group);
            if (shown.Count == 0)
                continue;
            if (used == _windows.Count)
                _windows.Add((new DrawnWindow("A telemetry window", _warn, _visibleInCapture), null));
            var window = _windows[used].Window;
            var readings = string.Empty;
            foreach (var value in shown)
                readings += TelemetryValues.Read(value, frame) + "\n";
            var picture = new Picture(group, readings, _bounds, _view, _accent);
            if (!picture.Equals(_windows[used].Shown))
            {
                var drawn = Draw(window, group, frame);
                if (!drawn)
                    window.Hide();
                _windows[used] = (window, drawn ? picture : null);
            }
            used++;
        }
        for (var i = used; i < _windows.Count; i++)
        {
            _windows[i].Window.Hide();
            _windows[i] = (_windows[i].Window, null);
        }
    }

    private bool Draw(DrawnWindow window, TelemetryGroup group, TelemetrySnapshot? frame)
    {
        var painter = new TelemetryPainter(TelemetryLayout.Scale(_bounds.Height, _view.TextSizePercent));
        var block = painter.Compute(_view, group, value => TelemetryValues.Read(value, frame));
        var (width, height) = ((int)Math.Ceiling(block.Width), (int)Math.Ceiling(block.Height));
        var place = TelemetryArrange.Place(group, width, height, _bounds.Width, _bounds.Height);
        return window.Present(dc => painter.Paint(dc, block, _view, _accent), (int)Math.Round(_bounds.X + place.X), (int)Math.Round(_bounds.Y + place.Y), width, height);
    }
}
