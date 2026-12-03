using CommunityToolkit.Mvvm.ComponentModel;
using JetBrains.Annotations;
#if ANDROID
using Microsoft.Maui.LifecycleEvents;
#endif

namespace Nalu.Maui.TestApp.Tests;

/// <summary>
/// The TestApp's <c>AndroidLifecycle.OnBackPressed</c> hooks, registered ON DEMAND instead of in
/// MauiProgram.
/// </summary>
/// <remarks>
/// A Scaffold keeps consuming system back at its root pages for as long as the APP has such hooks
/// (they are owed every press), so one registered at startup would make the hook-free behavior —
/// root pages leaving back to the platform — unreachable in this app. The lifecycle registry takes
/// additions at any time but never gives one back: a harness that needs a hook adds it when it
/// opens, and the tests that need none restart the app first.
/// </remarks>
internal static class AppBackHooks
{
#if ANDROID
    private static readonly HashSet<string> _registered = [];
#endif

    /// <summary>Registers <paramref name="hook"/> once per <paramref name="name"/>; no-op off Android.</summary>
    public static void Register(string name, Func<bool> hook)
    {
#if ANDROID
        if (_registered.Add(name)
            && IPlatformApplication.Current?.Services.GetService<ILifecycleEventService>() is ILifecycleBuilder lifecycle)
        {
            lifecycle.AddEvent(nameof(AndroidLifecycle.OnBackPressed), new AndroidLifecycle.OnBackPressed(_ => hook()));
        }
#endif
    }

    /// <summary>
    /// How many <c>OnBackPressed</c> delegates come from outside .NET MAUI: its own (the one that
    /// forwards the press to the window) is in every app and is nobody's hook.
    /// </summary>
    public static int Count()
    {
#if ANDROID
        var maui = typeof(ILifecycleEventService).Assembly;

        return IPlatformApplication.Current?.Services.GetService<ILifecycleEventService>()
                                   ?.GetEventDelegates<AndroidLifecycle.OnBackPressed>(nameof(AndroidLifecycle.OnBackPressed))
                                   .Count(del => del.Method.Module.Assembly != maui)
               ?? 0;
#else
        return 0;
#endif
    }
}

/// <summary>
/// What the "Scaffold Root Back Tests" harness can be asked about from a UI test: whether anything
/// in the app currently claims system back, how many back hooks the app has, and what the
/// harness's own hook saw.
/// </summary>
internal sealed partial class RootBackProbe : ObservableObject
{
    public static RootBackProbe Instance { get; } = new();

    private int _hookCalls;
    private int _hookConsumed;
    private int _overrideCalls;
    private int _overrideConsumed;

    [ObservableProperty]
    private string _callbackState = "callbacks:unknown";

    [ObservableProperty]
    private string _delegateState = "appdelegates:0";

    [ObservableProperty]
    private string _hookState = "hook:calls=0,consumed=0";

    [ObservableProperty]
    private string _popupState = "scaffoldpopup:idle";

    [ObservableProperty]
    private string _overrideState = "override:calls=0,consumed=0";

    /// <summary>
    /// Makes whichever of the harness's interceptors sees the NEXT back press first consume it —
    /// once. The hook only does so while this harness is what the app shows: it outlives the
    /// harness, in an app full of other back tests.
    /// </summary>
    public bool ConsumeNextBack { get; set; }

    /// <summary>
    /// The other way an app intercepts back: <see cref="RootBackOverrideScaffold"/>'s override of
    /// <c>OnBackButtonPressed</c>. Watches every press that reaches it, consumes the one it was
    /// armed for.
    /// </summary>
    public bool OnScaffoldBackButtonPressed()
    {
        var consume = ConsumeNextBack;

        _overrideCalls++;

        if (consume)
        {
            ConsumeNextBack = false;
            _overrideConsumed++;
        }

        OverrideState = $"override:calls={_overrideCalls},consumed={_overrideConsumed}";

        return consume;
    }

