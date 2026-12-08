using FluentAssertions;
using Nalu.Maui.UITests.Infrastructure;
using Xunit;

namespace Nalu.Maui.UITests.Tests;

/// <summary>
/// Who owns Android system back at a ROOT page, against the "Scaffold Root Back Tests" harness.
/// With nothing of its own to consume (no pushed page, no overlay) and nothing of the app's to
/// serve (a back hook, or a Scaffold subclass overriding <c>OnBackButtonPressed</c>), the Scaffold
/// must not claim back at all: only then does the platform own it, and only then can the system
/// play its back-to-home preview under the gesture.
/// </summary>
/// <remarks>
/// The witness is the activity's back dispatcher itself ("any enabled callback?" — the condition
/// AndroidX registers its platform callback on), read in-app by the harness, plus the window's
/// own account of who gets the next back press.
/// <para>
/// .NET MAUI registers an <c>AndroidLifecycle.OnBackPressed</c> delegate of its own in every app.
/// It is not an app hook, and counting it as one kept the Scaffold's callback enabled everywhere.
/// </para>
/// <para>
/// App hooks cannot be unregistered, and other harnesses add theirs when they open: every test
/// here starts by making sure the process has none, restarting the app when it does.
/// </para>
/// <para>
/// A back press at a root page can take the app away, and an activity that was FINISHED takes
/// every later test down with it: the tests that press back there and expect to stay restart the
/// app when it left anyway (<see cref="RestartIfTheAppLeftAsync"/>).
/// </para>
/// </remarks>
public class ScaffoldRootBackChromeTests(NaluApp app) : BaseUiTest(app), IAsyncLifetime
{
    private const string _pageName = "Scaffold Root Back Tests";
    private const string _overridePageName = "Scaffold Root Back Override Tests";
    private const string _tabsPageName = "Scaffold Root Back Tabs Tests";
    private const string _home = "RootBackHomePage";
    private const string _detail = "RootBackDetailPage";
    private const string _other = "RootBackOtherPage";
    private const string _callbacks = "RootBackCallbackState";
    private const string _delegates = "RootBackDelegateState";
    private const string _overlay = "RootBackOverlayState";

    private bool _isAndroid;

    public async ValueTask InitializeAsync()
    {
        _isAndroid = (await App.GetPlatformAsync()).Contains("android", StringComparison.OrdinalIgnoreCase);

        if (!_isAndroid)
        {
            return;
        }

        await OpenHarnessAsync();

        if (await App.GetPropertyAsync(_delegates, "Text") != "appdelegates:0")
        {
            await App.RestartAppAsync();
            await OpenHarnessAsync();
            await App.WaitForTextAsync(_delegates, "appdelegates:0");
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_isAndroid)
        {
            await App.ResetAsync();
        }
    }

    private async Task OpenHarnessAsync(string pageName = _pageName)
    {
        await App.OpenTestPageAsync(pageName);
        await App.WaitForSettledDisplayAsync(_home);
    }

    private void SkipUnlessAndroid() => Assert.SkipUnless(_isAndroid, "System back and its dispatcher are Android concepts.");

    /// <summary>The app must still be the one on screen well after a back press would have taken it away.</summary>
    private async Task AssertAppStaysAsync(string because)
    {
        await Task.Delay(500, TestContext.Current.CancellationToken);
        (await App.IsAndroidAppInForegroundAsync()).Should().BeTrue(because);
    }

    /// <summary>For a <c>finally</c>: a fresh start is the one state every later test can rely on.</summary>
    private async Task RestartIfTheAppLeftAsync()
    {
        if (!await App.IsAndroidAppInForegroundAsync())
        {
            await App.RestartAppAsync();
        }
    }

    /// <summary>The system's side of "nothing in the app claims back": the next press belongs to the activity's built-in callback.</summary>
    private async Task AssertThePlatformOwnsBackAsync(string because)
    {
        await App.WaitForTextAsync(_callbacks, "callbacks:disabled");

        // What the back-to-home preview is played for. Not every platform version prints it.
        if (await App.GetAndroidTopBackCallbackAsync() is { } topCallback)
        {
            topCallback.Should().StartWith("android.app.Activity", because);
        }
    }

