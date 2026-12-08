using FluentAssertions;
using Nalu.Maui.UITests.Infrastructure;
using Xunit;

namespace Nalu.Maui.UITests.Tests;

/// <summary>
/// Keyboard-aware overlays (the "Scaffold Keyboard Overlay Tests" harness): a bottom sheet or a
/// popup hosting an <c>Entry</c> must be re-placed in the area ABOVE the soft keyboard when it
/// shows (iOS: <c>keyboardLayoutGuide</c>; Android: IME window insets under the edge-to-edge,
/// adjustResize window the scaffold configures) and go back where it was when it hides.
/// </summary>
/// <remarks>
/// <para>
/// The keyboard's overlap is read from a PLATFORM probe the harness page hosts
/// (<c>KeyboardOverlayKeyboardHeight</c>: UIKit keyboard-frame notifications / the DecorView's
/// root IME insets — never the library under test), so the assertions compare the overlay's
/// content against the keyboard's real top edge (on iOS the keyboard frame includes MAUI's
/// transparent text-input accessory band, and so does the layout guide).
/// </para>
/// <para>
/// The keyboard is raised programmatically (agent focus) and lowered through the overlay's own
/// "hide keyboard" button (programmatic unfocus): a real tap outside would land on the scrim and
/// dismiss the overlay.
/// </para>
/// </remarks>
public class ScaffoldKeyboardOverlayChromeTests(NaluApp app) : BaseUiTest(app), IAsyncLifetime
{
    private const string _pageName = "Scaffold Keyboard Overlay Tests";
    private const string _keyboardProbe = "KeyboardOverlayKeyboardProbe";
    private const string _keyboardHeightProbe = "KeyboardOverlayKeyboardHeight";
    private const string _sheetId = "ScaffoldBottomSheet";

    /// <summary>The smallest overlap that counts as a real keyboard (not the iOS hardware-keyboard accessory bar).</summary>
    private const double _minKeyboardHeight = 100;

    public async ValueTask InitializeAsync()
    {
        await App.OpenTestPageAsync(_pageName);
        await App.WaitForBoundsAsync("KeyboardOverlayHomePage", b => b.Y > 0);
    }

    public async ValueTask DisposeAsync() => await App.ResetAsync();

    /// <summary>The keyboard's overlap with the window in dp, from the harness probe.</summary>
    private async Task<double> GetKeyboardHeightAsync()
    {
        var text = await App.GetPropertyAsync(_keyboardHeightProbe, "Text") ?? "kb:0";

        return double.Parse(text["kb:".Length..], System.Globalization.CultureInfo.InvariantCulture);
    }

    private async Task<double> RaiseKeyboardAsync(string entryId)
    {
        for (var attempt = 0; ; attempt++)
        {
            await App.FocusAsync(entryId);

            try
            {
                await App.WaitForSoftKeyboardAsync(visible: true, _keyboardProbe, TimeSpan.FromSeconds(3));
                await App.WaitForTextMatchAsync(_keyboardHeightProbe, text => text is not null && text != "kb:0", TimeSpan.FromSeconds(3));

                break;
            }
            catch (TimeoutException) when (attempt < 2)
            {
            }
        }

        // Let the keyboard animation (and the overlay riding it) settle.
        await App.WaitForStableBoundsAsync(SheetOrPopupId(entryId));

        var height = await GetKeyboardHeightAsync();
        Assert.SkipWhen(height < _minKeyboardHeight, $"No full soft keyboard on this device (overlap {height:0}dp — a hardware keyboard is probably connected).");

        return height;
    }

    private static string SheetOrPopupId(string entryId)
        => entryId switch
        {
            "KeyboardPageEntry" => "KeyboardPageEntry",
            _ when entryId.Contains("Sheet", StringComparison.Ordinal) => _sheetId,
            _ => entryId.Replace("BottomEntry", "Content", StringComparison.Ordinal).Replace("Entry", "Content", StringComparison.Ordinal)
        };

