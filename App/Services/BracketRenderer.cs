using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using Iris.Core.Mining;
using Iris.Core.Pipeline;
using Iris.Core.Overlay;

namespace Iris.App.Services;

internal sealed class BracketRenderer : IDisposable
{
    private const int MaxFailuresShown = 3;
    private static readonly TimeSpan JoinTimeout = TimeSpan.FromSeconds(2);

    private sealed record Target(bool Active, PixelRect Bounds, IntPtr GameWindow, OverlayModel? Model, bool VisibleInCapture);

    private readonly Func<OverlayModel, double, OverlayModel> _modelProvider;
    private readonly Action<string> _warn;
    private readonly AutoResetEvent _wake = new(false);
    private readonly RenderStats? _stats = AppVersion.Diagnostics ? new(StopwatchClock.Shared.NowMs) : null;
    private readonly BracketRasterizer _rasterizer = new();
    private readonly Lock _cpuGate = new();
    private Thread? _thread;
    private volatile Target _target;
    private volatile bool _stop;
    private ThreadCpuMeter? _cpu;

    private LayeredWindow? _window;
    private bool _failed;
    private bool _visibleInCapture;
    private bool _excluded = true;
    private bool _updateFailedLogged;
    private bool _retryUpdate;
    private int _updateFailures;
    private long _retryNotBeforeTick;
    private bool _dirty;
    private PixelRect _bounds;
    private PixelRect _fit;
    private OverlayModel _model = OverlayModel.Empty;
    private PixelRect _shownBounds;
    private byte[] _pixels = Array.Empty<byte>();
    private readonly List<PixelRect> _parts = new();

    public double LastWaitMs { get; private set; } = double.NaN;
    public bool LastWaitLate { get; private set; }
    public double LastPresentEndMs { get; private set; } = double.NaN;
    public double LastPresentMs { get; private set; } = double.NaN;
    private string? _loopProblem;
    private readonly Action _firstBracketDrawn;
    private bool _bracketDrawn;
    private readonly Func<string?>? _stampText;
    private StampWindow? _stamp;
    private volatile MiningLabelSprite? _labelSprite;

    public MiningLabelSprite? LabelSprite => _labelSprite;
    private readonly MiningLabelWarp _labelWarp = new();
    private LayeredWindow? _labelWindow;
    private byte[] _labelPixels = Array.Empty<byte>();
    private MiningLabelSprite? _labelDrawnSprite;
    private BoxCorners? _labelDrawnQuad;
    private PixelRect _labelDrawnBounds;
    private bool _labelFailed;

    public BracketRenderer(
        Func<OverlayModel, double, OverlayModel> modelProvider, Action<string> warn, bool visibleInCapture, Action firstBracketDrawn, Func<string?>? stampText = null)
    {
        _stampText = stampText;
        _modelProvider = modelProvider;
        _warn = warn;
        _firstBracketDrawn = firstBracketDrawn;
        _visibleInCapture = visibleInCapture;
        _target = new Target(false, default, IntPtr.Zero, null, visibleInCapture);
    }

    public void Show(PixelRect bounds, IntPtr gameWindow, OverlayModel model)
    {
        if (_stop)
            return;
        var current = _target;
        if (current.Active && current.Bounds == bounds && current.GameWindow == gameWindow)
            return;
        _target = current with { Active = true, Bounds = bounds, GameWindow = gameWindow, Model = model };
        EnsureThread();
        Wake();
    }

    public bool IsActive => _target.Active;

    public void SetMiningLabel(MiningLabelSprite? sprite)
    {
        if (ReferenceEquals(sprite, _labelSprite))
            return;
        _labelSprite = sprite;
        Wake();
    }

    public void Hide()
    {
        var current = _target;
        if (!current.Active)
            return;
        _target = current with { Active = false, Model = null };
        Wake();
    }

    public void SetVisibleInCapture(bool visible)
    {
        var current = _target;
        if (current.VisibleInCapture == visible)
            return;
        _target = current with { VisibleInCapture = visible };
        Wake();
    }