    // ───────────────────────── root pages, pushed pages ─────────────────────────

    [Fact]
    public async Task RootPageLeavesSystemBackToThePlatform()
    {
        SkipUnlessAndroid();

        await AssertThePlatformOwnsBackAsync("at a root page nothing in the app may claim system back");
    }

    [Fact]
    public async Task PushedPageTakesSystemBackAndReturnsItOnPop()
    {
        SkipUnlessAndroid();

        await App.TapAsync("RootBackPushDetail");
        await App.WaitForSettledDisplayAsync(_detail);
        await App.WaitForTextAsync(_callbacks, "callbacks:enabled");

        await App.SystemBackAsync();
        await App.WaitForElementGoneAsync(_detail);
        await App.WaitForSettledDisplayAsync(_home);

        await App.WaitForTextAsync(_callbacks, "callbacks:disabled");
    }

    [Fact]
    public async Task BackAtRootLeavesTheApp()
    {
        SkipUnlessAndroid();

        await App.WaitForTextAsync(_callbacks, "callbacks:disabled");

        await App.SystemBackAsync();

        try
        {
            await App.WaitForAndroidAppBackgroundedAsync();
        }
        finally
        {
            // What "left" does to the activity is Android's call, and not always the same one: an
            // app started through adb — every run of this suite — gets it FINISHED, not parked,
            // and relaunching while it is still being torn down trips MAUI's one-window check.
            // A fresh start is the one state every later test can rely on.
            await App.RestartAppAsync();
        }
    }

    // ───────────────────────── the scaffold's own overlays ─────────────────────────

    [Theory]
    [InlineData("Popup")]
    [InlineData("BottomSheet")]
    [InlineData("Flyout")]
    public async Task OverlayAtRootTakesSystemBackAndReturnsItOnClose(string kind)
    {
        SkipUnlessAndroid();

        await App.TapAsync($"RootBackShow{kind}");
        await App.WaitForTextAsync(_overlay, "overlay:open");
        await App.WaitForTextAsync(_callbacks, "callbacks:enabled");

        try
        {
            await App.SystemBackAsync();
            await App.WaitForTextAsync(_overlay, "overlay:closed");

            await App.WaitForTextAsync(_callbacks, "callbacks:disabled");
            await AssertAppStaysAsync("the press that closed the overlay must not also leave the app");
        }
        finally
        {
            await RestartIfTheAppLeftAsync();
        }
    }

    [Theory]
    [InlineData("Popup")]
    [InlineData("BottomSheet")]
    [InlineData("Flyout")]
    public async Task OverlayClosedWithoutBackReturnsBackToThePlatform(string kind)
    {
        SkipUnlessAndroid();

        await App.TapAsync($"RootBackShow{kind}");
        await App.WaitForTextAsync(_overlay, "overlay:open");
        await App.WaitForTextAsync(_callbacks, "callbacks:enabled");

        // Closed by the app, not by a back press: the scaffold must let go of back all the same.
        await App.TapAsync("RootBackCloseOverlay");
        await App.WaitForTextAsync(_overlay, "overlay:closed");

        await AssertThePlatformOwnsBackAsync("with the overlay gone nothing in the app may claim system back");
    }

    // ───────────────────────── tabs ─────────────────────────

    [Fact]
    public async Task BackOwnershipFollowsTheTabOnScreen()
    {
        SkipUnlessAndroid();

        await OpenHarnessAsync(_tabsPageName);
        await App.WaitForTextAsync(_callbacks, "callbacks:disabled");

        await App.TapAsync("RootBackPushDetail");
        await App.WaitForSettledDisplayAsync(_detail);
        await App.WaitForTextAsync(_callbacks, "callbacks:enabled");

        // The other tab rests at its root: the page the first one still has pushed is not on
        // screen, and must not keep back claimed from there.
        await App.TapAsync("RootBackTabTwoTabBarButton");
        await App.WaitForSettledDisplayAsync(_other);
        await App.WaitForTextAsync("RootBackOtherCallbackState", "callbacks:disabled");

        // Back on the first tab its pushed page is on screen again, and so is the claim.
        await App.TapAsync("RootBackTabOneTabBarButton");
        await App.WaitForSettledDisplayAsync(_detail);
        await App.WaitForTextAsync(_callbacks, "callbacks:enabled");

        await App.SystemBackAsync();
        await App.WaitForElementGoneAsync(_detail);
        await App.WaitForSettledDisplayAsync(_home);
        await App.WaitForTextAsync(_callbacks, "callbacks:disabled");
    }