    /// <summary>The harness's back hook: watches every press, consumes the one it was armed for.</summary>
    public bool OnBackPressed()
    {
        var consume = ConsumeNextBack && Application.Current?.Windows is [{ Page: RootBackScaffold }, ..];

        _hookCalls++;

        if (consume)
        {
            ConsumeNextBack = false;
            _hookConsumed++;
        }

        HookState = $"hook:calls={_hookCalls},consumed={_hookConsumed}";

        return consume;
    }

    /// <summary>
    /// Reads the activity's back dispatcher. "Enabled callbacks" is the very condition AndroidX
    /// registers its platform callback on — with none, the system owns back and plays its
    /// back-to-home preview; with one, the app does and the preview is gone.
    /// </summary>
    public void Refresh()
    {
        DelegateState = $"appdelegates:{AppBackHooks.Count()}";

#if ANDROID
        CallbackState = Microsoft.Maui.ApplicationModel.Platform.CurrentActivity is AndroidX.Activity.ComponentActivity activity
            ? activity.OnBackPressedDispatcher.HasEnabledCallbacks ? "callbacks:enabled" : "callbacks:disabled"
            : "callbacks:unknown";
#endif
    }

    public void Reset()
    {
        _hookCalls = 0;
        _hookConsumed = 0;
        _overrideCalls = 0;
        _overrideConsumed = 0;
        ConsumeNextBack = false;
        HookState = "hook:calls=0,consumed=0";
        OverrideState = "override:calls=0,consumed=0";
        PopupState = "scaffoldpopup:idle";
        CallbackState = "callbacks:unknown";
        Refresh();
    }
}

[UsedImplicitly]
public class RootBackHomePageModel(INavigationService navigation) : ObservableObject
{
    public Task PushDetail() => navigation.GoToAsync(Navigation.Relative().Push<RootBackDetailPageModel>());
}

[UsedImplicitly]
public class RootBackDetailPageModel(INavigationService navigation) : ObservableObject
{
    public Task Pop() => navigation.GoToAsync(Navigation.Relative().Pop());
}

[UsedImplicitly]
public class RootBackHomePage : ContentPage
{
    public RootBackHomePage(RootBackHomePageModel model)
    {
        BindingContext = model;
        Title = "RootBackHome";

        var showScaffoldPopup = new Button { Text = "Show scaffold popup", AutomationId = "RootBackShowScaffoldPopup", FontSize = 11 };
        showScaffoldPopup.Clicked += async (_, _) => await ShowScaffoldPopupAsync();

        // An app back hook: its mere presence is what the scaffold owes every press to. It joins
        // the registry for good — the scaffold reads that once, so the harness has to be reopened
        // to see it, and the app restarted to be rid of it.
        var registerHook = new Button { Text = "Register back hook", AutomationId = "RootBackRegisterHook", FontSize = 11 };

        registerHook.Clicked += (_, _) =>
        {
            AppBackHooks.Register(nameof(RootBackProbe), RootBackProbe.Instance.OnBackPressed);
            RootBackProbe.Instance.Refresh();
        };

        var consumeNext = new Button { Text = "Consume next back", AutomationId = "RootBackConsumeNext", FontSize = 11 };
        consumeNext.Clicked += (_, _) => RootBackProbe.Instance.ConsumeNextBack = true;

        Content = new VerticalStackLayout
        {
            Spacing = 8,
            Padding = 16,
            Children =
            {
                new Label { Text = "RootBackHomePage", AutomationId = "RootBackHomePage", FontSize = 22, FontAttributes = FontAttributes.Bold },
                NavPageFactory.MakeButton("Push detail", "RootBackPushDetail", model.PushDetail),
                showScaffoldPopup,
                registerHook,
                consumeNext,
                ProbeLabel("RootBackCallbackState", nameof(RootBackProbe.CallbackState)),
                ProbeLabel("RootBackDelegateState", nameof(RootBackProbe.DelegateState)),
                ProbeLabel("RootBackHookState", nameof(RootBackProbe.HookState)),
                ProbeLabel("RootBackPopupState", nameof(RootBackProbe.PopupState)),
                ProbeLabel("RootBackOverrideState", nameof(RootBackProbe.OverrideState)),
                Exit("RootBackHomeExit")
            }
        };
    }

