using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Iris.Core.Pipeline;

namespace Iris.App.Services;

internal sealed class DrawnWindow : IDisposable
{
    private readonly string _what;
    private readonly Action<string>? _warn;
    private LayeredWindow? _window;
    private DrawingVisual? _visual;
    private RenderTargetBitmap? _target;
    private bool _visibleInCapture;
    private bool _warned;
    private bool _disposed;

    public DrawnWindow(string what, Action<string>? warn, bool visibleInCapture)
    {
        _what = what;
        _warn = warn;
        _visibleInCapture = visibleInCapture;
    }

    public bool Failed { get; private set; }

    public bool IsShown => _window is { IsShown: true };

    public bool Present(Action<DrawingContext> draw, int x, int y, int width, int height, Func<RenderTargetBitmap, IntPtr, int, bool>? copy = null)
    {
        if (_disposed || Failed || width <= 0 || height <= 0 || !EnsureWindow())
            return false;
        var window = _window!;
        var surfaceWidth = Bucket(width);
        var surfaceHeight = Bucket(height);
        var bits = window.BeginSurface(surfaceWidth, surfaceHeight);
        if (bits == IntPtr.Zero)
            return Warn($"has no memory for its picture ({surfaceWidth}x{surfaceHeight})");
        try
        {
            if (_target is null || _target.PixelWidth != surfaceWidth || _target.PixelHeight != surfaceHeight)
                _target = new RenderTargetBitmap(surfaceWidth, surfaceHeight, 96.0, 96.0, PixelFormats.Pbgra32);
            _visual ??= new DrawingVisual();
            _target.Clear();
            using (var context = _visual.RenderOpen())
                draw(context);
            _target.Render(_visual);
            if (copy is null || !copy(_target, bits, window.Stride))
                _target.CopyPixels(new Int32Rect(0, 0, width, height), bits, window.Stride * surfaceHeight, window.Stride);
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or OutOfMemoryException or COMException)
        {
            _target = null;
            return Warn($"could not be drawn ({ex.GetType().Name}: {ex.Message})");
        }
        if (!window.Commit(x, y, width, height))
            return Warn("could not be updated (UpdateLayeredWindow failed)");
        if (!window.IsShown)
        {
            window.Show();
            window.AssertTopmost();
        }
        return true;
    }

    public void AssertTopmost()
    {
        if (_window is { IsShown: true } window)
            window.AssertTopmost();
    }

    public void Hide() => _window?.Hide();

    public void SetVisibleInCapture(bool visible)
    {
        if (visible == _visibleInCapture)
            return;
        _visibleInCapture = visible;
        if (_window is not null)
            ApplyCapture();
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _window?.Dispose();
        _window = null;
        _visual = null;
        _target = null;
    }

    private bool EnsureWindow()
    {
        if (_window is not null)
            return true;
        try
        {
            _window = new LayeredWindow();
        }
        catch (Exception ex) when (ex is Win32Exception or DllNotFoundException or EntryPointNotFoundException or MarshalDirectiveException)
        {
            Failed = true;
            _warn?.Invoke($"{_what} could not be created ({ex.Message}); it stays off");
            return false;
        }
        ApplyCapture();
        return true;
    }

    private void ApplyCapture()
    {
        if (!CaptureExclusion.Apply(_window!.Handle, _visibleInCapture) && !_visibleInCapture)
            _warn?.Invoke($"{_what} could not be excluded from screen capture; it shows in screenshots and recordings");
    }

    private bool Warn(string text)
    {
        if (!_warned)
            _warn?.Invoke($"{_what} {text}; it is tried again at the next change");
        _warned = true;
        return false;
    }

    private static int Bucket(int size) => (size + LiveSettings.SurfaceBucketPx - 1) / LiveSettings.SurfaceBucketPx * LiveSettings.SurfaceBucketPx;
}