    private async Task LowerKeyboardAsync(string hideButtonId, string overlayId)
    {
        await App.TapAsync(hideButtonId);
        await App.WaitForSoftKeyboardAsync(visible: false, _keyboardProbe);
        await App.WaitForTextAsync(_keyboardHeightProbe, "kb:0");
        await App.WaitForStableBoundsAsync(overlayId);
    }

    [Fact]
    public async Task ContentSheetPadsItsContentAboveTheKeyboardAndReturns()
    {
        var (_, windowHeight) = await App.GetWindowSizeAsync();

        await App.TapAsync("ShowKeyboardSheetButton");
        await App.WaitForTextAsync("KeyboardOverlayState", "overlay:open");
        var resting = await App.WaitForStableBoundsAsync(_sheetId);
        resting.Bottom.Should().BeApproximately(windowHeight, 1, "a content sheet rests on the window's bottom edge");
        var restingEntry = await App.GetBoundsAsync("KeyboardSheetEntry");

        var keyboard = await RaiseKeyboardAsync("KeyboardSheetEntry");

        // The keyboard is a bigger bottom inset REPLACING the system one: the sheet surface STAYS
        // on the bottom edge (continuous behind the keyboard) and grows by (keyboard − system
        // bottom inset), so its content ends up padded above the keyboard's top edge.
        var padded = await App.WaitForBoundsAsync(_sheetId, b => b.Y <= resting.Y - keyboard + 60);
        padded.Bottom.Should().BeApproximately(windowHeight, 1, "the sheet surface stays anchored to the bottom edge");
        var growth = resting.Y - padded.Y;
        growth.Should().BeInRange(keyboard - 60, keyboard + 1, "the sheet grows by the keyboard overlap minus the (≤60dp) system inset it replaces");

        var entry = await App.WaitForBoundsAsync("KeyboardSheetEntry", b => b.Bottom <= windowHeight - keyboard + 1);
        entry.Y.Should().BeApproximately(restingEntry.Y - growth, 2, "the content moved up with the padding");
        entry.Y.Should().BeGreaterThanOrEqualTo(padded.Y);

        await LowerKeyboardAsync("KeyboardSheetHideButton", _sheetId);
        var back = await App.WaitForBoundsAsync(_sheetId, b => Math.Abs(b.Y - resting.Y) <= 1.5);
        back.Bottom.Should().BeApproximately(windowHeight, 1);
        (await App.GetBoundsAsync("KeyboardSheetEntry")).Y.Should().BeApproximately(restingEntry.Y, 1.5, "the content returns exactly where it rested");
    }

    [Fact]
    public async Task TallSheetKeepsItsDetentAndBringsTheBottomEntryAboveTheKeyboard()
    {
        var (_, windowHeight) = await App.GetWindowSizeAsync();

        await App.TapAsync("ShowKeyboardTallSheetButton");
        await App.WaitForTextAsync("KeyboardOverlayState", "overlay:open");
        var resting = await App.WaitForStableBoundsAsync(_sheetId);
        resting.Height.Should().BeGreaterThan(windowHeight * 0.6, "the 85% detent resolves against the window height");

        // Focus the entry at the very BOTTOM of the scrollable content: the detent height is
        // unchanged (the sheet surface stays anchored, the keyboard is a bigger bottom inset), the
        // scrollable content area shrinks by the keyboard, and the entry must end up on-screen
        // above the keyboard.
        var keyboard = await RaiseKeyboardAsync("KeyboardTallSheetBottomEntry");
        var padded = await App.WaitForStableBoundsAsync(_sheetId);

        padded.Height.Should().BeApproximately(resting.Height, 2, "a Fraction detent resolves against the same available height");
        padded.Bottom.Should().BeApproximately(windowHeight, 1);

        var bottomEntry = await App.WaitForBoundsAsync("KeyboardTallSheetBottomEntry", b => b.Bottom <= windowHeight - keyboard + 1 && b.Y >= padded.Y);
        bottomEntry.Bottom.Should().BeLessThanOrEqualTo(windowHeight - keyboard + 1, "the focused entry is above the keyboard");

        await LowerKeyboardAsync("KeyboardTallSheetHideButton", _sheetId);
        var back = await App.WaitForStableBoundsAsync(_sheetId);
        back.Height.Should().BeApproximately(resting.Height, 1.5);
        back.Bottom.Should().BeApproximately(windowHeight, 1);
    }