    /// <summary>The app-reset button every Scaffold harness page carries (found by its "Exit" text).</summary>
    internal static Button Exit(string automationId)
    {
        var exit = new Button { Text = "Exit", AutomationId = automationId, FontSize = 11, BackgroundColor = Colors.IndianRed };
        exit.Clicked += (_, _) => ((App) Application.Current!).ResetToMainPage();

        return exit;
    }

    private static Label ProbeLabel(string automationId, string path)
    {
        var label = new Label { AutomationId = automationId, FontSize = 12, BindingContext = RootBackProbe.Instance };
        label.SetBinding(Label.TextProperty, path);

        return label;
    }

    private async Task ShowScaffoldPopupAsync()
    {
        if (this.GetScaffoldOrDefault() is not { } scaffold)
        {
            return;
        }

        var content = new Border
        {
            Padding = 24,
            BackgroundColor = Colors.White,
            Content = new Label { Text = "Scaffold popup", AutomationId = "RootBackScaffoldPopupContent", TextColor = Colors.Black }
        };

        var popup = await scaffold.ShowPopupAsync(content);
        RootBackProbe.Instance.PopupState = "scaffoldpopup:open";

        await popup.Closed;
        RootBackProbe.Instance.PopupState = "scaffoldpopup:closed";
    }
}

[UsedImplicitly]
public class RootBackDetailPage : ContentPage
{
    public RootBackDetailPage(RootBackDetailPageModel model)
    {
        BindingContext = model;
        Title = "RootBackDetail";

        Content = new VerticalStackLayout
        {
            Spacing = 8,
            Padding = 16,
            BackgroundColor = Colors.LightGoldenrodYellow,
            Children =
            {
                new Label { Text = "RootBackDetailPage", AutomationId = "RootBackDetailPage", FontSize = 22, FontAttributes = FontAttributes.Bold },
                NavPageFactory.MakeButton("Pop", "RootBackDetailPop", model.Pop),
                RootBackHomePage.Exit("RootBackDetailExit")
            }
        };
    }
}

/// <summary>
/// Harness for who owns Android system back at a ROOT page: with nothing of its own to consume
/// (no pushed page, no overlay) and no app back hook to serve, the Scaffold must leave back to the
/// platform, which is what lets the system play its back-to-home preview there.
/// </summary>
/// <remarks>
/// The probe polls: a back callback changing its mind raises nothing an app could listen to.
/// </remarks>
[UsedImplicitly]
[TestPage("Scaffold Root Back Tests")]
public class RootBackScaffold : Scaffold
{
    private readonly IDispatcherTimer _poll;

    public RootBackScaffold()
    {
        RootBackProbe.Instance.Reset();

        Areas.Add(new ScaffoldRoot { Title = "Home", PageType = typeof(RootBackHomePage) });

        _poll = Application.Current!.Dispatcher.CreateTimer();
        _poll.Interval = TimeSpan.FromMilliseconds(100);
        _poll.Tick += (_, _) => RootBackProbe.Instance.Refresh();

        HandlerChanged += (_, _) =>
        {
            if (Handler is null)
            {
                _poll.Stop();
            }
            else
            {
                _poll.Start();
            }
        };
    }
}

/// <summary>
/// The same harness on a Scaffold whose own type intercepts back, the way an app does to ask
/// "leave the app?" at a root page: an override of <c>OnBackButtonPressed</c>. It registers no
/// back hook, yet it is owed the press at root pages all the same — the Scaffold has to keep
/// claiming back there for the override to be reached at all.
/// </summary>
[UsedImplicitly]
[TestPage("Scaffold Root Back Override Tests")]
public class RootBackOverrideScaffold : RootBackScaffold
{
    protected override bool OnBackButtonPressed()
        => RootBackProbe.Instance.OnScaffoldBackButtonPressed() || base.OnBackButtonPressed();
}