    public void LogRenderSummary()
    {
        if (_stats is null)
            return;
        var line = _stats.TakeSummary(StopwatchClock.Shared.NowMs);
        if (_stats.LastSummaryFrames > 0)
            _warn(line);
    }

    public double TakeCpuMs()
    {
        lock (_cpuGate)
            return _cpu?.TakeDeltaMs() ?? 0.0;
    }

    public void Dispose()
    {
        if (_stop)
            return;
        _stop = true;
        Wake();
        var thread = _thread;
        if (thread is not null && !thread.Join(JoinTimeout))
        {
            _warn("The brackets render thread did not end within 2 s of shutdown; it is a background thread and ends with the process");
            return;
        }

        _wake.Dispose();
    }

    private void Wake()
    {
        try
        {
            _wake.Set();
        }
        catch (ObjectDisposedException)
        {
        }
    }

    private void EnsureThread()
    {
        if (_thread is not null)
            return;
        _thread = new Thread(Run) { Name = "IRIS render", IsBackground = true, Priority = ThreadPriority.AboveNormal };
        _thread.Start();
    }

    private void Run()
    {
        var meter = AppVersion.Diagnostics ? ThreadCpuMeter.ForCurrentThread() : null;
        lock (_cpuGate)
            _cpu = meter;

        var clock = new VBlankClock(ms => _wake.WaitOne(ms), _wake);
        Target? applied = null;
        try
        {
            while (!_stop)
            {
                try
                {
                    Pump();
                    var target = _target;
                    if (!ReferenceEquals(target, applied))
                    {
                        Apply(target, applied);
                        applied = target;
                    }

                    if (!target.Active || _failed)
                    {
                        _stamp?.Hide();
                        HideLabel();
                        LastWaitMs = double.NaN;
                        LastWaitLate = false;
                        _wake.WaitOne(LiveSettings.RenderIdleWaitMs);
                        continue;
                    }

                    var period = DisplayTiming.RefreshPeriodMs(target.GameWindow);
                    var started = Stopwatch.GetTimestamp();
                    var model = _modelProvider(_model, period);
                    var changed = _dirty || (!ReferenceEquals(model, _model) && !SameBrackets(model, _model));
                    if (!changed && !ReferenceEquals(model, _model) && !_retryUpdate)
                        _model = model;
                    var redraw = changed || (_retryUpdate && Environment.TickCount64 >= _retryNotBeforeTick);
                    if (redraw)
                    {
                        var presentStarted = Stopwatch.GetTimestamp();
                        Present(model);
                        LastPresentMs = Stopwatch.GetElapsedTime(presentStarted).TotalMilliseconds;
                        LastPresentEndMs = StopwatchClock.Shared.NowMs;
                    }
                    PresentLabel(model, target.Bounds);
                    if (_stampText?.Invoke() is { } stamp)
                        (_stamp ??= new StampWindow(_warn, _visibleInCapture)).Show(target.Bounds, stamp);
                    else
                        _stamp?.Hide();
                    _stats?.AddFrame((Stopwatch.GetTimestamp() - started) * 1000.0 / Stopwatch.Frequency, redraw);

                    var waitStarted = Stopwatch.GetTimestamp();
                    clock.WaitNextFrame(target.GameWindow, period);
                    LastWaitMs = Stopwatch.GetElapsedTime(waitStarted).TotalMilliseconds;
                    LastWaitLate = clock.LastWaitLate;
                    if (clock.LastWaitLate)
                        _stats?.AddLateWait();
                    _stats?.SetClock(clock.Kind, 1000.0 / period);
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    var text = ex.GetType().Name + ": " + ex.Message;
                    if (text != _loopProblem)
                    {
                        _loopProblem = text;
                        _warn("The brackets render thread had a problem (" + text + "); it goes on");
                    }

                    LastWaitMs = double.NaN;
                    LastWaitLate = false;
                    _wake.WaitOne(50);
                }
            }
        }
        finally
        {
            try
            {
                _stamp?.Dispose();
                DestroyWindow();
            }
            catch (Exception ex)
            {
                _warn("The brackets overlay window could not be closed cleanly (" + ex.Message + ")");
            }

            clock.Dispose();
            lock (_cpuGate)
            {
                _cpu = null;
                meter?.Dispose();
            }
        }
    }

