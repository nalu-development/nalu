using AndroidX.Activity;
using AndroidX.AppCompat.App;
using Microsoft.Maui.LifecycleEvents;
using Nalu.Internals;

namespace Nalu;

public partial class Scaffold
{
    private ScaffoldBackCallback? _backCallback;
    private bool _backCallbackRegistered;
    private bool? _hasAppBackPressedDelegates;
    private bool? _overridesBackButtonPressed;
    private bool _pumpingBackDelegates;

    /// <summary>
    /// Whether the APP registered <see cref="AndroidLifecycle.OnBackPressed"/> lifecycle
    /// delegates (popup frameworks and other libraries hook back this way). Read once: apps
    /// register them at builder time.
    /// </summary>
    /// <remarks>
    /// "The app" excludes .NET MAUI: it registers a delegate of its own in EVERY app (the one that
    /// forwards the press to the window, see <see cref="OnBackButtonPressed"/>), so "is anything
    /// registered" is always true and says nothing. That delegate is told apart by where it is
    /// declared — MAUI's core assembly, the one the lifecycle service itself lives in. It has
    /// nothing to do at a root page, where the window hands the press to this scaffold and the
    /// scaffold has nothing to pop — unless the app took that method over, see
    /// <see cref="OverridesBackButtonPressed"/>.
    /// </remarks>
    private bool HasAppBackPressedLifecycleDelegates
        => _hasAppBackPressedDelegates ??= FindAppBackPressedLifecycleDelegate();

    /// <summary>
    /// Whether this scaffold's own type overrides <see cref="OnBackButtonPressed"/>: the app
    /// intercepting back on the scaffold itself — an exit confirmation at a root page, say. That
    /// override is only ever reached through MAUI's delegate, which only this scaffold's callback
    /// pumps: like an app delegate, it is owed the press at root pages too.
    /// </summary>
    /// <remarks>
    /// Asked of a delegate rather than of the type: binding one to a virtual method resolves the
    /// most derived override, with no reflection over a type the trimmer knows nothing about.
    /// </remarks>
    private bool OverridesBackButtonPressed
        => _overridesBackButtonPressed ??= new Func<bool>(OnBackButtonPressed).Method.DeclaringType != typeof(Scaffold);