    /// <summary>
    /// The same sheet with the keyboard animation made to DROP its early frames (the harness holds
    /// the UI thread in the animation's first moving frame — <c>SoftKeyboardFrameDropper</c>), so
    /// the sheet's content area loses most of the keyboard's height in one step instead of ~25dp.
    /// </summary>
    /// <remarks>
    /// That single step is what used to strand the entry: <c>NestedScrollView</c> keeps its focused
    /// child in view across a resize only when the child was inside the viewport at the previous
    /// height, and starts with an animated scroll — one step taller than the room under the entry
    /// and it stops following for the rest of the animation (the entry ended 108dp under a 336dp
    /// keyboard). A busy machine produced it at random; this produces it on demand.
    /// Android only: the dropper hooks the window-insets animation.
    /// </remarks>
    [Fact]
    public async Task TallSheetBottomEntryRidesTheKeyboardWhenItsAnimationDropsFrames()
    {
        var platform = await App.GetPlatformAsync();
        Assert.SkipWhen(!platform.Contains("android", StringComparison.OrdinalIgnoreCase), "Android-only: the frame dropper hooks the window-insets animation.");

        var (_, windowHeight) = await App.GetWindowSizeAsync();

        await App.TapAsync("ShowKeyboardTallSheetDroppedFramesButton");
        await App.WaitForTextAsync("KeyboardOverlayState", "overlay:open");
        await App.WaitForTextAsync("KeyboardFrameDropState", "drop:armed");
        await App.WaitForStableBoundsAsync(_sheetId);

        var keyboard = await RaiseKeyboardAsync("KeyboardTallSheetBottomEntry");
        var padded = await App.WaitForStableBoundsAsync(_sheetId);

        // The frames really were dropped, and the entry never fell behind the keyboard's top edge
        // while it moved: the harness measures, at the start of every frame, how far the entry's
        // bottom sits below the keyboard as the previous frame left them (0 = it rode the edge).
        // The stranded entry lagged 232..263dp here.
        const string donePrefix = "drop:done lag:";
        var done = await App.WaitForTextMatchAsync("KeyboardFrameDropState", text => text is not null && text.StartsWith(donePrefix, StringComparison.Ordinal));
        var lag = double.Parse(done![donePrefix.Length..], System.Globalization.CultureInfo.InvariantCulture);
        lag.Should().BeLessThanOrEqualTo(16, "the focused entry rides the keyboard's top edge frame by frame");

        var bottomEntry = await App.WaitForBoundsAsync("KeyboardTallSheetBottomEntry", b => b.Bottom <= windowHeight - keyboard + 1 && b.Y >= padded.Y);
        bottomEntry.Bottom.Should().BeLessThanOrEqualTo(windowHeight - keyboard + 1, "the focused entry is above the keyboard");

        await LowerKeyboardAsync("KeyboardTallSheetHideButton", _sheetId);
    }

    [Fact]
    public async Task CenteredPopupRecentersInTheAreaAboveTheKeyboard()
    {
        var (_, windowHeight) = await App.GetWindowSizeAsync();
        const string content = "KeyboardPopupContent";

        await App.TapAsync("ShowKeyboardPopupButton");
        await App.WaitForTextAsync("KeyboardOverlayState", "overlay:open");
        var resting = await App.WaitForStableBoundsAsync(content);
        resting.CenterY.Should().BeApproximately(windowHeight / 2, windowHeight * 0.15, "centered in the full window");

        var keyboard = await RaiseKeyboardAsync("KeyboardPopupEntry");
        var lifted = await App.WaitForBoundsAsync(content, b => b.Bottom <= windowHeight - keyboard + 1);

        // Re-centered in what is left above the keyboard (bounds are approximate: the area also
        // excludes the safe-area insets and the 16dp margin).
        var areaCenter = (windowHeight - keyboard) / 2;
        lifted.CenterY.Should().BeLessThan(resting.CenterY, "the popup moved up");
        lifted.CenterY.Should().BeApproximately(areaCenter, 60);

        await LowerKeyboardAsync("KeyboardPopupHideButton", content);
        var back = await App.WaitForBoundsAsync(content, b => Math.Abs(b.Y - resting.Y) <= 1.5);
        back.Height.Should().BeApproximately(resting.Height, 1.5);
    }

