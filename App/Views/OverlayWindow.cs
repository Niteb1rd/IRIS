using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Iris.App.Services;
using Iris.Core.Overlay;
using Iris.Core.Config;
using Iris.Core.Pipeline;

namespace Iris.App.Views;

public sealed class OverlayWindow : IDisposable
{
    private const int MaxFailuresShown = 3;

    private readonly Action<string>? _warn;
    private readonly OverlayPainter _painter;
    private readonly DrawnWindow _window;
    private bool _closed;
    private bool _retryUpdate;
    private int _updateFailures;
    private PixelRect _bounds;
    private bool _hasBounds;
    private PixelRect _fit;
    private OverlayModel? _model;
    private AppSettings? _settings;
    private string? _toast;
    private readonly PanelEntryMotion _motion = new();
    private DispatcherTimer? _motionTimer;
    private bool _motionFrame;

    private PanelCurve? _curve;
    private bool _curveFailed;

    public OverlayWindow(Action<string>? warn = null, bool visibleInCapture = false)
    {
        _warn = warn;
        _window = new DrawnWindow("The panel overlay window", warn, visibleInCapture);
        _painter = new OverlayPainter();
    }

    private bool IsShown => _window.IsShown;

    public void Close() => Dispose();

    public void Dispose()
    {
        if (_closed)
            return;
        _closed = true;
        _motionTimer?.Stop();
        _window.Dispose();
        _curve?.Dispose();
        _curve = null;
    }

    public void SetVisibleInCapture(bool visible) => _window.SetVisibleInCapture(visible);

    public void Present(OverlayModel model, PixelRect bounds, AppSettings settings, string? toast = null)
    {
        if (_closed || _window.Failed)
            return;

        var boundsChanged = !_hasBounds || bounds != _bounds;
        var contentChanged = boundsChanged || !SameContent(model) || settings != _settings || toast != _toast;
        var motionFrame = _motionFrame;
        _motionFrame = false;
        if (!contentChanged && IsShown && !_retryUpdate && !motionFrame)
            return;

        _bounds = bounds;
        _hasBounds = true;
        _model = model;
        _settings = settings;
        _toast = toast;

        var now = (long)StopwatchClock.Shared.NowMs;
        var entries = _motion.Entries(model.Panel, now);
        var layout = PanelLayout.Compute(entries, bounds.Width, bounds.Height, settings, model.Note, toast, header: true);

        _painter.Motion = _motion;
        _painter.NowMs = now;
        _painter.Accent = settings.UiAccentColor;
        var fit = Fit(layout, bounds);
        if (fit.IsEmpty)
        {
            HideWindow();
            return;
        }

        var fitChanged = fit != _fit;
        _fit = fit;
        _painter.SetContent(layout, fit, bounds.Height);
        _retryUpdate = false;
        var (width, height) = ((int)Math.Round(fit.Width), (int)Math.Round(fit.Height));
        if (!_window.Present(_painter.Paint, (int)Math.Round(bounds.X + fit.X), (int)Math.Round(bounds.Y + fit.Y), width, height, (picture, bits, stride) => DrawCurved(picture, bits, stride, width, height)))
        {
            if (_window.Failed)
                return;
            _retryUpdate = true;
            _updateFailures++;
            if (_updateFailures >= MaxFailuresShown && IsShown)
            {
                _warn?.Invoke($"The panel overlay could not be updated {_updateFailures} times in a row; it is hidden until it works again");
                HideOverlay();
            }

            return;
        }

        _updateFailures = 0;
        if (boundsChanged || fitChanged)
            _window.AssertTopmost();
        KeepMoving(now);
    }

    private void KeepMoving(long now)
    {
        if (!_motion.IsMoving(now))
        {
            _motionTimer?.Stop();
            return;
        }
        if (_motionTimer is null)
        {
            _motionTimer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(16) };
            _motionTimer.Tick += (_, _) =>
            {
                if (_closed || _model is null || _settings is null || !IsShown)
                {
                    _motionTimer?.Stop();
                    return;
                }
                _motionFrame = true;
                Present(_model, _bounds, _settings, _toast);
            };
        }
        if (!_motionTimer.IsEnabled)
            _motionTimer.Start();
    }

    public void HideOverlay()
    {
        _motion.Settle();
        HideWindow();
    }

    private void HideWindow()
    {
        _motionTimer?.Stop();
        _window.Hide();
        _retryUpdate = false;
        _updateFailures = 0;
    }

    private bool DrawCurved(RenderTargetBitmap picture, IntPtr bits, int stride, int width, int height)
    {
        var depth = CurveDepth();
        if (depth <= 0 || _curveFailed)
            return false;
        try
        {
            (_curve ??= new PanelCurve()).Draw(picture, bits, stride, width, height, _fit, _bounds.Width, _bounds.Height, depth);
            return true;
        }
        catch (Exception ex) when (ex is OpenCvSharp.OpenCVException or OpenCvSharp.OpenCvSharpException or DllNotFoundException or ArgumentException)
        {
            _curveFailed = true;
            _warn?.Invoke($"The panel overlay could not be bent onto the curved glass ({ex.GetType().Name}: {ex.Message}); it is drawn flat");
            return false;
        }
    }

    private double CurveDepth() => _settings is { } settings ? ScreenCurve.DepthFor(settings.UiCurvePercent) : 0;

    private bool SameContent(OverlayModel model) =>
        _model is not null && ReferenceEquals(model.Panel, _model.Panel) && model.Note == _model.Note;

    private PixelRect Fit(PanelLayoutResult layout, PixelRect bounds)
    {
        var whole = new PixelRect(0, 0, bounds.Width, bounds.Height);
        var parts = new List<PixelRect>();
        if (!layout.Frame.IsEmpty)
            parts.Add(OverlayWindowFit.Inflate(layout.Frame, PanelLook.HaloPx * PanelLook.Scale(bounds.Height) + ScreenCurve.MaxShiftPx(bounds.Width, CurveDepth())));

        var needed = OverlayWindowFit.Union(parts);
        if (needed is null)
            return default;
        return OverlayWindowFit.Choose(_fit.IsEmpty ? null : _fit, needed.Value, whole, 4.0);
    }
}