    // ───────────────────────── the activity stopping and starting ─────────────────────────

    [Fact]
    public async Task BackOwnershipSurvivesBackgroundAndForeground()
    {
        SkipUnlessAndroid();

        // AndroidX drops lifecycle-bound callbacks when the activity stops and adds them back
        // when it starts: whatever comes back must be what was there.
        await App.WaitForTextAsync(_callbacks, "callbacks:disabled");

        await App.BackgroundAppAsync();
        await App.ForegroundAppAsync();
        await App.WaitForSettledDisplayAsync(_home);
        await AssertThePlatformOwnsBackAsync("a root page still claims nothing after the app came back");

        await App.TapAsync("RootBackPushDetail");
        await App.WaitForSettledDisplayAsync(_detail);
        await App.WaitForTextAsync(_callbacks, "callbacks:enabled");

        await App.BackgroundAppAsync();
        await App.ForegroundAppAsync();
        await App.WaitForSettledDisplayAsync(_detail);
        await App.WaitForTextAsync(_callbacks, "callbacks:enabled");

        await App.SystemBackAsync();
        await App.WaitForElementGoneAsync(_detail);
        await App.WaitForSettledDisplayAsync(_home);
        await App.WaitForTextAsync(_callbacks, "callbacks:disabled");
    }

    // ───────────────────────── a navigation landing under the gesture ─────────────────────────

    [Fact]
    public async Task PagePoppedByCodeDuringABackScrubLandsAtRest()
    {
        Assert.SkipUnless(await App.IsAndroidGestureNavigationAsync(), "Predictive back needs Android gesture navigation.");

        var homeRest = await App.WaitForStableBoundsAsync(_home);

        await App.TapAsync("RootBackPushDetail");
        await App.WaitForSettledDisplayAsync(_detail);
        var detailRest = await App.WaitForStableBoundsAsync(_detail);

        var released = false;
        await App.PredictiveBackHoldAsync();

        try
        {
            await App.WaitForBoundsAsync(_detail, b => b.X > detailRest.X + 10, TimeSpan.FromSeconds(3));

            // The app pops the page itself while the finger is still scrubbing it away (a save
            // completing, say). The agent's tap is in-process and does not disturb the finger.
            // The pop lands on a ROOT page, so the scaffold lets go of back in the middle of a
            // gesture that is still its own.
            await App.TapAsync("RootBackDetailPop");
            await App.WaitForElementGoneAsync(_detail);
            await App.WaitForSettledDisplayAsync(_home);

            // The root was the gesture's peek a moment ago: it must be home, not parked mid-way.
            (await App.WaitForStableBoundsAsync(_home)).X.Should().BeApproximately(homeRest.X, 1, "the revealed page must be left at rest");
            await App.WaitForTextAsync(_callbacks, "callbacks:disabled");

            // The finger lets go where it would have committed. That back was for a page that is
            // already gone: it must not take the app with it.
            await App.PredictiveBackReleaseAsync(commit: true);
            released = true;

            await AssertAppStaysAsync("a back gesture started on a page the app popped meanwhile must not leave the app");
            await App.WaitForSettledDisplayAsync(_home);

            // ...and nothing is left behind: navigation and back work as before.
            await App.TapAsync("RootBackPushDetail");
            await App.WaitForSettledDisplayAsync(_detail);
            await App.SystemBackAsync();
            await App.WaitForElementGoneAsync(_detail);
            await App.WaitForSettledDisplayAsync(_home);
        }
        finally
        {
            if (!released)
            {
                await App.PredictiveBackReleaseAsync(commit: false);
            }

            await RestartIfTheAppLeftAsync();
        }
    }

    // ───────────────────────── an app back hook ─────────────────────────