    private static void Pump()
    {
        while (NativeMethods.PeekMessage(out var message, IntPtr.Zero, 0, 0, NativeMethods.PmRemove))
        {
            NativeMethods.TranslateMessage(ref message);
            NativeMethods.DispatchMessage(ref message);
        }
    }

    private void ReleaseBuffers()
    {
        _pixels = Array.Empty<byte>();
        _labelPixels = Array.Empty<byte>();
    }

    private void Apply(Target target, Target? previous)
    {
        if (target.VisibleInCapture != _visibleInCapture)
        {
            _visibleInCapture = target.VisibleInCapture;
            _stamp?.SetVisibleInCapture(_visibleInCapture);
            if (_labelWindow is not null && !CaptureExclusion.Apply(_labelWindow.Handle, _visibleInCapture) && !_visibleInCapture)
                _warn("The mining label window could not be excluded from screen capture; it shows in screenshots and recordings");
            if (_window is not null)
            {
                _excluded = CaptureExclusion.Apply(_window.Handle, _visibleInCapture);
                if (!_excluded && !_visibleInCapture)
                    _warn("The Brackets overlay window could not be excluded from screen capture; it shows in screenshots and recordings");
            }
        }

        if (!target.Active)
        {
            HideWindow();
            HideLabel();
            ReleaseBuffers();
            return;
        }

        if (previous is null || !previous.Active || previous.Bounds != target.Bounds || previous.GameWindow != target.GameWindow)
        {
            _bounds = target.Bounds;
            ReleaseBuffers();
            if (previous is null || !previous.Active)
                _model = target.Model ?? OverlayModel.Empty;
            _dirty = true;
        }
    }

    private bool EnsureWindow()
    {
        if (_window is not null)
            return true;
        if (_failed || _stop)
            return false;

        try
        {
            _window = new LayeredWindow();
        }
        catch (Exception ex) when (ex is Win32Exception or DllNotFoundException or EntryPointNotFoundException or MarshalDirectiveException)
        {
            _failed = true;
            _warn($"The Brackets overlay window could not be created ({ex.Message}); the overlay stays off");
            return false;
        }

        _excluded = CaptureExclusion.Apply(_window.Handle, _visibleInCapture);
        if (!_excluded && !_visibleInCapture)
            _warn("The Brackets overlay window could not be excluded from screen capture; it shows in screenshots and recordings");
        return true;
    }

    private void DestroyWindow()
    {
        var label = _labelWindow;
        _labelWindow = null;
        if (label is not null)
        {
            label.Hide();
            label.Dispose();
        }

        var window = _window;
        _window = null;
        if (window is null)
            return;
        window.Hide();
        window.Dispose();
    }

    private void HideWindow()
    {
        _window?.Hide();
        _retryUpdate = false;
        _updateFailures = 0;
        _dirty = false;
    }

