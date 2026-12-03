using CommunityToolkit.Mvvm.ComponentModel;
using JetBrains.Annotations;

namespace Nalu.Maui.TestApp.Tests;

/// <summary>
/// What the "Scaffold Foreign Popup Tests" harness can be asked about from a UI test: the foreign
/// popup's state, what the app's back hook saw, and how often the leaving guard was consulted.
/// One instance for every page of the harness — the labels outlive the page a back press pops.
/// </summary>
internal sealed partial class ForeignPopupProbe : ObservableObject
{
    public static ForeignPopupProbe Instance { get; } = new();

    private int _hookCalls;
    private int _hookHandled;
    private int _guardCalls;

    [ObservableProperty]
    private string _popupState = "popup:closed";

    [ObservableProperty]
    private string _hookState = "hook:calls=0,handled=0";

    [ObservableProperty]
    private string _guardState = "guard:calls=0";

    [ObservableProperty]
    private string _gateState = "gate:on";

    [ObservableProperty]
    private string _scaffoldPopupState = "scaffoldpopup:idle";

    public void PopupChanged(bool open) => PopupState = open ? "popup:open" : "popup:closed";

    public void GateChanged(bool enabled) => GateState = enabled ? "gate:on" : "gate:off";

    public void HookInvoked(bool handled)
    {
        _hookCalls++;

        if (handled)
        {
            _hookHandled++;
        }

        HookState = $"hook:calls={_hookCalls},handled={_hookHandled}";
    }

    public void GuardInvoked() => GuardState = $"guard:calls={++_guardCalls}";

    public void Reset()
    {
        _hookCalls = 0;
        _hookHandled = 0;
        _guardCalls = 0;
        PopupState = "popup:closed";
        HookState = "hook:calls=0,handled=0";
        GuardState = "guard:calls=0";
        GateState = "gate:on";
        ScaffoldPopupState = "scaffoldpopup:idle";
    }
}

/// <summary>
/// A popup the Scaffold knows nothing about: a plain native view dropped into the activity's
/// content frame — the same window, no overlay request, no element in the MAUI tree. This is how
/// in-window popup libraries present (UXDivers.Popups.Maui adds its popup to that very frame),
/// as opposed to the ones that open a window of their own.
/// </summary>
/// <remarks>
/// Opening and closing it does what an app does around such a popup: it turns
/// <see cref="Scaffold.IsInteractiveBackEnabled"/> off for as long as the popup is up.
/// </remarks>
internal static class ForeignPopup
{
    /// <summary>The app-side switch: no back scrub while something the scaffold cannot see is open.</summary>
    public static void SetInteractiveBack(bool enabled)
    {
        if (Application.Current?.Windows is [{ Page: Scaffold scaffold }, ..])
        {
            scaffold.IsInteractiveBackEnabled = enabled;
            ForeignPopupProbe.Instance.GateChanged(enabled);
        }
    }

#if ANDROID
    private static Android.Views.View? _view;
#endif

    public static bool IsOpen { get; private set; }

    public static void Open()
    {
        if (IsOpen)
        {
            return;
        }

#if ANDROID
        if (Microsoft.Maui.ApplicationModel.Platform.CurrentActivity is not { } activity
            || activity.FindViewById(Android.Resource.Id.Content) is not Android.Views.ViewGroup root)
        {
            return;
        }

        var scrim = new Android.Widget.FrameLayout(activity) { Clickable = true };
        scrim.SetBackgroundColor(Android.Graphics.Color.Argb(120, 0, 0, 0));

        var card = new Android.Widget.TextView(activity) { Text = "Foreign popup — not a Scaffold overlay" };
        card.SetBackgroundColor(Android.Graphics.Color.White);
        card.SetTextColor(Android.Graphics.Color.Black);
        card.SetPadding(48, 48, 48, 48);

        scrim.AddView(
            card,
            new Android.Widget.FrameLayout.LayoutParams(
                Android.Views.ViewGroup.LayoutParams.WrapContent,
                Android.Views.ViewGroup.LayoutParams.WrapContent,
                Android.Views.GravityFlags.Center
            )
        );

        root.AddView(
            scrim,
            new Android.Views.ViewGroup.LayoutParams(Android.Views.ViewGroup.LayoutParams.MatchParent, Android.Views.ViewGroup.LayoutParams.MatchParent)
        );

        _view = scrim;
#endif

        IsOpen = true;
        SetInteractiveBack(false);
        ForeignPopupProbe.Instance.PopupChanged(true);
    }

    public static void Close()
    {
        if (!IsOpen)
        {
            return;
        }

#if ANDROID
        (_view?.Parent as Android.Views.ViewGroup)?.RemoveView(_view);
        _view = null;
#endif

        IsOpen = false;
        SetInteractiveBack(true);
        ForeignPopupProbe.Instance.PopupChanged(false);
    }