    [Fact]
    public async Task AnchoredPopupIsPushedAboveTheKeyboard()
    {
        var (_, windowHeight) = await App.GetWindowSizeAsync();
        const string content = "KeyboardAnchoredPopupContent";

        await App.TapAsync("ShowKeyboardAnchoredPopupButton");
        await App.WaitForTextAsync("KeyboardOverlayState", "overlay:open");
        var resting = await App.WaitForStableBoundsAsync(content);
        var anchor = await App.GetBoundsAsync("ShowKeyboardAnchoredPopupButton");

        // The anchor sits at the bottom of the page: "below" never fits, so the popup already
        // hangs above its anchor.
        resting.Bottom.Should().BeLessThanOrEqualTo(anchor.Y + 1);

        var keyboard = await RaiseKeyboardAsync("KeyboardAnchoredPopupEntry");
        var lifted = await App.WaitForBoundsAsync(content, b => b.Bottom <= windowHeight - keyboard + 1);

        // Clamped into the placement area above the keyboard: its bottom edge lands within the
        // margin band right above the keyboard (the anchor itself is now under the keyboard).
        lifted.Bottom.Should().BeLessThanOrEqualTo(windowHeight - keyboard + 1);
        lifted.Bottom.Should().BeGreaterThan(windowHeight - keyboard - 60);
        lifted.Y.Should().BeLessThan(resting.Y, "the popup moved up");

        await LowerKeyboardAsync("KeyboardAnchoredPopupHideButton", content);
        await App.WaitForBoundsAsync(content, b => Math.Abs(b.Y - resting.Y) <= 1.5);
    }

    [Fact]
    public async Task PanSheetSlidesUpJustEnoughForTheFocusedEntryAndKeepsItsSize()
    {
        var (_, windowHeight) = await App.GetWindowSizeAsync();

        await App.TapAsync("ShowKeyboardPanSheetButton");
        await App.WaitForTextAsync("KeyboardOverlayState", "overlay:open");
        var resting = await App.WaitForStableBoundsAsync(_sheetId);
        resting.Bottom.Should().BeApproximately(windowHeight, 1);
        var restingBottomEntry = await App.GetBoundsAsync("KeyboardPanSheetBottomEntry");
        var restingTopEntry = await App.GetBoundsAsync("KeyboardPanSheetEntry");

        // Focus the BOTTOM entry: the sheet keeps its size and slides up by the least that puts
        // that entry above the keyboard.
        var keyboard = await RaiseKeyboardAsync("KeyboardPanSheetBottomEntry");
        var panned = await App.WaitForBoundsAsync(_sheetId, b => b.Y < resting.Y - 1);
        panned.Height.Should().BeApproximately(resting.Height, 1.5, "Pan never resizes the surface");

        var pan = resting.Y - panned.Y;
        pan.Should().BeLessThanOrEqualTo(keyboard + 1, "the pan never exceeds the keyboard's overlap");

        var bottomEntry = await App.WaitForBoundsAsync("KeyboardPanSheetBottomEntry", b => b.Bottom <= windowHeight - keyboard + 1);
        bottomEntry.Bottom.Should().BeGreaterThan(windowHeight - keyboard - 40, "the pan is the LEAST needed: the entry sits right above the keyboard (8dp gap)");
        bottomEntry.Y.Should().BeApproximately(restingBottomEntry.Y - pan, 1.5, "content moved with the sheet, not inside it");

        // Move the focus to the TOP entry: the sheet re-pans for it (less, or not at all).
        await App.FocusAsync("KeyboardPanSheetEntry");
        var repanned = await App.WaitForBoundsAsync(_sheetId, b => b.Y > panned.Y + 1 || Math.Abs(b.Y - panned.Y) <= 1);
        var repan = resting.Y - repanned.Y;
        repan.Should().BeLessThanOrEqualTo(pan + 1);
        (await App.GetBoundsAsync("KeyboardPanSheetEntry")).Bottom.Should().BeLessThanOrEqualTo(windowHeight - keyboard + 1);
        (await App.GetBoundsAsync("KeyboardPanSheetEntry")).Y.Should().BeApproximately(restingTopEntry.Y - repan, 1.5);

        await LowerKeyboardAsync("KeyboardPanSheetHideButton", _sheetId);
        var back = await App.WaitForBoundsAsync(_sheetId, b => Math.Abs(b.Y - resting.Y) <= 1.5);
        back.Height.Should().BeApproximately(resting.Height, 1.5);
    }