    private void Present(OverlayModel model)
    {
        var bounds = _bounds;
        _model = model;
        _dirty = false;

        var fit = Fit(model, bounds);
        if (fit.IsEmpty)
        {
            HideWindow();
            return;
        }

        var fitChanged = fit != _fit;
        _fit = fit;
        if (!EnsureWindow())
            return;

        var boundsChanged = bounds != _shownBounds;
        _retryUpdate = false;
        if (!Update(model, bounds, fit))
        {
            _retryUpdate = true;
            _retryNotBeforeTick = Environment.TickCount64 + (IsShown ? 0 : LiveSettings.RenderRetryDelayMs);
            _updateFailures++;
            if (_updateFailures >= MaxFailuresShown && IsShown)
            {
                _warn($"The Brackets overlay could not be updated {_updateFailures} times in a row; it is hidden until it works again");
                _window!.Hide();
                _retryNotBeforeTick = Environment.TickCount64 + LiveSettings.RenderRetryDelayMs;
            }

            return;
        }

        _updateFailures = 0;
        _shownBounds = bounds;

        var window = _window!;
        var firstShow = !window.IsShown;
        if (firstShow)
            window.Show();
        if (firstShow || boundsChanged || fitChanged)
            window.AssertTopmost();
        if (!_bracketDrawn && HasBracket(model))
        {
            _bracketDrawn = true;
            _firstBracketDrawn();
        }
    }

    private bool IsShown => _window is { IsShown: true };

    private static bool SameBrackets(OverlayModel a, OverlayModel b) =>
        ReferenceEquals(a.Brackets, b.Brackets) || System.Linq.Enumerable.SequenceEqual(a.Brackets, b.Brackets);

    private void HideLabel()
    {
        _labelWindow?.Hide();
        _labelDrawnSprite = null;
        _labelGridX = _labelGridY = double.NaN;
        _labelDrawnQuad = null;
    }

    private void PresentLabel(OverlayModel model, PixelRect bounds)
    {
        var sprite = _labelSprite;
        if (model.Mining is null || model.MiningBox is not { } box || sprite is null
            || MiningLabelWarp.Place(box, sprite, MiningSettings.Default, snap: false) is not { } placed)
        {
            if (_labelDrawnSprite is not null || _labelWindow is { IsShown: true })
                HideLabel();
            return;
        }

        var quad = Snapped(placed);
        if (ReferenceEquals(sprite, _labelDrawnSprite) && _labelDrawnQuad == quad && _labelDrawnBounds == bounds)
            return;

        var extent = quad.Bounds;
        var left = Math.Max(0.0, extent.X - 1.0);
        var top = Math.Max(0.0, extent.Y - 1.0);
        var right = Math.Min(bounds.Width, extent.X + extent.Width + 1.0);
        var bottom = Math.Min(bounds.Height, extent.Y + extent.Height + 1.0);
        var width = (int)(right - left);
        var height = (int)(bottom - top);
        if (width <= 0 || height <= 0 || !EnsureLabelWindow())
        {
            HideLabel();
            return;
        }

        var window = _labelWindow!;
        var surfaceWidth = Bucket(width);
        var surfaceHeight = Bucket(height);
        var bits = window.BeginSurface(surfaceWidth, surfaceHeight);
        if (bits == IntPtr.Zero)
        {
            LabelProblem($"its bitmap could not be made ({surfaceWidth}x{surfaceHeight})");
            return;
        }
        var stride = window.Stride;
        var needed = stride * surfaceHeight;
        if (_labelPixels.Length < needed)
            _labelPixels = new byte[needed];
        else
            Array.Clear(_labelPixels, 0, stride * height);
        _labelWarp.Draw(_labelPixels, stride, width, height, left, top, sprite, quad);
        Marshal.Copy(_labelPixels, 0, bits, stride * height);
        if (!window.Commit((int)Math.Round(bounds.X + left), (int)Math.Round(bounds.Y + top), width, height))
        {
            LabelProblem("Windows refused to update it (UpdateLayeredWindow failed)");
            return;
        }

        if (!window.IsShown)
            window.Show();
        if (!window.IsShown || _labelDrawnBounds != bounds || _labelDrawnSprite is null)
            window.AssertTopmost();

        _labelDrawnSprite = sprite;
        _labelDrawnQuad = quad;
        _labelDrawnBounds = bounds;
    }

    private bool _labelProblemLogged;

    private void LabelProblem(string what)
    {
        if (_labelProblemLogged)
            return;
        _labelProblemLogged = true;
        _warn("The mining label window could not be drawn: " + what + "; it is tried again at the next frame");
    }

