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
/// </remarks>
public class ScaffoldRootBackChromeTests(NaluApp app) : BaseUiTest(app), IAsyncLifetime
{
    private const string _pageName = "Scaffold Root Back Tests";
    private const string _overridePageName = "Scaffold Root Back Override Tests";
    private const string _home = "RootBackHomePage";
    private const string _detail = "RootBackDetailPage";
    private const string _callbacks = "RootBackCallbackState";
    private const string _delegates = "RootBackDelegateState";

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

    [Fact]
    public async Task RootPageLeavesSystemBackToThePlatform()
    {
        SkipUnlessAndroid();

        await App.WaitForTextAsync(_callbacks, "callbacks:disabled");

        // The system's side of the same fact: the next back press belongs to the activity's
        // built-in callback, which is what the back-to-home preview is played for.
        if (await App.GetAndroidTopBackCallbackAsync() is { } topCallback)
        {
            topCallback.Should().StartWith("android.app.Activity", "at a root page nothing in the app may claim system back");
        }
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
    public async Task ScaffoldOverlayTakesSystemBackAtRootAndReturnsItOnClose()
    {
        SkipUnlessAndroid();

        await App.TapAsync("RootBackShowScaffoldPopup");
        await App.WaitForTextAsync("RootBackPopupState", "scaffoldpopup:open");
        await App.WaitForTextAsync(_callbacks, "callbacks:enabled");

        await App.SystemBackAsync();
        await App.WaitForTextAsync("RootBackPopupState", "scaffoldpopup:closed");

        await App.WaitForTextAsync(_callbacks, "callbacks:disabled");
        (await App.IsAndroidAppInForegroundAsync()).Should().BeTrue("the press that closed the popup must not also leave the app");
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

        // The hook takes the press: it must get it, and the app must stay.
        await App.TapAsync("RootBackConsumeNext");
        await App.SystemBackAsync();

        await App.WaitForTextAsync("RootBackHookState", "hook:calls=1,consumed=1");
        await Task.Delay(500, TestContext.Current.CancellationToken);
        (await App.IsAndroidAppInForegroundAsync()).Should().BeTrue("a press the app's hook consumed must not leave the app");
        await App.WaitForSettledDisplayAsync(_home);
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

        // The override takes the press: it must get it, and the app must stay.
        await App.TapAsync("RootBackConsumeNext");
        await App.SystemBackAsync();

        await App.WaitForTextAsync("RootBackOverrideState", "override:calls=1,consumed=1");
        await Task.Delay(500, TestContext.Current.CancellationToken);
        (await App.IsAndroidAppInForegroundAsync()).Should().BeTrue("a press the scaffold's override consumed must not leave the app");
        await App.WaitForSettledDisplayAsync(_home);
    }

    [Fact]
    public async Task BackTheOverrideLetsThroughStillLeavesTheApp()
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
    }
}