    [Fact]
    public async Task PanPopupSlidesUpJustEnoughAndKeepsItsSize()
    {
        var (_, windowHeight) = await App.GetWindowSizeAsync();
        const string content = "KeyboardPanPopupContent";

        await App.TapAsync("ShowKeyboardPanPopupButton");
        await App.WaitForTextAsync("KeyboardOverlayState", "overlay:open");
        var resting = await App.WaitForStableBoundsAsync(content);

        var keyboard = await RaiseKeyboardAsync("KeyboardPanPopupBottomEntry");
        var panned = await App.WaitForStableBoundsAsync(content);
        panned.Height.Should().BeApproximately(resting.Height, 1.5, "Pan never resizes the surface");
        panned.Width.Should().BeApproximately(resting.Width, 1.5);

        var entry = await App.GetBoundsAsync("KeyboardPanPopupBottomEntry");
        entry.Bottom.Should().BeLessThanOrEqualTo(windowHeight - keyboard + 1, "the focused entry is above the keyboard");

        // Minimal pan: either the popup did not need to move (entry already above the keyboard) or
        // it moved by exactly what the entry needed (gap included).
        var pan = resting.Y - panned.Y;
        pan.Should().BeGreaterThanOrEqualTo(-1);
        var restingEntryBottom = entry.Bottom + pan;
        var needed = Math.Max(0, restingEntryBottom - (windowHeight - keyboard) + 8);
        pan.Should().BeApproximately(needed, 2);

        await LowerKeyboardAsync("KeyboardPanPopupHideButton", content);
        await App.WaitForBoundsAsync(content, b => Math.Abs(b.Y - resting.Y) <= 1.5);
    }

    private async Task<(double Keyboard, ElementBounds Resting, ElementBounds Title, ElementBounds Entry, ElementBounds Panned)> RaisePageKeyboardAsync(string mode)
    {
        var (_, windowHeight) = await App.GetWindowSizeAsync();
        await App.TapAsync($"KeyboardPageMode{mode}Button");
        await App.WaitForTextAsync("KeyboardPageMode", $"page:{mode}");

        var resting = await App.WaitForStableBoundsAsync("KeyboardPageEntry");
        resting.Bottom.Should().BeGreaterThan(windowHeight - 120, "the page entry sits at the very bottom of the page");
        // The page's top-level scroll view: it does not move under Resize (it shrinks), moves by
        // the pan under Pan, and stays put under None.
        var title = await App.GetBoundsAsync("KeyboardPageScroll");

        var keyboard = await RaiseKeyboardAsync("KeyboardPageEntry");
        var entry = await App.WaitForStableBoundsAsync("KeyboardPageEntry");
        var panned = await App.GetBoundsAsync("KeyboardPageScroll");

        return (keyboard, resting, title, entry, panned);
    }