    /// <summary>
    /// The app-side back hook (<c>AndroidLifecycle.OnBackPressed</c>, what an app registers to
    /// close a third-party popup on back): consumes back while the popup is open, closing it — and
    /// stays out of the way otherwise. Registered when the harness first opens rather than at
    /// startup (see <see cref="AppBackHooks"/>), and before its scaffold looks for app hooks.
    /// </summary>
    public static void EnsureBackHook() => AppBackHooks.Register(nameof(ForeignPopup), OnBackPressed);

    private static bool OnBackPressed()
    {
        var handled = IsOpen;

        if (handled)
        {
            Close();
        }

        ForeignPopupProbe.Instance.HookInvoked(handled);

        return handled;
    }
}

[UsedImplicitly]
public class ForeignPopupHomePageModel(INavigationService navigation) : ObservableObject
{
    public Task PushDetail() => navigation.GoToAsync(Navigation.Relative().Push<ForeignPopupDetailPageModel>());

    public Task PushGuardedDetail() => navigation.GoToAsync(Navigation.Relative().Push<ForeignPopupGuardedPageModel>());
}

[UsedImplicitly]
public class ForeignPopupDetailPageModel(INavigationService navigation) : ObservableObject
{
    public Task Pop() => navigation.GoToAsync(Navigation.Relative().Pop());
}

/// <summary>
/// The same page behind a guard that always lets it leave: a guarded page never gets the back
/// preview, so its back presses take the path that consults the app's hook first.
/// </summary>
[UsedImplicitly]
public class ForeignPopupGuardedPageModel(INavigationService navigation) : ObservableObject, ILeavingGuard
{
    public Task Pop() => navigation.GoToAsync(Navigation.Relative().Pop());

    public ValueTask<bool> CanLeaveAsync()
    {
        ForeignPopupProbe.Instance.GuardInvoked();

        return ValueTask.FromResult(true);
    }
}

internal static class ForeignPopupPageFactory
{
    public static Label ProbeLabel(string automationId, string path)
    {
        var label = new Label { AutomationId = automationId, FontSize = 12, BindingContext = ForeignPopupProbe.Instance };
        label.SetBinding(Label.TextProperty, path);

        return label;
    }

    public static Button Exit(string automationId)
    {
        var exit = new Button { Text = "Exit", AutomationId = automationId, FontSize = 11, BackgroundColor = Colors.IndianRed };

        exit.Clicked += (_, _) =>
        {
            ForeignPopup.Close();
            ((App) Application.Current!).ResetToMainPage();
        };

        return exit;
    }

    public static View DetailContent(string marker, string prefix, Func<Task> pop, Color background)
    {
        var open = new Button { Text = "Open foreign popup", AutomationId = $"{prefix}OpenPopup", FontSize = 11 };
        open.Clicked += (_, _) => ForeignPopup.Open();

        var close = new Button { Text = "Close foreign popup", AutomationId = $"{prefix}ClosePopup", FontSize = 11 };
        close.Clicked += (_, _) => ForeignPopup.Close();

        // The switch on its own, with nothing covering the page: what the gesture does about it
        // is observable on the page itself.
        var disable = new Button { Text = "Disable interactive back", AutomationId = $"{prefix}DisableInteractiveBack", FontSize = 11 };
        disable.Clicked += (_, _) => ForeignPopup.SetInteractiveBack(false);

        var enable = new Button { Text = "Enable interactive back", AutomationId = $"{prefix}EnableInteractiveBack", FontSize = 11 };
        enable.Clicked += (_, _) => ForeignPopup.SetInteractiveBack(true);

        // One of the scaffold's OWN overlays, for the case where it opens under a finger that is
        // already scrubbing the page away.
        var showScaffoldPopup = new Button { Text = "Show scaffold popup", AutomationId = $"{prefix}ShowScaffoldPopup", FontSize = 11 };
        showScaffoldPopup.Clicked += async (sender, _) => await ShowScaffoldPopupAsync((Button) sender!, prefix);

        return new VerticalStackLayout
        {
            Spacing = 8,
            Padding = 16,
            BackgroundColor = background,
            Children =
            {
                new Label { Text = marker, AutomationId = marker, FontSize = 22, FontAttributes = FontAttributes.Bold },
                open,
                close,
                disable,
                enable,
                showScaffoldPopup,
                ProbeLabel($"{prefix}PopupState", nameof(ForeignPopupProbe.PopupState)),
                ProbeLabel($"{prefix}HookState", nameof(ForeignPopupProbe.HookState)),
                ProbeLabel($"{prefix}GuardState", nameof(ForeignPopupProbe.GuardState)),
                ProbeLabel($"{prefix}GateState", nameof(ForeignPopupProbe.GateState)),
                ProbeLabel($"{prefix}ScaffoldPopupState", nameof(ForeignPopupProbe.ScaffoldPopupState)),
                NavPageFactory.MakeButton("Pop", $"{prefix}Pop", pop),
                Exit($"{prefix}Exit")
            }
        };
    }

