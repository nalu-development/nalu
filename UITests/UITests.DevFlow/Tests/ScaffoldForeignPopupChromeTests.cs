using FluentAssertions;
using Nalu.Maui.UITests.Infrastructure;
using Xunit;

namespace Nalu.Maui.UITests.Tests;

/// <summary>
/// Back navigation while something the Scaffold cannot see is open (issue #238), against the
/// "Scaffold Foreign Popup Tests" harness: a plain native view dropped into the activity's content
/// frame — how in-window popup libraries present — which the app closes from its own
/// <c>AndroidLifecycle.OnBackPressed</c> hook, with <c>Scaffold.IsInteractiveBackEnabled</c>
/// turned off for as long as it is up.
/// </summary>
/// <remarks>
/// Two things have to hold for the page under such a popup to survive a back press, and each has
/// tests of its own here: the back gesture must not scrub the page away (the switch), and a hook
/// that handles the press must win over the scaffold's own pop (the button path — which is also
/// where a gesture lands once its preview is held back).
/// <para>
/// State is read from the HOME page's probe labels: they outlive whatever a back press pops, so a
/// failure says what happened instead of "element not found".
/// </para>
/// </remarks>
public class ScaffoldForeignPopupChromeTests(NaluApp app) : BaseUiTest(app), IAsyncLifetime
{
    private const string _pageName = "Scaffold Foreign Popup Tests";
    private const string _detail = "ForeignPopupDetailPage";
    private const string _guarded = "ForeignPopupGuardedPage";
    private const string _home = "ForeignPopupHomePage";

    public async ValueTask InitializeAsync()
    {
        await App.OpenTestPageAsync(_pageName);
        await App.WaitForBoundsAsync(_home, b => b.Y > 0);
    }

    public async ValueTask DisposeAsync() => await App.ResetAsync();

    private async Task<bool> IsAndroidAsync()
        => (await App.GetPlatformAsync()).Contains("android", StringComparison.OrdinalIgnoreCase);

    /// <summary>Pushes a detail page and waits for the navigation to be over; returns the page marker's bounds at rest.</summary>
    private async Task<ElementBounds> PushAsync(string pushButton, string marker)
    {
        await App.TapAsync(pushButton);

        // Settled, not merely displayed: the back scrub refuses to start over a navigation still
        // in flight, which would send the gesture down the other path.
        await App.WaitForSettledDisplayAsync(marker);

        return await App.WaitForStableBoundsAsync(marker);
    }

    private async Task OpenForeignPopupAsync(string prefix)
    {
        await App.TapAsync($"{prefix}OpenPopup");
        await App.WaitForTextAsync("ForeignHomePopupState", "popup:open");
        await App.WaitForTextAsync("ForeignHomeGateState", "gate:off");
    }

    /// <summary>The page must still be there well after a pop would have run its course.</summary>
    private async Task AssertPageStaysAsync(string marker, string because)
    {
        // A pop is dispatched, then animated: only a page still displayed after both has stayed.
        await Task.Delay(1000, TestContext.Current.CancellationToken);

        (await App.FindElementAsync(marker)).Should().NotBeNull(because);
        await App.WaitForSettledDisplayAsync(marker, TimeSpan.FromSeconds(2));
    }

    private async Task AssertPagePoppedAsync(string marker)
    {
        await App.WaitForElementGoneAsync(marker);
        await App.WaitForSettledDisplayAsync(_home);
    }

    // ───────────────────────── Android: the foreign popup ─────────────────────────

    [Fact]
    public async Task PredictiveBackOverAForeignPopupClosesItAndKeepsThePage()
    {
        Assert.SkipUnless(await App.IsAndroidGestureNavigationAsync(), "Predictive back needs Android gesture navigation.");

        var rest = await PushAsync("ForeignPushDetail", _detail);
        await OpenForeignPopupAsync("ForeignDetail");

        // Mid-gesture: the page under the popup must not start to move.
        await App.PredictiveBackHoldAsync();
        await Task.Delay(300, TestContext.Current.CancellationToken);
        (await App.GetBoundsAsync(_detail)).X.Should().BeApproximately(rest.X, 1, "the page must not be scrubbed while interactive back is disabled");
        await App.PredictiveBackReleaseAsync(commit: true);

        await App.WaitForTextAsync("ForeignHomePopupState", "popup:closed");
        await App.WaitForTextAsync("ForeignHomeHookState", "hook:calls=1,handled=1");
        await AssertPageStaysAsync(_detail, "the back gesture that closed the popup must not pop the page under it");

        // With the popup gone the same gesture is a page-back again, preview included.
        await App.WaitForTextAsync("ForeignHomeGateState", "gate:on");
        await App.PredictiveBackHoldAsync();
        await App.WaitForBoundsAsync(_detail, b => b.X > rest.X + 10, TimeSpan.FromSeconds(3));
        await App.PredictiveBackReleaseAsync(commit: true);
        await AssertPagePoppedAsync(_detail);
    }