    [Fact]
    public async Task PageResizeIsTheDefault_TheEntryAtTheBottomOfThePageEndsAboveTheKeyboard()
    {
        var (_, windowHeight) = await App.GetWindowSizeAsync();
        var (keyboard, resting, title, entry, titleAfter) = await RaisePageKeyboardAsync("Resize");

        entry.Bottom.Should().BeLessThanOrEqualTo(windowHeight - keyboard + 1, "the page is padded above the keyboard");
        entry.Y.Should().BeLessThan(resting.Y - 50);
        titleAfter.Y.Should().BeApproximately(title.Y, 1.5, "Resize pads: the top of the page does not move");
        titleAfter.Height.Should().BeLessThan(title.Height - 50, "the page's flexible content shrank by the keyboard");

        await LowerKeyboardAsync("KeyboardPageHideButton", "KeyboardPageEntry");
        (await App.GetBoundsAsync("KeyboardPageEntry")).Y.Should().BeApproximately(resting.Y, 1.5);
    }

    [Fact]
    public async Task PagePanSlidesTheWholePageJustEnough()
    {
        var (_, windowHeight) = await App.GetWindowSizeAsync();
        var (keyboard, resting, title, entry, titleAfter) = await RaisePageKeyboardAsync("Pan");

        entry.Bottom.Should().BeLessThanOrEqualTo(windowHeight - keyboard + 1, "the focused entry is above the keyboard");
        var pan = resting.Y - entry.Y;
        pan.Should().BeInRange(1, keyboard + 1);
        (title.Y - titleAfter.Y).Should().BeApproximately(pan, 1.5, "Pan slides the whole page, title included");
        entry.Bottom.Should().BeGreaterThan(windowHeight - keyboard - 40, "the pan is the least needed");

        await LowerKeyboardAsync("KeyboardPageHideButton", "KeyboardPageEntry");
        (await App.GetBoundsAsync("KeyboardPageScroll")).Y.Should().BeApproximately(title.Y, 1.5);
        await App.TapAsync("KeyboardPageModeResizeButton");
    }

    [Fact]
    public async Task PageNoneLeavesThePageAlone()
    {
        var (keyboard, resting, title, entry, titleAfter) = await RaisePageKeyboardAsync("None");

        entry.Y.Should().BeApproximately(resting.Y, 1.5, "None: the page ignores the keyboard");
        titleAfter.Y.Should().BeApproximately(title.Y, 1.5);
        keyboard.Should().BeGreaterThan(0);

        await LowerKeyboardAsync("KeyboardPageHideButton", "KeyboardPageEntry");
        await App.TapAsync("KeyboardPageModeResizeButton");
    }

    [Fact]
    public async Task KeyboardStateBindingsFollowTheKeyboard()
    {
        // At rest: hidden, 0, banner shown.
        await App.WaitForTextAsync("KeyboardStateVisible", "visible:False");
        await App.WaitForTextAsync("KeyboardStateHeight", "height:0");
        await WaitForBannerVisibilityAsync(true);

        var (keyboard, _, _, _, _) = await RaisePageKeyboardAsync("Resize");

        // {nalu:KeyboardBinding IsVisible/Height} reflect the platform probe's overlap, and the
        // banner bound to !IsVisible collapses.
        await App.WaitForTextAsync("KeyboardStateVisible", "visible:True");
        await App.WaitForTextMatchAsync(
            "KeyboardStateHeight",
            text => text is not null && text.StartsWith("height:", StringComparison.Ordinal)
                    && double.TryParse(text["height:".Length..], System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out var h)
                    && Math.Abs(h - keyboard) <= 2);
        await WaitForBannerVisibilityAsync(false);

        await LowerKeyboardAsync("KeyboardPageHideButton", "KeyboardPageEntry");
        await App.WaitForTextAsync("KeyboardStateVisible", "visible:False");
        await App.WaitForTextAsync("KeyboardStateHeight", "height:0");
        await WaitForBannerVisibilityAsync(true);
    }

    private async Task WaitForBannerVisibilityAsync(bool visible)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(5);
        bool? last = null;

        while (DateTime.UtcNow < deadline)
        {
            last = (await App.FindElementAsync("KeyboardStateBanner"))?.IsVisible;

            if (last == visible)
            {
                return;
            }

            await Task.Delay(100);
        }

        last.Should().Be(visible, "the banner is bound to !KeyboardState.IsVisible");
    }
}