    [Fact]
    public async Task AppBackHookIsServedAtRoot()
    {
        SkipUnlessAndroid();

        // An app hook is owed every back press, root pages included — and the scaffold is the one
        // that calls it. It reads the registry once, so the harness is reopened to pick it up.
        await App.TapAsync("RootBackRegisterHook");
        await App.WaitForTextAsync(_delegates, "appdelegates:1");
        await OpenHarnessAsync();

        await App.WaitForTextAsync(_callbacks, "callbacks:enabled");

        try
        {
            // The hook takes the press: it must get it, and the app must stay.
            await App.TapAsync("RootBackConsumeNext");
            await App.SystemBackAsync();

            await App.WaitForTextAsync("RootBackHookState", "hook:calls=1,consumed=1");
            await AssertAppStaysAsync("a press the app's hook consumed must not leave the app");
            await App.WaitForSettledDisplayAsync(_home);
        }
        finally
        {
            await RestartIfTheAppLeftAsync();
        }
    }

    [Fact]
    public async Task BackTheAppHookLetsThroughLeavesTheAppAndAsksItOnce()
    {
        SkipUnlessAndroid();

        await App.TapAsync("RootBackRegisterHook");
        await App.WaitForTextAsync(_delegates, "appdelegates:1");
        await OpenHarnessAsync();
        await App.WaitForTextAsync(_callbacks, "callbacks:enabled");

        // Claimed, offered to the hook, declined: the press must still reach the platform.
        await App.SystemBackAsync();

        try
        {
            await App.WaitForAndroidAppBackgroundedAsync();
        }
        finally
        {
            // Same as BackAtRootLeavesTheApp: a fresh start is the one state later tests can rely on.
            await App.RestartAppAsync();
        }

        // One press, one question. Whatever else claims back under the scaffold's callback gets
        // the press next — and .NET MAUI's own callback, when it is on, asks every hook again.
        await OpenHarnessAsync();
        await App.WaitForTextAsync("RootBackPreviousHookState", "hook:calls=1,consumed=0");
    }

    // ───────────────────────── a Scaffold subclass overriding OnBackButtonPressed ─────────────────────────

    [Fact]
    public async Task ScaffoldOverridingBackIsServedAtRoot()
    {
        SkipUnlessAndroid();

        // The other way an app intercepts back (an exit confirmation, say). The override is only
        // reached through the scaffold's own callback, so the scaffold must keep claiming back
        // at root for it — with no hook in the process, the override is the only reason it does.
        await OpenHarnessAsync(_overridePageName);
        await App.WaitForTextAsync(_delegates, "appdelegates:0");
        await App.WaitForTextAsync(_callbacks, "callbacks:enabled");

        try
        {
            // The override takes the press: it must get it, and the app must stay.
            await App.TapAsync("RootBackConsumeNext");
            await App.SystemBackAsync();

            await App.WaitForTextAsync("RootBackOverrideState", "override:calls=1,consumed=1");
            await AssertAppStaysAsync("a press the scaffold's override consumed must not leave the app");
            await App.WaitForSettledDisplayAsync(_home);
        }
        finally
        {
            await RestartIfTheAppLeftAsync();
        }
    }

    [Fact]
    public async Task BackTheOverrideLetsThroughLeavesTheAppAndAsksItOnce()
    {
        SkipUnlessAndroid();

        await OpenHarnessAsync(_overridePageName);
        await App.WaitForTextAsync(_callbacks, "callbacks:enabled");

        // Claimed, offered to the override, declined: the press must still reach the platform.
        await App.SystemBackAsync();

        try
        {
            await App.WaitForAndroidAppBackgroundedAsync();
        }
        finally
        {
            // Same as BackAtRootLeavesTheApp: a fresh start is the one state later tests can rely on.
            await App.RestartAppAsync();
        }

        // One press, one question: .NET MAUI 10.0.110+ claims back for an overriding page too,
        // and would ask the override again if the scaffold had already asked it itself. An
        // "again to leave" that disarms on its second press would then never let the app go.
        await OpenHarnessAsync(_overridePageName);
        await App.WaitForTextAsync("RootBackPreviousOverrideState", "override:calls=1,consumed=0");
    }
}