    [Fact]
    public async Task SystemBackOverAForeignPopupClosesItAndKeepsThePage()
    {
        Assert.SkipUnless(await IsAndroidAsync(), "The system back button is an Android channel.");

        await PushAsync("ForeignPushDetail", _detail);
        await OpenForeignPopupAsync("ForeignDetail");

        await App.SystemBackAsync();

        await App.WaitForTextAsync("ForeignHomePopupState", "popup:closed");
        await App.WaitForTextAsync("ForeignHomeHookState", "hook:calls=1,handled=1");
        await AssertPageStaysAsync(_detail, "a back press the app's hook handled must not also pop the page");

        await App.SystemBackAsync();
        await AssertPagePoppedAsync(_detail);
    }

    [Fact]
    public async Task SystemBackOverAForeignPopupAtARootPageClosesItAndKeepsTheApp()
    {
        Assert.SkipUnless(await IsAndroidAsync(), "The system back button is an Android channel.");

        // Nothing of the scaffold's to pop at a root page: the app's hook is all that stands
        // between this press and the app leaving — the reason the scaffold keeps claiming back
        // at root pages for as long as the app has hooks.
        await App.TapAsync("ForeignHomeOpenPopup");
        await App.WaitForTextAsync("ForeignHomePopupState", "popup:open");
        await App.WaitForTextAsync("ForeignHomeGateState", "gate:off");

        try
        {
            await App.SystemBackAsync();

            await App.WaitForTextAsync("ForeignHomePopupState", "popup:closed");
            await App.WaitForTextAsync("ForeignHomeHookState", "hook:calls=1,handled=1");

            await Task.Delay(500, TestContext.Current.CancellationToken);
            (await App.IsAndroidAppInForegroundAsync()).Should().BeTrue("a back press the app's hook handled must not leave the app");
            await App.WaitForSettledDisplayAsync(_home);
        }
        finally
        {
            // An activity that was finished would take every later test down with it.
            if (!await App.IsAndroidAppInForegroundAsync())
            {
                await App.RestartAppAsync();
            }
        }
    }

    [Fact]
    public async Task BackHandledByTheHookNeverReachesTheLeavingGuard()
    {
        Assert.SkipUnless(await IsAndroidAsync(), "The system back button is an Android channel.");

        await PushAsync("ForeignPushGuardedDetail", _guarded);
        await OpenForeignPopupAsync("ForeignGuarded");

        await App.SystemBackAsync();

        await App.WaitForTextAsync("ForeignHomePopupState", "popup:closed");
        await AssertPageStaysAsync(_guarded, "a back press the app's hook handled must not also pop the page");

        // A handled back is not a leave request: the engine must not even have been asked.
        (await App.WaitForElementAsync("ForeignHomeGuardState")).Text.Should().Be("guard:calls=0");

        await App.SystemBackAsync();
        await AssertPagePoppedAsync(_guarded);
        await App.WaitForTextAsync("ForeignHomeGuardState", "guard:calls=1");
    }

    // ───────────────────────── Android: the switch on its own ─────────────────────────

    [Fact]
    public async Task DisablingInteractiveBackHoldsThePreviewButNotBackItself()
    {
        Assert.SkipUnless(await App.IsAndroidGestureNavigationAsync(), "Predictive back needs Android gesture navigation.");

        var rest = await PushAsync("ForeignPushDetail", _detail);
        await App.TapAsync("ForeignDetailDisableInteractiveBack");
        await App.WaitForTextAsync("ForeignHomeGateState", "gate:off");

        await App.PredictiveBackHoldAsync();
        await Task.Delay(300, TestContext.Current.CancellationToken);
        (await App.GetBoundsAsync(_detail)).X.Should().BeApproximately(rest.X, 1, "the page must not be scrubbed while interactive back is disabled");

        // Nothing handles this press, so the completed gesture is a plain back: the page pops.
        await App.PredictiveBackReleaseAsync(commit: true);
        await AssertPagePoppedAsync(_detail);
        await App.WaitForTextAsync("ForeignHomeHookState", "hook:calls=1,handled=0");
    }

    [Fact]
    public async Task DisablingInteractiveBackMidScrubSendsThePageBackToRest()
    {
        Assert.SkipUnless(await App.IsAndroidGestureNavigationAsync(), "Predictive back needs Android gesture navigation.");

        var rest = await PushAsync("ForeignPushDetail", _detail);

        await App.PredictiveBackHoldAsync();
        await App.WaitForBoundsAsync(_detail, b => b.X > rest.X + 10, TimeSpan.FromSeconds(3));

        // The finger is still down: the agent's tap is in-process and does not disturb it.
        await App.TapAsync("ForeignDetailDisableInteractiveBack");
        await App.WaitForBoundsAsync(_detail, b => Math.Abs(b.X - rest.X) <= 1, TimeSpan.FromSeconds(3));

        await App.PredictiveBackReleaseAsync(commit: false);
        await AssertPageStaysAsync(_detail, "a cancelled gesture pops nothing");
    }