    private double _labelGridX = double.NaN, _labelGridY = double.NaN;

    private BoxCorners Snapped(BoxCorners quad)
    {
        var x = quad.TopLeft.X;
        var y = quad.TopLeft.Y;
        var hold = MiningSettings.Default.LabelSnapHoldPx;
        if (!(Math.Abs(x - _labelGridX) <= hold))
            _labelGridX = Math.Round(x - 0.5) + 0.5;
        if (!(Math.Abs(y - _labelGridY) <= hold))
            _labelGridY = Math.Round(y - 0.5) + 0.5;
        return quad.Offset(_labelGridX - x, _labelGridY - y);
    }

    private bool EnsureLabelWindow()
    {
        if (_labelWindow is not null)
            return true;
        if (_labelFailed || _stop)
            return false;
        try
        {
            _labelWindow = new LayeredWindow();
        }
        catch (Exception ex) when (ex is Win32Exception or DllNotFoundException or EntryPointNotFoundException or MarshalDirectiveException)
        {
            _labelFailed = true;
            _warn($"The mining label window could not be created ({ex.Message}); no mining label shows");
            return false;
        }

        if (!CaptureExclusion.Apply(_labelWindow.Handle, _visibleInCapture) && !_visibleInCapture)
            _warn("The mining label window could not be excluded from screen capture; it shows in screenshots and recordings");
        return true;
    }

    private bool Update(OverlayModel model, PixelRect bounds, PixelRect fit)
    {
        var window = _window!;
        var width = (int)Math.Round(fit.Width);
        var height = (int)Math.Round(fit.Height);
        if (width <= 0 || height <= 0)
            return false;

        var surfaceWidth = Bucket(width);
        var surfaceHeight = Bucket(height);
        var bits = window.BeginSurface(surfaceWidth, surfaceHeight);
        if (bits == IntPtr.Zero)
        {
            if (!_updateFailedLogged)
            {
                _updateFailedLogged = true;
                _warn($"The Brackets overlay window's bitmap could not be made ({surfaceWidth}x{surfaceHeight}); it is tried again at the next change");
            }

            return false;
        }

        var stride = window.Stride;
        var needed = stride * surfaceHeight;
        if (_pixels.Length < needed)
            _pixels = new byte[needed];
        else
            Array.Clear(_pixels, 0, stride * height);

        _rasterizer.Draw(_pixels, stride, width, height, model.Brackets, fit.X, fit.Y, bounds.Height);
        Marshal.Copy(_pixels, 0, bits, stride * height);

        var x = (int)Math.Round(bounds.X + fit.X);
        var y = (int)Math.Round(bounds.Y + fit.Y);
        if (window.Commit(x, y, width, height))
            return true;
        if (!_updateFailedLogged)
        {
            _updateFailedLogged = true;
            _warn("Windows refused to update the Brackets overlay window (UpdateLayeredWindow failed); it is tried again at the next change");
        }

        return false;
    }

    private static int Bucket(int size) => (size + LiveSettings.SurfaceBucketPx - 1) / LiveSettings.SurfaceBucketPx * LiveSettings.SurfaceBucketPx;

    private PixelRect Fit(OverlayModel model, PixelRect bounds)
    {
        _parts.Clear();
        foreach (var item in model.Brackets)
            _parts.Add(BracketMetrics.ExtentOf(item.Box, bounds.Height));
        var needed = OverlayWindowFit.Union(_parts);
        if (needed is null)
            return default;
        var whole = new PixelRect(0, 0, bounds.Width, bounds.Height);
        return OverlayWindowFit.Choose(_fit.IsEmpty ? null : _fit, needed.Value, whole, LiveSettings.RenderRoomAroundPx);
    }

    private static bool HasBracket(OverlayModel model)
    {
        foreach (var item in model.Brackets)
        {
            if (!item.Underline)
                return true;
        }

        return false;
    }
}
