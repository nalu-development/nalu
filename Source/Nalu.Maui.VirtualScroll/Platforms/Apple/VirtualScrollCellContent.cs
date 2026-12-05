using UIKit;
using Microsoft.Maui.Platform;

namespace Nalu;

/// <summary>
/// Cell content host whose <see cref="NeedsMeasure"/> flag distinguishes genuine MAUI content
/// measure invalidations from UIKit layout side effects.
/// </summary>
/// <remarks>
/// The distinction is what prevents a main-thread livelock: UIKit (re)assigning the cell frame
/// during a collection view layout pass raises SetNeedsLayout too, and treating that as "content
/// changed" makes <see cref="VirtualScrollCollectionView"/> feed the compositional layout a
/// generic invalidation which resets the recorded preferred size back to the ESTIMATE — which
/// re-assigns the frame, which raises the flag again, forever (~1 relayout per frame, run loop
/// starved, app looks dead with no crash report).
/// <para>
/// MAUI propagates measure invalidations through <c>IPlatformMeasureInvalidationController</c>,
/// giving us an explicit channel: genuine invalidations arrive exclusively through
/// InvalidateMeasure, and SetNeedsLayout stays a plain layout request.
/// </para>
/// </remarks>
internal class VirtualScrollCellContent : UIView
    , IPlatformMeasureInvalidationController
{
    // See https://github.com/dotnet/maui/blob/main/src/Core/src/Platform/iOS/ViewExtensions.cs#L1023
    private const nint _nativeViewControlledByCrossPlatformLayout = 0x63D2A1;

    public bool NeedsMeasure { get; set; }

    public VirtualScrollCellContent()
    {
        Tag = _nativeViewControlledByCrossPlatformLayout;
    }

    public override void LayoutSubviews()
    {
        base.LayoutSubviews();
        NeedsMeasure = false;
    }

    private bool _invalidateParentWhenMovedToWindow;

    void IPlatformMeasureInvalidationController.InvalidateAncestorsMeasuresWhenMovedToWindow() => _invalidateParentWhenMovedToWindow = true;

    bool IPlatformMeasureInvalidationController.InvalidateMeasure(bool isPropagating)
    {
        NeedsMeasure = true;
        SetNeedsLayout();
        (Superview as VirtualScrollCell)?.OnContentMeasureInvalidated();

        // Continue propagating so the collection view hears the invalidation too (it stops it).
        return true;
    }

    /// <inheritdoc/>
    public override void MovedToWindow()
    {
        base.MovedToWindow();

        if (_invalidateParentWhenMovedToWindow)
        {
            _invalidateParentWhenMovedToWindow = false;
            VirtualScrollViewExtensionsProxy.InvalidateAncestorsMeasures(this);
        }
    }
}