    private static async Task ShowScaffoldPopupAsync(Button source, string prefix)
    {
        if (source.GetScaffoldOrDefault() is not { } scaffold)
        {
            return;
        }

        var content = new Border
        {
            Padding = 24,
            BackgroundColor = Colors.White,
            Content = new Label { Text = "Scaffold popup", AutomationId = $"{prefix}ScaffoldPopupContent", TextColor = Colors.Black }
        };

        var popup = await scaffold.ShowPopupAsync(content);
        ForeignPopupProbe.Instance.ScaffoldPopupState = "scaffoldpopup:open";

        await popup.Closed;
        ForeignPopupProbe.Instance.ScaffoldPopupState = "scaffoldpopup:closed";
    }
}

[UsedImplicitly]
public class ForeignPopupHomePage : ContentPage
{
    public ForeignPopupHomePage(ForeignPopupHomePageModel model)
    {
        BindingContext = model;
        Title = "ForeignHome";

        // The popup over a ROOT page: nothing of the scaffold's to pop there, so the app's hook is
        // the only thing standing between a back press and the app leaving.
        var open = new Button { Text = "Open foreign popup", AutomationId = "ForeignHomeOpenPopup", FontSize = 11 };
        open.Clicked += (_, _) => ForeignPopup.Open();

        Content = new VerticalStackLayout
        {
            Spacing = 8,
            Padding = 16,
            Children =
            {
                new Label { Text = "ForeignPopupHomePage", AutomationId = "ForeignPopupHomePage", FontSize = 22, FontAttributes = FontAttributes.Bold },
                NavPageFactory.MakeButton("Push detail", "ForeignPushDetail", model.PushDetail),
                NavPageFactory.MakeButton("Push guarded detail", "ForeignPushGuardedDetail", model.PushGuardedDetail),
                open,
                ForeignPopupPageFactory.ProbeLabel("ForeignHomePopupState", nameof(ForeignPopupProbe.PopupState)),
                ForeignPopupPageFactory.ProbeLabel("ForeignHomeHookState", nameof(ForeignPopupProbe.HookState)),
                ForeignPopupPageFactory.ProbeLabel("ForeignHomeGuardState", nameof(ForeignPopupProbe.GuardState)),
                ForeignPopupPageFactory.ProbeLabel("ForeignHomeGateState", nameof(ForeignPopupProbe.GateState)),
                ForeignPopupPageFactory.ProbeLabel("ForeignHomeScaffoldPopupState", nameof(ForeignPopupProbe.ScaffoldPopupState)),
                ForeignPopupPageFactory.Exit("ForeignHomeExit")
            }
        };
    }
}

[UsedImplicitly]
public class ForeignPopupDetailPage : ContentPage
{
    public ForeignPopupDetailPage(ForeignPopupDetailPageModel model)
    {
        BindingContext = model;
        Title = "ForeignDetail";
        Content = ForeignPopupPageFactory.DetailContent("ForeignPopupDetailPage", "ForeignDetail", model.Pop, Colors.LightGoldenrodYellow);
    }
}

[UsedImplicitly]
public class ForeignPopupGuardedPage : ContentPage
{
    public ForeignPopupGuardedPage(ForeignPopupGuardedPageModel model)
    {
        BindingContext = model;
        Title = "ForeignGuarded";
        Content = ForeignPopupPageFactory.DetailContent("ForeignPopupGuardedPage", "ForeignGuarded", model.Pop, Colors.LightCyan);
    }
}

/// <summary>
/// Harness for back navigation while a popup the Scaffold cannot see is open (issue #238): the
/// app turns <see cref="Scaffold.IsInteractiveBackEnabled"/> off around that popup and closes it
/// from its own <c>AndroidLifecycle.OnBackPressed</c> hook, and the page underneath must stay.
/// Also carries the switch on its own, and a scaffold popup to open under a scrubbing finger.
/// </summary>
[UsedImplicitly]
[TestPage("Scaffold Foreign Popup Tests")]
public class ForeignPopupScaffold : Scaffold
{
    public ForeignPopupScaffold()
    {
        ForeignPopup.EnsureBackHook();
        ForeignPopup.Close();
        ForeignPopupProbe.Instance.Reset();

        Areas.Add(new ScaffoldRoot { Title = "Home", PageType = typeof(ForeignPopupHomePage) });
    }
}
