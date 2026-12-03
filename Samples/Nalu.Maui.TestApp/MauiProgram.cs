using CommunityToolkit.Maui;
using MauiReactor;
using SkiaSharp.Views.Maui.Controls.Hosting;

#if DEBUG
using Microsoft.Extensions.Logging;
#endif
#if ANDROID
using Microsoft.Maui.LifecycleEvents;
#endif
#if DEBUG && (ANDROID || IOS || MACCATALYST || WINDOWS)
// The DevFlow agent package has no plain-net10.0 lib: platform heads only.
using Microsoft.Maui.DevFlow.Agent;
#endif

namespace Nalu.Maui.TestApp;

#if !(IOS || ANDROID || WINDOWS || MACCATALYST)
#pragma warning disable CA1416
#endif

public static class MauiProgram
{
    public static MauiApp CreateMauiApp()
    {
        AppContext.SetSwitch("System.Reflection.NullabilityInfoContext.IsSupported", true);

#if IOS && !MACCATALYST
        // "Background Http Lifecycle" harness: an armed startup wipe of Library/Caches runs before
        // anything can create the background session (no-op unless armed from the page).
        Tests.BackgroundHttpCacheWipe.RunIfArmed();
#endif

        var builder = MauiApp.CreateBuilder();

        builder
            .UseMauiApp<App>()
            // AddPages() is SOURCE-GENERATED: every ContentPage in this assembly is registered,
            // including the view-only harness pages (no page model) that previously needed
            // explicit AddPage<T>() calls.
            .UseNaluNavigation<App>(nav => nav
                                           .AddPages()
                                           // MauiReactor component-based pages ("Scaffold Reactor Tests" harness):
                                           // rendered by the app-side MauiReactorComponentPageFactory (the
                                           // copy-paste bridge from the docs — Nalu ships no adapter package);
                                           // the components themselves are picked up by the generated AddPages()
                                           // via their [AutoNavigationPage] opt-in.
                                           .UseComponentPageFactory<MauiReactorComponentPageFactory>()
                                           .WithNavigationIntentBehavior(NavigationIntentBehavior.Fallthrough)
                                           .WithLeakDetectorState(NavigationLeakDetectorState.EnabledWithDebugger)
            )
            // MauiReactor runtime init (Component.Services etc.) for the component harness.
            .UseMauiReactor()
            // Navigation-state snapshot & restore, exercised by the "Scaffold Restore
            // Tests" harness. DISABLED at launch: the harness scaffold toggles Enabled
            // around its own lifetime (ctor on / Dispose off), so other suites never
            // capture or restore. AddIntents() is source-generated (discovers every
            // IEnteringAware<T>/IAppearingAware<T> intent, e.g. RestoreDetailIntent).
            .UseNaluNavigationRestore(restore =>
                {
                    Tests.ScaffoldRestoreTestSupport.Options = restore;
                    restore.Enabled = false;
                    restore.AddIntents();
                }
            )
            .UseNaluTabBar()
            // Model-first overlays exercised by the "Scaffold Overlay Service Tests" harness.
            // AddOverlays() is source-generated (anchors on IOverlayRef ctor parameters).
            .UseNaluScaffold(scaffold => scaffold.AddOverlays())
            .UseSkiaSharp()
            .UseNaluLayouts()
            .UseNaluControls()
            .UseNaluVirtualScroll()
            .UseNaluLiveActivities(live => live
                .AddKind("demo", "Demo live activities")
                .AddKind("appointment", "Appointment tracking"))
            .UseMauiCommunityToolkit()
            .ConfigureFonts(fonts =>
                {
                    fonts.AddFont("OpenSans-Regular.ttf", "Regular");
                    fonts.AddFont("OpenSans-Semibold.ttf", "SemiBold");
                    fonts.AddFont("MaterialIcons-Filled.ttf", "Material");
                }
            );

        builder.Services
               .AddSingleton<TimeProvider>(TimeProvider.System)
               .AddSingleton<IPreferences>(Preferences.Default);

#if IOS && !MACCATALYST
        // Receives background HTTP responses whose originating request no longer exists
        // (app relaunched): displayed by the manual "Background Http Tests" page.
        builder.Services.AddSingleton<INSUrlBackgroundSessionLostMessageHandler, Tests.BackgroundHttpLostMessageHandler>();
#endif

#if ANDROID
        // The app-side back hook of the "Scaffold Foreign Popup Tests" harness: what an app
        // registers to close a third-party popup on back. Inert (returns false) unless that
        // harness has its popup open.
        builder.ConfigureLifecycleEvents(events => events.AddAndroid(android => android.OnBackPressed(_ => Tests.ForeignPopup.OnBackPressed())));
#endif

#if DEBUG
        builder.Logging.AddDebug();
        builder.Logging.AddSimpleConsole();
        builder.Logging.SetMinimumLevel(LogLevel.Debug);

        // Prices ILogger on the background-session delegate's SERIAL callback queue for the
        // "Background Http Burst" harness. Inert (0 ms, and only that one category) until a
        // burst run sets a delay.
        builder.Logging.AddProvider(new Tests.BackgroundHttpBurstLoggerProvider());

        // Surfaces the background-session delegate's warning/error logs on the lifecycle harness page.
        builder.Logging.AddProvider(new Tests.BackgroundHttpErrorCapture());
#endif

#if DEBUG && (ANDROID || IOS || MACCATALYST || WINDOWS)
        // DevFlow in-app agent: exposes visual tree, screenshots, interactions and logs
        // to the `maui devflow` CLI / MCP server and to the UITests.DevFlow test project.
        // Deterministic per-platform ports: the iOS simulator and Mac Catalyst bind the HOST
        // loopback directly, so they must not share a port with each other nor with the
        // Android `adb forward` (which claims the host side of its port). With this split,
        // emulator and simulator sessions coexist and tests/MCP can target deterministically.
        builder.AddMauiDevFlowAgent(options =>
        {
#if ANDROID
            options.Port = 9223; // reached via `adb forward tcp:9223 tcp:9223`
#elif IOS
            options.Port = 9224;
#elif MACCATALYST
            options.Port = 9225;
#endif
        });
#endif

        return builder.Build();
    }
}