    private static bool FindAppBackPressedLifecycleDelegate()
    {
        if (IPlatformApplication.Current?.Services?.GetService<ILifecycleEventService>() is not { } lifecycle)
        {
            return false;
        }

        var maui = typeof(ILifecycleEventService).Assembly;

        foreach (var del in lifecycle.GetEventDelegates<AndroidLifecycle.OnBackPressed>(nameof(AndroidLifecycle.OnBackPressed)))
        {
            if (del.Method.Module.Assembly != maui)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Gives the app's <see cref="AndroidLifecycle.OnBackPressed"/> delegates the same
    /// first-chance MAUI's own activity gives them (OR-ing their handled results), because
    /// under the Scaffold MAUI's callback — the only other caller of those delegates — is
    /// permanently disabled (its window reports CanConsumeBackNavigation=false for non-Shell
    /// content). Without this, libraries that close their popups from that hook never hear
    /// about back at all on predictive-back devices, where the legacy KEYCODE_BACK path that
    /// used to reach them no longer exists.
    /// </summary>
    private bool InvokeBackPressedLifecycleDelegates()
    {
        if (_backCallback is null)
        {
            return false;
        }

        var lifecycle = IPlatformApplication.Current?.Services?.GetService<ILifecycleEventService>();

        if (lifecycle is null)
        {
            return false;
        }

        var handled = false;

        // One of these delegates is MAUI's own (every MAUI app has it): it forwards the press to
        // the window, which hands it to this very page — see OnBackButtonPressed. That channel
        // stands down for the span of the pump, so "handled" only ever means that somebody ELSE
        // consumed the press; what the scaffold does about it is decided after, by the caller.
        _pumpingBackDelegates = true;

        try
        {
            foreach (var del in lifecycle.GetEventDelegates<AndroidLifecycle.OnBackPressed>(nameof(AndroidLifecycle.OnBackPressed)))
            {
                handled = del(_backCallback.Activity) || handled;
            }
        }
        finally
        {
            _pumpingBackDelegates = false;
        }

        return handled;
    }

    /// <summary>
    /// Registers the system-back handler on the activity's OnBackPressedDispatcher.
    /// This is the only reliable back channel on modern Android (predictive-back enforcement,
    /// targetSdk 36+, ignores the legacy KEYCODE_BACK path entirely), and the base predictive
    /// back integration builds on: <see cref="OnBackPressedCallback.Enabled"/> mirrors whether
    /// the Scaffold can pop, so the system's back-to-home preview still works at root pages.
    /// </summary>
    /// <remarks>
    /// ORDERING CONTRACT. The dispatcher delivers back events — including the predictive
    /// Started/Progressed stream — to the topmost ENABLED callback only, and the ecosystem
    /// plants Pressed-only callbacks above ours at unpredictable times: MAUI's own callback
    /// re-adds itself on every ON_START, and third-party libraries (measured in the field with
    /// DevExpress popups) keep a PERMANENTLY ENABLED callback registered that swallows the
    /// predictive stream in its empty Started/Progressed defaults and re-dispatches Pressed
    /// down the chain — the page still pops, the scrub silently never runs. Top position is
    /// therefore ASSERTED, not assumed: on every presentation sync and on every
    /// disabled→enabled transition, <see cref="AssertBackCallbackOnTop"/> re-adds ours last.
    /// Every add is LIFECYCLE-aware (activity as owner), which also moves our lifecycle
    /// observer to the end of the observer list — so on each ON_START androidx itself re-adds
    /// ours after everyone else's, keeping it topmost across background/foreground with no
    /// extra machinery. The first add is deferred by one frame so MAUI's OnCreate registration
    /// exists to be ordered after. Cooperation with other callbacks is preserved by Enabled —
    /// while the Scaffold has nothing to consume, the dispatcher falls straight through.
    /// </remarks>
    internal void EnsureBackCallback(AppCompatActivity activity)
    {
        if (_backCallback is null || !ReferenceEquals(_backCallback.Activity, activity))
        {
            TearDownBackCallback();
            _backCallback = new ScaffoldBackCallback(this, activity);
        }

        if (!_backCallbackRegistered)
        {
            var callback = _backCallback;

            // Retried on every sync until it lands (the guards make it idempotent); the
            // one-frame gap is unreachable by a human back press.
            activity.Window?.DecorView?.Post(() =>
                {
                    if (!_backCallbackRegistered && ReferenceEquals(_backCallback, callback))
                    {
                        activity.OnBackPressedDispatcher.AddCallback(activity, callback);
                        _backCallbackRegistered = true;
                    }
                }
            );
        }
        else
        {
            // Every sync re-asserts: a callback registered by a library since the last
            // navigation (popup services initialize lazily) would otherwise sit above ours.
            AssertBackCallbackOnTop();
        }

        UpdateBackCallbackEnabled();
    }

    /// <summary>
    /// Re-evaluates whether the scaffold consumes system back: only while the current stack has
    /// pushed pages, an overlay is presented, or the app has something of its own to be served
    /// (back delegates, or an override of <see cref="OnBackButtonPressed"/>). At a root page
    /// with none of those the callback stays disabled so the platform default applies —
    /// the app backgrounds with the native predictive back-to-home preview intact, and back
    /// events flow to whatever other callbacks the app registered.
    /// </summary>
    internal void UpdateBackCallbackEnabled()
    {
        if (_backCallback is null)
        {
            return;
        }

        var wasEnabled = _backCallback.Enabled;

        // The app's delegates keep the callback enabled even at rest: the scaffold is the only one
        // calling them (see InvokeBackPressedLifecycleDelegates), and what they are for — a popup
        // the scaffold cannot see, say — is as likely to be up over a root page as over any other.
        // The price is the native back-to-home preview, so it is paid for the APP's delegates
        // only: MAUI's built-in one must not count, or no root page would ever get the preview.
        // A scaffold subclass overriding OnBackButtonPressed is the app asking for back just the
        // same, by the other door.
        var enabled = HasPushedPages()
                      || Presenter is { HasOverlay: true }
                      || HasAppBackPressedLifecycleDelegates
                      || OverridesBackButtonPressed;
        _backCallback.Enabled = enabled;

        // Overlay presentations reach this WITHOUT a sync: the moment we start consuming back
        // is exactly when top position starts mattering.
        if (enabled && !wasEnabled)
        {
            AssertBackCallbackOnTop();
        }
    }

    /// <summary>
    /// Moves our callback to the top of the dispatcher (last position): remove + lifecycle-aware
    /// re-add is the ordering primitive, and it refreshes our ON_START observer position too
    /// (see the ordering contract on <see cref="EnsureBackCallback"/>). Enabled is untouched by
    /// either call. Skipped while a scrub is in flight — removing the in-progress callback
    /// would cancel the gesture mid-preview.
    /// </summary>
    internal void AssertBackCallbackOnTop()
    {
        if (_backCallback is null || !_backCallbackRegistered || Presenter is ScaffoldPresenter { HasBackPreview: true })
        {
            return;
        }

        _backCallback.Remove();
        _backCallback.Activity.OnBackPressedDispatcher.AddCallback(_backCallback.Activity, _backCallback);
    }

    internal void TearDownBackCallback()
    {
        _backCallback?.Remove();
        _backCallback = null;
        _backCallbackRegistered = false;
    }

    private bool HasPushedPages()
        => (Proxy?.CurrentItem.CurrentSection as ScaffoldRootProxy)?.Root.NavigationStack.PushedPages.Count > 0;

    internal void HandleSystemBack()
    {
        // A predictive-back preview in flight is a page-back the user ALREADY committed to with
        // the gesture — it takes priority over every other concern, and deliberately does NOT
        // consult the lifecycle delegates below: by the time the system reports the commit the
        // page is most of the way out, and a delegate consuming the press there could only snap
        // it back. Nothing should need to. A preview only ever starts for an unguarded page
        // (ILeavingGuard pages never preview), with no Nalu overlay open (StartBackPreview bails
        // on HasOverlay) and with IsInteractiveBackEnabled on — the switch an app turns off while
        // a popup the scaffold cannot see is open (another library's, living in this very
        // window), precisely so that the press takes the path below instead. The preview settles
        // forward and dispatches the pop through the engine with a handoff (the sync adopts the
        // settled state).
        if (Presenter is ScaffoldPresenter { HasBackPreview: true } previewPresenter)
        {
            Dispatcher.Dispatch(() => previewPresenter.CommitBackPreviewAsync().FireAndForget(Handler));

            return;
        }

        // No preview (button/key back, a guarded page, or a gesture the preview was held back
        // for): the app's OnBackPressed lifecycle delegates get the FIRST chance — a popup
        // framework that consumes here (e.g. closing its topmost popup) wins over every Scaffold
        // concern, the page under it included.
        if (InvokeBackPressedLifecycleDelegates())
        {
            return;
        }

        // Overlays dismiss (topmost first) before the navigation engine is ever consulted —
        // the same policy §7.2 defines for popups.
        if (Presenter is { HasOverlay: true } presenter)
        {
            Dispatcher.Dispatch(() => presenter.CloseTopOverlayAsync().FireAndForget(Handler));

            return;
        }

        // A plain Modal cannot be dismissed by system back (predictive or not): the callback
        // stays enabled (no back-to-home preview) and the press is consumed silently.
        // DismissableModal deliberately falls through to the engine pop.
        if (TopPushedPage() is { } topPage && GetPageMode(topPage) == ScaffoldPageMode.Modal)
        {
            return;
        }

        if (NavigationService is { } navigationService && HasPushedPages())
        {
            Dispatcher.Dispatch(() => navigationService.GoToAsync(Nalu.Navigation.Relative().Pop()).FireAndForget(Handler));

            return;
        }

        // Enabled solely because the app asked for back (lifecycle delegates, or an override of
        // OnBackButtonPressed — root page, nothing of ours to consume) and nothing handled it:
        // mirror MauiAppCompatActivity.HandleBackNavigation — re-dispatch with our callback
        // disabled so the chain below us (other callbacks, the activity default) runs and the
        // app backgrounds.
        if (_backCallback is { Enabled: true } callback)
        {
            callback.Enabled = false;

            try
            {
                callback.Activity.OnBackPressedDispatcher.OnBackPressed();
            }
            finally
            {
                UpdateBackCallbackEnabled();
            }
        }
    }

    private Page? TopPushedPage()
        => (Proxy?.CurrentItem.CurrentSection as ScaffoldRootProxy)?.Root.NavigationStack.PushedPages is { Count: > 0 } pushed
            ? pushed[^1].Page
            : null;
}
