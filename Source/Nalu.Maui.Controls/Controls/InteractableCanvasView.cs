using System.Diagnostics.CodeAnalysis;
using Nalu.Internals;
using SkiaSharp.Views.Maui.Controls;
using SkiaSharp.Views.Maui.Handlers;
#if MACCATALYST || IOS
using PlatformView = SkiaSharp.Views.iOS.SKCanvasView;

#elif ANDROID
using PlatformView = SkiaSharp.Views.Android.SKCanvasView;

#elif WINDOWS
using PlatformView = SkiaSharp.Views.Windows.SKXamlCanvas;

#else
using PlatformView = System.Object;
#endif

namespace Nalu;

/// <summary>
/// A touch enabled <see cref="SKCanvasView" />.
/// </summary>
public class InteractableCanvasView : SKCanvasView
{
    /// <summary>
    /// Invoked when the pointer/tap is pressed.
    /// </summary>
    [Experimental("NLU001")]
    protected virtual void OnTouchPressed(TouchEventArgs p) { }

    /// <summary>
    /// Invoked when the pointer/tap is released.
    /// </summary>
    [Experimental("NLU001")]
    protected virtual void OnTouchReleased(TouchEventArgs p) { }

    /// <summary>
    /// Invoked when the pointer/tap moves.
    /// </summary>
    [Experimental("NLU001")]
    protected virtual void OnTouchMoved(TouchEventArgs p) { }

#pragma warning disable NLU001
    internal void InvokePressed(TouchEventArgs args) => OnTouchPressed(args);
    internal void InvokeReleased(TouchEventArgs args) => OnTouchReleased(args);
    internal void InvokeMoved(TouchEventArgs args) => OnTouchMoved(args);
#pragma warning restore NLU001
}

internal class InteractableCanvasViewHandler : SKCanvasViewHandler
{
    private TouchListener? _touchListener;
    private new InteractableCanvasView? VirtualView => base.VirtualView as InteractableCanvasView;

    protected override void ConnectHandler(PlatformView platformView)
    {
        base.ConnectHandler(platformView);

        _touchListener = new TouchListener();
        _touchListener.Attach(platformView);
        _touchListener.Pressed += OnPressed;
        _touchListener.Released += OnReleased;
        _touchListener.Moved += OnMoved;
    }

    protected override void DisconnectHandler(PlatformView platformView)
    {
        if (_touchListener is not null)
        {
            _touchListener.Detach(platformView);
            _touchListener.Pressed -= OnPressed;
            _touchListener.Released -= OnReleased;
            _touchListener.Moved -= OnMoved;
            _touchListener = null;
        }

        base.DisconnectHandler(platformView);
    }

    private void OnPressed(object? sender, TouchEventArgs e) => VirtualView?.InvokePressed(e);

    private void OnReleased(object? sender, TouchEventArgs e) => VirtualView?.InvokeReleased(e);

    private void OnMoved(object? sender, TouchEventArgs e) => VirtualView?.InvokeMoved(e);
}