    [Fact]
    public async Task ScaffoldPopupOpenedMidScrubTakesBackOver()
    {
        Assert.SkipUnless(await App.IsAndroidGestureNavigationAsync(), "Predictive back needs Android gesture navigation.");

        var rest = await PushAsync("ForeignPushDetail", _detail);

        await App.PredictiveBackHoldAsync();
        await App.WaitForBoundsAsync(_detail, b => b.X > rest.X + 10, TimeSpan.FromSeconds(3));

        await App.TapAsync("ForeignDetailShowScaffoldPopup");
        await App.WaitForTextAsync("ForeignHomeScaffoldPopupState", "scaffoldpopup:open");
        await App.WaitForBoundsAsync(_detail, b => Math.Abs(b.X - rest.X) <= 1, TimeSpan.FromSeconds(3));

        // The gesture completes over an open overlay: it dismisses the overlay, not the page.
        await App.PredictiveBackReleaseAsync(commit: true);
        await App.WaitForTextAsync("ForeignHomeScaffoldPopupState", "scaffoldpopup:closed");
        await AssertPageStaysAsync(_detail, "back belongs to the overlay that opened under the gesture");
    }

    // ───────────────────────── iOS: the edge-swipe pop ─────────────────────────

    [Fact]
    public async Task EdgeSwipeDoesNothingWhileInteractiveBackIsDisabled()
    {
        Assert.SkipUnless(await App.IsAppleAsync(), "The interactive pop is driven by a simulator edge swipe.");

        var rest = await PushAsync("ForeignPushDetail", _detail);
        await App.TapAsync("ForeignDetailDisableInteractiveBack");
        await App.WaitForTextAsync("ForeignHomeGateState", "gate:off");

        var gesture = await App.BeginAppleEdgeSwipeBackAsync(durationSeconds: 1.5);
        await Task.Delay(700, TestContext.Current.CancellationToken);
        (await App.GetBoundsAsync(_detail)).X.Should().BeApproximately(rest.X, 1, "the page must not be scrubbed while interactive back is disabled");
        await gesture;
        await AssertPageStaysAsync(_detail, "the edge swipe must not pop while interactive back is disabled");

        // Back on: the very same swipe pops.
        await App.TapAsync("ForeignDetailEnableInteractiveBack");
        await App.WaitForTextAsync("ForeignHomeGateState", "gate:on");
        await await App.BeginAppleEdgeSwipeBackAsync(durationSeconds: 1.5);
        await AssertPagePoppedAsync(_detail);
    }

    [Fact]
    public async Task EdgeSwipeIsCancelledWhenInteractiveBackIsDisabledMidSwipe()
    {
        Assert.SkipUnless(await App.IsAppleAsync(), "The interactive pop is driven by a simulator edge swipe.");

        var rest = await PushAsync("ForeignPushDetail", _detail);

        var gesture = await App.BeginAppleEdgeSwipeBackAsync();
        await App.WaitForBoundsAsync(_detail, b => b.X > rest.X + 10, TimeSpan.FromSeconds(3));

        await App.TapAsync("ForeignDetailDisableInteractiveBack");
        await gesture;

        await AssertPageStaysAsync(_detail, "the swipe was cancelled under the finger and must not pop");
        (await App.WaitForStableBoundsAsync(_detail)).X.Should().BeApproximately(rest.X, 1, "the page must be back at rest");
    }

    [Fact]
    public async Task EdgeSwipeIsCancelledWhenAScaffoldPopupOpensMidSwipe()
    {
        Assert.SkipUnless(await App.IsAppleAsync(), "The interactive pop is driven by a simulator edge swipe.");

        var rest = await PushAsync("ForeignPushDetail", _detail);

        var gesture = await App.BeginAppleEdgeSwipeBackAsync();
        await App.WaitForBoundsAsync(_detail, b => b.X > rest.X + 10, TimeSpan.FromSeconds(3));

        await App.TapAsync("ForeignDetailShowScaffoldPopup");
        await App.WaitForTextAsync("ForeignHomeScaffoldPopupState", "scaffoldpopup:open");
        await gesture;

        await AssertPageStaysAsync(_detail, "back belongs to the overlay that opened under the swipe");
        (await App.WaitForElementAsync("ForeignHomeScaffoldPopupState")).Text.Should().Be("scaffoldpopup:open", "the swipe must not have dismissed anything either");
    }
}
