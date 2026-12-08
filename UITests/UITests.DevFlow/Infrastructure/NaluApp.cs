using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Microsoft.Maui.DevFlow.Driver;
using SkiaSharp;
using Xunit;

namespace Nalu.Maui.UITests.Infrastructure;

/// <summary>
/// Window-space bounds of an element, in device-independent units.
/// </summary>
/// <remarks>
/// Driver-agnostic equivalent of the DevFlow <c>BoundsInfo</c> so geometry-based tests
/// don't take a dependency on the experimental Driver API surface.
/// </remarks>
/// <summary>
/// One view in the chain the app would hit at a point, innermost first — what a touch there
/// would actually reach.
/// </summary>
public sealed record HitElement(string? AutomationId, string? Type, string? FullType)
{
    /// <summary>Whether this is a piece of scaffold chrome (a bar, a strip, one of their parts).</summary>
    public bool IsScaffoldChrome
        => (FullType ?? Type ?? string.Empty).Contains("ScaffoldNavBar", StringComparison.Ordinal)
           || (FullType ?? Type ?? string.Empty).Contains("ScaffoldTabBar", StringComparison.Ordinal);
}

public sealed record ElementBounds(double X, double Y, double Width, double Height)
{
    public double Right => X + Width;
    public double Bottom => Y + Height;
    public double CenterX => X + (Width / 2);
    public double CenterY => Y + (Height / 2);

    public override string ToString() => $"(X={X:0.##}, Y={Y:0.##}, W={Width:0.##}, H={Height:0.##})";
}

/// <summary>
/// Thin wrapper around the DevFlow <see cref="AgentClient"/>.
/// </summary>
/// <remarks>
/// <para>
/// This is the ONLY place allowed to talk to the DevFlow Driver API directly:
/// the Driver is an experimental preview and its API surface will change between releases,
/// so tests must depend on this wrapper instead of on <see cref="AgentClient"/>.
/// </para>
/// <para>
/// The wrapper connects to the DevFlow agent hosted inside the running Nalu.Maui.TestApp
/// (see <c>MauiProgram.AddMauiDevFlowAgent</c>). Start the app on the target platform before
/// running the tests: the agent listens on a PER-PLATFORM port — Android 9223 (run
/// <c>adb forward tcp:9223 tcp:9223</c> first), iOS simulator 9224, Mac Catalyst 9225 — so
/// apps on different platforms can run simultaneously.
/// Host/port can be overridden with the DEVFLOW_HOST / DEVFLOW_PORT environment variables.
/// </para>
/// </remarks>
public sealed class NaluApp : IAsyncLifetime
{
    private static readonly TimeSpan _defaultTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan _pollInterval = TimeSpan.FromMilliseconds(250);

    private AgentClient _client;

    public NaluApp()
    {
        var host = Environment.GetEnvironmentVariable("DEVFLOW_HOST") ?? "localhost";
        _client = new AgentClient(host, CandidatePorts()[0]);
    }

    /// <summary>
    /// DEVFLOW_PORT when set; otherwise the per-platform agent ports — Android 9223 (via
    /// adb forward), iOS simulator 9224, Mac Catalyst 9225 — each followed by its +1000
    /// broker fallback (used when the app is relaunched while the port lingers in TIME_WAIT).
    /// With apps on SEVERAL platforms running at once, discovery hits the first that answers:
    /// set DEVFLOW_PORT to target a specific one.
    /// </summary>
    private static int[] CandidatePorts()
        => int.TryParse(Environment.GetEnvironmentVariable("DEVFLOW_PORT"), out var p) ? [p] : [9223, 9224, 9225, 10223, 10224, 10225];

    public async ValueTask InitializeAsync()
    {
        var stopwatch = Stopwatch.StartNew();
        var timeout = TimeSpan.FromSeconds(30);
        var host = Environment.GetEnvironmentVariable("DEVFLOW_HOST") ?? "localhost";
        var candidatePorts = CandidatePorts();

        while (true)
        {
            foreach (var port in candidatePorts)
            {
                var client = _client.BaseUrl.EndsWith($":{port}", StringComparison.Ordinal) ? _client : new AgentClient(host, port);

                try
                {
                    var status = await client.GetStatusAsync().ConfigureAwait(false);

                    if (status is not null)
                    {
                        if (!ReferenceEquals(client, _client))
                        {
                            _client.Dispose();
                            _client = client;
                        }

                        // Reaching AN agent is not reaching OURS, and a suite pointed at the wrong
                        // app fails three hundred times instead of once.
                        await EnsureAgentBelongsToTestAppAsync().ConfigureAwait(false);
                        await WaitForAppForegroundAsync().ConfigureAwait(false);

                        return;
                    }
                }
                catch (Exception) when (stopwatch.Elapsed < timeout)
                {
                    // Agent not reachable on this port yet: keep polling.
                }

                if (!ReferenceEquals(client, _client))
                {
                    client.Dispose();
                }
            }

            if (stopwatch.Elapsed >= timeout)
            {
                throw new InvalidOperationException(
                    $"Cannot reach the DevFlow agent at {host} on port(s) {string.Join(", ", candidatePorts)}. " +
                    "Make sure Nalu.Maui.TestApp is running in DEBUG on the target platform. " +
                    "Per-platform ports: Android 9223 (run 'adb forward tcp:9223 tcp:9223' first), " +
                    "iOS simulator 9224, Mac Catalyst 9225. " +
                    "Host/port can be overridden with DEVFLOW_HOST / DEVFLOW_PORT.");
            }

            await Task.Delay(_pollInterval).ConfigureAwait(false);
        }
    }

    public ValueTask DisposeAsync()
    {
        _client.Dispose();

        return ValueTask.CompletedTask;
    }

    private string? _platform;

    /// <summary>Gets the running app's platform name (e.g. "iOS", "Android"), cached per run.</summary>
    public async Task<string> GetPlatformAsync()
    {
        if (_platform is null)
        {
            var status = await _client.GetStatusAsync().ConfigureAwait(false);
            _platform = status?.Platform ?? "unknown";
        }

        return _platform;
    }

    /// <summary>True when the app runs on iOS or Mac Catalyst.</summary>
    public async Task<bool> IsAppleAsync()
    {
        var platform = await GetPlatformAsync().ConfigureAwait(false);

        return platform.Contains("ios", StringComparison.OrdinalIgnoreCase)
               || platform.Contains("catalyst", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>TEMPORARY diagnostic: every element carrying an automation id, with its path.</summary>
    public async Task<string> DiagnoseAsync(string automationId)
    {
        var tree = await _client.GetTreeAsync().ConfigureAwait(false);
        var lines = new List<string>();

        void Walk(IEnumerable<ElementInfo> elements, string path)
        {
            foreach (var element in elements)
            {
                var here = $"{path}/{element.Type}";

                if (element.AutomationId == automationId)
                {
                    lines.Add($"  {here} [id={element.Id} x={element.WindowBounds?.X} w={element.WindowBounds?.Width} y={element.WindowBounds?.Y} h={element.WindowBounds?.Height} vis={element.IsVisible}]");
                }

                if (element.Children is { } children)
                {
                    Walk(children, here);
                }
            }
        }

        Walk(tree, string.Empty);

        return string.Join("\n", lines);
    }

    /// <summary>
    /// What the app would hit at a WINDOW point — the direct question behind "can you tap through
    /// this?", asked without side effects.
    /// </summary>
    public async Task<IReadOnlyList<HitElement>> HitTestAsync(double x, double y)
    {
        // ROUNDED on purpose. The Driver formats these numbers with the CURRENT CULTURE, so on an
        // Italian machine 205.71 leaves as "2057142791748047" — the decimal separator vanishes,
        // the agent hits nothing, and the call answers "empty" rather than "malformed". Integers
        // are the one form that survives every culture, and a whole point is precise enough for a
        // question about which view owns a region.
        var json = await _client.HitTestAsync(Math.Round(x), Math.Round(y)).ConfigureAwait(false);

        if (string.IsNullOrWhiteSpace(json))
        {
            return [];
        }

        using var document = JsonDocument.Parse(json);

        if (!document.RootElement.TryGetProperty("elements", out var elements) || elements.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        return elements
               .EnumerateArray()
               .Select(element => new HitElement(
                   ReadString(element, "automationId"),
                   ReadString(element, "type"),
                   ReadString(element, "fullType")))
               .ToList();

        static string? ReadString(JsonElement element, string name)
            => element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
    }

    /// <summary>Finds a single element by AutomationId, or null when not present.</summary>
    /// <remarks>
    /// An id can be carried by several elements, and the tree lists them all: a page's
    /// <c>ToolbarItem</c> (an <c>Element</c> with no geometry) shares its id with the nav bar
    /// button the scaffold renders for it, and once that button folds into the overflow menu,
    /// with the menu row too — the button then hidden and parked off screen. The one ON SCREEN
    /// wins: displayed first, then merely bounded, then anything.
    /// </remarks>
    public async Task<ElementInfo?> FindElementAsync(string automationId)
    {
        var matches = await _client.QueryAsync(automationId: automationId).ConfigureAwait(false);

        return matches.FirstOrDefault(static match => IsDisplayed(match))
               ?? matches.FirstOrDefault(static match => match.WindowBounds is not null || match.Bounds is not null)
               ?? matches.FirstOrDefault();

        static bool IsDisplayed(ElementInfo match)
            => match.IsVisible && (match.WindowBounds ?? match.Bounds) is { Width: > 0, X: >= 0 };
    }

    /// <summary>
    /// Waits until NO element with geometry carries the AutomationId — the on-screen view is
    /// gone, whatever non-visual element (a page's <c>ToolbarItem</c>) still carries the same id.
    /// Use <see cref="WaitForElementGoneAsync"/> when the id must leave the tree entirely.
    /// </summary>
    public async Task WaitForElementNotDisplayedAsync(string automationId, TimeSpan? timeout = null)
    {
        var stopwatch = Stopwatch.StartNew();
        var effectiveTimeout = timeout ?? _defaultTimeout;

        while (true)
        {
            var element = await FindElementAsync(automationId).ConfigureAwait(false);

            if (element is null || (element.WindowBounds is null && element.Bounds is null))
            {
                return;
            }

            if (stopwatch.Elapsed >= effectiveTimeout)
            {
                throw new TimeoutException($"Element '{automationId}' was still displayed after {effectiveTimeout.TotalSeconds:0.#}s.");
            }

            await Task.Delay(_pollInterval).ConfigureAwait(false);
        }
    }

    /// <summary>Waits until an element with the given AutomationId appears in the visual tree.</summary>
    public async Task<ElementInfo> WaitForElementAsync(string automationId, TimeSpan? timeout = null)
    {
        var element = await WaitForElementOrDefaultAsync(automationId, timeout).ConfigureAwait(false);

        if (element is null)
        {
            var knownIds = await GetKnownAutomationIdsAsync().ConfigureAwait(false);

            throw new TimeoutException(
                $"Element '{automationId}' did not appear within {(timeout ?? _defaultTimeout).TotalSeconds:0.#}s. " +
                $"AutomationIds currently in the visual tree: [{string.Join(", ", knownIds)}]");
        }

        return element;
    }

    /// <summary>Waits for an element to appear, returning null on timeout instead of throwing.</summary>
    public async Task<ElementInfo?> WaitForElementOrDefaultAsync(string automationId, TimeSpan? timeout = null)
    {
        var stopwatch = Stopwatch.StartNew();
        var effectiveTimeout = timeout ?? _defaultTimeout;

        while (true)
        {
            var element = await FindElementAsync(automationId).ConfigureAwait(false);

            if (element is not null)
            {
                return element;
            }

            if (stopwatch.Elapsed >= effectiveTimeout)
            {
                return null;
            }

            await Task.Delay(_pollInterval).ConfigureAwait(false);
        }
    }

    /// <summary>Taps the first VISIBLE element whose text matches (e.g. NaluTabBar tab labels).</summary>
    /// <remarks>
    /// Text queries also match abstract Shell elements (e.g. <c>Tab</c> nodes, reported
    /// invisible and unbounded); DevFlow "taps" those by setting <c>Shell.CurrentItem</c>
    /// directly, bypassing the OnNavigating pipeline. Preferring visible matches makes sure
    /// we hit the real on-screen view instead. When the matched element itself is not
    /// tappable (e.g. a Label whose TapGestureRecognizer lives on an ancestor Border, as in
    /// NaluTabBar), the tap is retried on its ancestors.
    /// </remarks>
    public async Task TapByTextAsync(string text, TimeSpan? timeout = null)
    {
        var stopwatch = Stopwatch.StartNew();
        var effectiveTimeout = timeout ?? _defaultTimeout;

        var found = false;

        while (true)
        {
            var matches = await _client.QueryAsync(text: text).ConfigureAwait(false);

            // Only on-screen matches: text queries also hit abstract structure elements
            // (Shell's Tab, the Scaffold's ScaffoldRoot Title) that report IsVisible but have
            // no window bounds — tapping those spins until timeout.
            var element = matches.FirstOrDefault(m => m is { IsVisible: true, WindowBounds: { Width: > 0, Height: > 0 } });

            if (element is not null)
            {
                found = true;

                if (await _client.TapAsync(element.Id).ConfigureAwait(false))
                {
                    return;
                }

                // The matched element is not tappable itself: hit-test its center to get the
                // ancestor stack (innermost first) and tap the first ancestor that accepts it.
                // (The single-element endpoint drops ParentId, so we cannot walk the tree.)
                if (element.WindowBounds is { } wb)
                {
                    // Integral coordinates only: fractional values get culture-mangled somewhere
                    // in the transport (it-IT decimal comma → "249,3" reparsed as 2493 → empty
                    // off-screen hit test). Element centers don't need sub-dp precision anyway.
                    var hitTestJson = await _client.HitTestAsync(
                        Math.Round(wb.X + (wb.Width / 2)),
                        Math.Round(wb.Y + (wb.Height / 2))
                    ).ConfigureAwait(false);
                    using var hitTest = JsonDocument.Parse(hitTestJson);

                    // The hit-test stack is innermost-first but may interleave SIBLING branches
                    // (page content under floating chrome comes before the chrome's own stack):
                    // the matched element's ancestors are the entries AFTER it — start there,
                    // not at the top of the list.
                    var stack = hitTest.RootElement.GetProperty("elements").EnumerateArray().ToList();
                    var selfIndex = stack.FindIndex(e => e.GetProperty("id").GetString() == element.Id);

                    foreach (var ancestor in stack.Skip(selfIndex + 1).Take(5))
                    {
                        var ancestorId = ancestor.GetProperty("id").GetString();

                        if (ancestorId is not null && ancestorId != element.Id && await _client.TapAsync(ancestorId).ConfigureAwait(false))
                        {
                            return;
                        }
                    }
                }

                // A failed tap can mean the click handler THREW (the agent maps handler
                // exceptions to a generic tap failure) — e.g. a tab tap navigating while the
                // previous Shell animation is still committing. Transient: retry until timeout.
            }

            if (stopwatch.Elapsed >= effectiveTimeout)
            {
                throw found
                    ? new InvalidOperationException($"Tap on element with text '{text}' (and its ancestors) kept failing for {effectiveTimeout.TotalSeconds:0.#}s.")
                    : new TimeoutException($"Element with text '{text}' did not appear within {effectiveTimeout.TotalSeconds:0.#}s.");
            }

            await Task.Delay(_pollInterval).ConfigureAwait(false);
        }
    }

    /// <summary>Waits for the element and taps it.</summary>
    public async Task TapAsync(string automationId, TimeSpan? timeout = null)
    {
        var element = await WaitForElementAsync(automationId, timeout).ConfigureAwait(false);

        if (!await _client.TapAsync(element.Id).ConfigureAwait(false))
        {
            throw new InvalidOperationException($"Tap on '{automationId}' (element {element.Id}) failed.");
        }
    }

    /// <summary>
    /// Taps a navigation trigger until its target appears. Both failure modes are silent races,
    /// retried: Nalu ignores a navigation started while the previous one is still committing (and a
    /// page shows up in the tree before its commit completes), and an agent element id can stop
    /// resolving between the query and the tap (ids are recomputed per query, suffixed while an
    /// AutomationId is momentarily duplicated). A trigger that left the tree means the navigation
    /// IS underway: then it only waits. That is re-checked before EVERY re-tap — a tap reported
    /// as failed may still have run, and a slow navigation may commit after a missed wait.
    /// </summary>
    public async Task TapUntilAsync(string automationId, string targetAutomationId, TimeSpan? timeout = null)
    {
        for (var attempt = 0; attempt < 3; attempt++)
        {
            if (attempt > 0
                && (await FindElementAsync(targetAutomationId).ConfigureAwait(false) is not null
                    || await FindElementAsync(automationId).ConfigureAwait(false) is null))
            {
                break;
            }

            try
            {
                // A retry only taps a trigger that is still there: no full wait for one that left.
                await TapAsync(automationId, attempt == 0 ? null : TimeSpan.FromSeconds(2)).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is InvalidOperationException or TimeoutException && attempt < 2)
            {
                await Task.Delay(300).ConfigureAwait(false);

                continue;
            }

            if (await WaitForElementOrDefaultAsync(targetAutomationId, TimeSpan.FromSeconds(5)).ConfigureAwait(false) is not null)
            {
                break;
            }
        }

        await WaitForElementAsync(targetAutomationId, timeout).ConfigureAwait(false);
    }

    /// <summary>Programmatically focuses an element (raises the soft keyboard for inputs).</summary>
    public async Task FocusAsync(string automationId, TimeSpan? timeout = null)
    {
        var element = await WaitForElementAsync(automationId, timeout).ConfigureAwait(false);

        if (!await _client.FocusAsync(element.Id).ConfigureAwait(false))
        {
            throw new InvalidOperationException($"Focus on '{automationId}' (element {element.Id}) failed.");
        }
    }

    #region Android soft keyboard (host-side adb)

    private double? _androidDisplayScale;

    private static Task<string> RunAdbAsync(string arguments) => RunProcessAsync("adb", arguments);

    /// <summary>Runs a host-side tool and returns its stdout (adb, xcrun, axe…).</summary>
    private static async Task<string> RunProcessAsync(string fileName, string arguments)
    {
        using var process = Process.Start(new ProcessStartInfo(fileName, arguments)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false
        }) ?? throw new InvalidOperationException($"Failed to start {fileName}.");

        var output = await process.StandardOutput.ReadToEndAsync().ConfigureAwait(false);
        await process.WaitForExitAsync().ConfigureAwait(false);

        return output;
    }

    /// <summary>Whether the Android soft keyboard is currently visible (host-side adb dumpsys).</summary>
    public async Task<bool> IsAndroidSoftKeyboardVisibleAsync()
        => (await RunAdbAsync("shell dumpsys input_method").ConfigureAwait(false))
            .Contains("mInputShown=true", StringComparison.Ordinal);

    /// <summary>Polls until the Android soft keyboard reaches the expected visibility.</summary>
    public async Task WaitForAndroidSoftKeyboardAsync(bool visible, TimeSpan? timeout = null)
    {
        var deadline = DateTime.UtcNow + (timeout ?? _defaultTimeout);

        while (DateTime.UtcNow < deadline)
        {
            if (await IsAndroidSoftKeyboardVisibleAsync().ConfigureAwait(false) == visible)
            {
                return;
            }

            await Task.Delay(_pollInterval).ConfigureAwait(false);
        }

        throw new TimeoutException($"Android soft keyboard did not become {(visible ? "visible" : "hidden")} within {timeout ?? _defaultTimeout}.");
    }

    /// <summary>
    /// Whether the soft keyboard is up, on either platform: host-side <c>dumpsys</c> on Android,
    /// the harness's in-app <c>SoftKeyboardProbe</c> label on Apple platforms (UIKit exposes no
    /// host-side channel).
    /// </summary>
    public async Task<bool> IsSoftKeyboardVisibleAsync(string appleProbeAutomationId)
        => await IsAppleAsync().ConfigureAwait(false)
            ? (await FindElementAsync(appleProbeAutomationId).ConfigureAwait(false))?.Text == "keyboard:visible"
            : await IsAndroidSoftKeyboardVisibleAsync().ConfigureAwait(false);

    /// <summary>Waits until the soft keyboard reaches the expected visibility, on either platform.</summary>
    public async Task WaitForSoftKeyboardAsync(bool visible, string appleProbeAutomationId, TimeSpan? timeout = null)
    {
        if (!await IsAppleAsync().ConfigureAwait(false))
        {
            await WaitForAndroidSoftKeyboardAsync(visible, timeout).ConfigureAwait(false);

            return;
        }

        await WaitForTextAsync(
                appleProbeAutomationId,
                visible ? "keyboard:visible" : "keyboard:hidden",
                timeout
            )
            .ConfigureAwait(false);
    }

    /// <summary>
    /// A REAL input tap on either platform: adb <c>input tap</c> on Android, <c>axe tap</c> against
    /// the booted simulator on Apple platforms. Required for behaviors listening to raw window
    /// touches (e.g. <c>Page.HideSoftInputOnTapped</c>) — agent taps invoke handlers in-process and
    /// never travel the platform input pipeline, so they cannot exercise them.
    /// </summary>
    public async Task RealTapAsync(string automationId)
    {
        if (!await IsAppleAsync().ConfigureAwait(false))
        {
            await AndroidRealTapAsync(automationId).ConfigureAwait(false);

            return;
        }

        // axe resolves the element by accessibilityIdentifier (MAUI's AutomationId), so no
        // coordinate math — and no exposure to the decimal-comma mangling coordinates suffer.
        // "physical" = a touch down + up. axe's default for a plain element is its "simulator tap",
        // which reports success but is not delivered while the software keyboard is up (seen on
        // iOS 27.2 with axe 1.8.0: not even a keyboard key receives it) — and the keyboard being up
        // is exactly when the tap-to-dismiss tests need it.
        await RunProcessAsync("axe", $"tap --id {automationId} --tap-style physical --udid {await GetBootedSimulatorUdidAsync().ConfigureAwait(false)}").ConfigureAwait(false);
    }

    /// <summary>
    /// A REAL left-edge swipe on the simulator (axe HID injection), which is how the scaffold's
    /// INTERACTIVE POP is driven on Apple platforms — the iOS counterpart of Android's predictive
    /// back. The agent cannot stand in for it: the pop is a platform gesture recognizer reading raw
    /// touches, so nothing in-process reaches it.
    /// </summary>
    /// <remarks>
    /// The returned task tracks the gesture, and is deliberately NOT awaited internally: the peek
    /// page and the shared elements in flight only exist while the finger is down, so a test that
    /// wants to assert on them has to look while this runs. Await it to let the gesture finish.
    /// The default travel commits the pop (well past the presenter's 0.35 progress threshold);
    /// the duration is slow on purpose, to leave a window wide enough to observe.
    /// </remarks>
    public async Task<Task> BeginAppleEdgeSwipeBackAsync(double durationSeconds = 2.5, double travelRatio = 0.9)
    {
        var (width, height) = await GetWindowSizeAsync().ConfigureAwait(false);
        var udid = await GetBootedSimulatorUdidAsync().ConfigureAwait(false);

        // Start INSIDE the edge zone the recognizer gates on, and travel across the window.
        var arguments = FormattableString.Invariant(
            $"swipe --start-x 2 --start-y {height / 2:0} --end-x {width * travelRatio:0} --end-y {height / 2:0} --duration {durationSeconds:0.##} --udid {udid}"
        );

        return RunProcessAsync("axe", arguments);
    }

    private string? _bootedSimulatorUdid;

    /// <summary>
    /// The booted simulator's UDID, for host-side tools (axe) that require an explicit target.
    /// </summary>
    /// <remarks>
    /// Discovery takes the first booted device, which is ambiguous the moment a second simulator is
    /// up — a real situation when another run (or another agent) holds one. Set DEVFLOW_SIM_UDID to
    /// name the target explicitly; pair it with DEVFLOW_PORT, since a second app instance binds the
    /// +1000 fallback port rather than the platform one.
    /// </remarks>
    private async Task<string> GetBootedSimulatorUdidAsync()
    {
        if (_bootedSimulatorUdid is not null)
        {
            return _bootedSimulatorUdid;
        }

        if (Environment.GetEnvironmentVariable("DEVFLOW_SIM_UDID") is { Length: > 0 } configured)
        {
            return _bootedSimulatorUdid = configured;
        }

        var output = await RunProcessAsync("xcrun", "simctl list devices booted").ConfigureAwait(false);

        var match = System.Text.RegularExpressions.Regex.Match(output, @"\(([0-9A-F-]{36})\)\s+\(Booted\)");

        return _bootedSimulatorUdid = match.Success
            ? match.Groups[1].Value
            : throw new InvalidOperationException($"No booted simulator found. simctl said:\n{output}");
    }

    /// <summary>
    /// A REAL input tap at the element's center (adb <c>input tap</c>): required for behaviors
    /// listening to raw window touches (e.g. <c>Page.HideSoftInputOnTapped</c>) — agent taps
    /// invoke handlers programmatically and never travel the platform input pipeline.
    /// </summary>
    public async Task AndroidRealTapAsync(string automationId)
    {
        var bounds = await GetBoundsAsync(automationId).ConfigureAwait(false);
        var scale = await GetAndroidDisplayScaleAsync().ConfigureAwait(false);

        await RunAdbAsync($"shell input tap {(int)(bounds.CenterX * scale)} {(int)(bounds.CenterY * scale)}").ConfigureAwait(false);
    }

    /// <summary>
    /// A REAL tap at a window point (adb <c>input tap</c>): the only way to ask whether a touch
    /// LANDS somewhere, because the agent's own taps are in-process — they invoke an element's
    /// handlers directly and never consult hit-testing, so they cannot tell a transparent strip
    /// from one that swallows everything under it.
    /// </summary>
    public async Task AndroidRealTapAtPointAsync(double xDp, double yDp)
    {
        var scale = await GetAndroidDisplayScaleAsync().ConfigureAwait(false);

        await RunAdbAsync($"shell input tap {(int) (xDp * scale)} {(int) (yDp * scale)}").ConfigureAwait(false);
    }

    /// <summary>
    /// A REAL directional swipe across an element's center (adb <c>input swipe</c>): drives
    /// platform gesture recognizers (e.g. MAUI pan) with actual touch physics, which the
    /// agent's synthetic gestures lack.
    /// </summary>
    public async Task AndroidRealSwipeAsync(string automationId, double deltaXDp, double deltaYDp, int durationMs = 200)
    {
        var bounds = await GetBoundsAsync(automationId).ConfigureAwait(false);
        await AndroidRealSwipeAtPointAsync(bounds.CenterX, bounds.CenterY, deltaXDp, deltaYDp, durationMs).ConfigureAwait(false);
    }

    /// <summary>
    /// A REAL directional swipe from an explicit window point (dp): for elements whose CENTER
    /// sits offscreen (e.g. a tall scrollable inside a collapsed bottom sheet), anchor the
    /// gesture on a visible landmark instead.
    /// </summary>
    public async Task AndroidRealSwipeAtPointAsync(double startXDp, double startYDp, double deltaXDp, double deltaYDp, int durationMs = 200)
    {
        var scale = await GetAndroidDisplayScaleAsync().ConfigureAwait(false);

        var x1 = (int)Math.Round(startXDp * scale);
        var y1 = (int)Math.Round(startYDp * scale);
        var x2 = (int)Math.Round((startXDp + deltaXDp) * scale);
        var y2 = (int)Math.Round((startYDp + deltaYDp) * scale);

        await RunAdbAsync($"shell input swipe {x1} {y1} {x2} {y2} {durationMs}").ConfigureAwait(false);
    }

    /// <summary>
    /// A REAL drag from an explicit window point (dp), stepped by POSITION: discrete
    /// <c>input motionevent</c> waypoints in a single adb shell invocation, released where the
    /// last one left the finger. Use it when the outcome depends on HOW FAR the finger travelled.
    /// </summary>
    /// <remarks>
    /// <c>input swipe</c> (<see cref="AndroidRealSwipeAtPointAsync"/>) is stepped by TIME: it
    /// injects "where the finger should be by now" until its duration has elapsed, waiting for
    /// the app after each event. When the app's UI thread stalls on one of them, the clock runs
    /// out and nothing is left to send but the UP at the destination — the app sees DOWN, one
    /// small MOVE, UP. A view that settles a drag by its last MOVE (as a real finger's stream
    /// allows: the platform always delivers the final position as a MOVE) then judges a drag
    /// that never left its starting point. That is not hypothetical: late in a full-suite run
    /// the app holds thousands of views and every managed GC freezes its UI thread for the best
    /// part of a second — longer than the whole swipe.
    /// Waypoints cannot be skipped: each is injected however long the app took over the last.
    /// The per-command latency paces the drag, so it is a slow one — judged on distance, not as
    /// a flick.
    /// </remarks>
    public async Task AndroidRealDragAtPointAsync(double startXDp, double startYDp, double deltaXDp, double deltaYDp, int moveSteps = 5)
    {
        var scale = await GetAndroidDisplayScaleAsync().ConfigureAwait(false);

        // Integral device pixels only (the transport decimal-comma-mangles fractions on it-IT hosts).
        var fromX = (int)Math.Round(startXDp * scale);
        var fromY = (int)Math.Round(startYDp * scale);
        var toX = (int)Math.Round((startXDp + deltaXDp) * scale);
        var toY = (int)Math.Round((startYDp + deltaYDp) * scale);

        var script = new System.Text.StringBuilder($"shell input motionevent DOWN {fromX} {fromY}");

        for (var step = 1; step <= moveSteps; step++)
        {
            var x = fromX + ((toX - fromX) * step / moveSteps);
            var y = fromY + ((toY - fromY) * step / moveSteps);
            script.Append($" ; input motionevent MOVE {x} {y}");
        }

        script.Append($" ; input motionevent UP {toX} {toY}");

        await RunAdbAsync(script.ToString()).ConfigureAwait(false);
    }

    private async Task<double> GetAndroidDisplayScaleAsync()
    {
        if (_androidDisplayScale is not { } scale)
        {
            // "Physical density: 480" (an "Override density" line, when present, is the
            // effective one and comes last) → dp scale = density / 160.
            var output = await RunAdbAsync("shell wm density").ConfigureAwait(false);
            var densityLine = output.Split('\n').Last(line => line.Contains("density:", StringComparison.OrdinalIgnoreCase));
            scale = int.Parse(densityLine.Split(':')[^1].Trim(), CultureInfo.InvariantCulture) / 160.0;
            _androidDisplayScale = scale;
        }

        return scale;
    }

    /// <summary>
    /// A REAL long-press drag between two elements' centers, driven by discrete
    /// <c>input motionevent</c> steps in a single adb shell invocation — the only way to
    /// trigger ItemTouchHelper drag&amp;drop: synthetic agent gestures have no touch physics
    /// (no held long-press before the move), and the per-command injection latency provides
    /// the natural drag pacing.
    /// </summary>
    public async Task AndroidLongPressDragAsync(string fromAutomationId, string toAutomationId, int moveSteps = 8)
    {
        var from = await GetBoundsAsync(fromAutomationId).ConfigureAwait(false);
        var to = await GetBoundsAsync(toAutomationId).ConfigureAwait(false);
        var scale = await GetAndroidDisplayScaleAsync().ConfigureAwait(false);

        // Integral device pixels only (the transport decimal-comma-mangles fractions on it-IT hosts).
        var fromX = (int)Math.Round(from.CenterX * scale);
        var fromY = (int)Math.Round(from.CenterY * scale);
        var toX = (int)Math.Round(to.CenterX * scale);
        var toY = (int)Math.Round(to.CenterY * scale);

        var script = new System.Text.StringBuilder($"shell input motionevent DOWN {fromX} {fromY} ; sleep 0.8");

        for (var step = 1; step <= moveSteps; step++)
        {
            var x = fromX + ((toX - fromX) * step / moveSteps);
            var y = fromY + ((toY - fromY) * step / moveSteps);
            script.Append($" ; input motionevent MOVE {x} {y}");
        }

        // Settle at the destination before releasing so ItemTouchHelper commits the last move.
        script.Append($" ; sleep 0.3 ; input motionevent UP {toX} {toY}");

        await RunAdbAsync(script.ToString()).ConfigureAwait(false);
    }

    #endregion

    /// <summary>Waits for the (input) element and replaces its text.</summary>
    public async Task FillAsync(string automationId, string text, TimeSpan? timeout = null)
    {
        var element = await WaitForElementAsync(automationId, timeout).ConfigureAwait(false);

        if (!await _client.FillAsync(element.Id, text).ConfigureAwait(false))
        {
            throw new InvalidOperationException($"Fill on '{automationId}' (element {element.Id}) failed.");
        }
    }

    /// <summary>
    /// Fills and then VERIFIES the entry actually holds the text, retrying once. Use when a
    /// stale value silently changes the scenario's meaning (a fill that reports success but
    /// doesn't land was observed on the preview agent — e.g. a timeout entry left at "0"
    /// turned a bounded background-HTTP test into an eternal "pending").
    /// </summary>
    public async Task FillVerifiedAsync(string automationId, string text, TimeSpan? timeout = null)
    {
        for (var attempt = 1; ; attempt++)
        {
            await FillAsync(automationId, text, timeout).ConfigureAwait(false);

            if (await GetPropertyAsync(automationId, "Text").ConfigureAwait(false) == text)
            {
                return;
            }

            if (attempt == 2)
            {
                throw new InvalidOperationException($"Fill on '{automationId}' did not stick after {attempt} attempts (expected '{text}').");
            }

            await Task.Delay(_pollInterval).ConfigureAwait(false);
        }
    }

    /// <summary>Waits until no element with the given AutomationId is present in the visual tree.</summary>
    public async Task WaitForElementGoneAsync(string automationId, TimeSpan? timeout = null)
    {
        var stopwatch = Stopwatch.StartNew();
        var effectiveTimeout = timeout ?? _defaultTimeout;

        while (true)
        {
            if (await FindElementAsync(automationId).ConfigureAwait(false) is null)
            {
                return;
            }

            if (stopwatch.Elapsed >= effectiveTimeout)
            {
                throw new TimeoutException($"Element '{automationId}' was still present after {effectiveTimeout.TotalSeconds:0.#}s.");
            }

            await Task.Delay(_pollInterval).ConfigureAwait(false);
        }
    }

    /// <summary>Waits until the element's text equals the expected value.</summary>
    /// <summary>
    /// Drops leak-tracker residue so the next scenario's check is about ITSELF alone.
    /// </summary>
    /// <remarks>
    /// The tracker keeps survivors between checks, so one leaked object fails every test that
    /// follows it — including tests that never touch the leaked type, which then report a leak
    /// they had no part in. The failure count measures ORDERING rather than leaks (the same suite
    /// reported 6 or 14 failures purely by discovery order). Any suite asserting on LeaksLabel
    /// calls this FIRST, from a state where MainPage is up.
    /// </remarks>
    public async Task ResetLeakTrackerAsync()
    {
        // The tracker's controls live on MainPage, and a test does NOT start there: the previous
        // class may have left its own page open (its teardown resets, but nothing guarantees the
        // order, and a class that never resets leaves whatever it was showing). Getting back
        // first is what makes this callable from any InitializeAsync; ResetAsync no-ops when the
        // app is already home.
        await ResetAsync();
        await TapAsync("ForgiveLeaksButton");
        await WaitForTextAsync("LeaksLabel", "forgiven");
    }

    public async Task WaitForTextAsync(string automationId, string expectedText, TimeSpan? timeout = null)
    {
        var stopwatch = Stopwatch.StartNew();
        var effectiveTimeout = timeout ?? _defaultTimeout;

        while (true)
        {
            var element = await FindElementAsync(automationId).ConfigureAwait(false);

            if (element?.Text == expectedText)
            {
                return;
            }

            if (stopwatch.Elapsed >= effectiveTimeout)
            {
                throw new TimeoutException(
                    $"Element '{automationId}' text did not become '{expectedText}' within {effectiveTimeout.TotalSeconds:0.#}s. " +
                    $"Last value: '{element?.Text ?? "<element not found>"}'");
            }

            await Task.Delay(_pollInterval).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Waits until the element's text stops changing (two identical consecutive reads),
    /// e.g. for scroll-event counters to settle before asserting on them.
    /// </summary>
    public async Task<string?> WaitForStableTextAsync(string automationId, TimeSpan? timeout = null)
    {
        var stopwatch = Stopwatch.StartNew();
        var effectiveTimeout = timeout ?? _defaultTimeout;
        var previous = (await FindElementAsync(automationId).ConfigureAwait(false))?.Text;

        while (true)
        {
            await Task.Delay(_pollInterval).ConfigureAwait(false);
            var current = (await FindElementAsync(automationId).ConfigureAwait(false))?.Text;

            if (current is not null && current == previous)
            {
                return current;
            }

            if (stopwatch.Elapsed >= effectiveTimeout)
            {
                throw new TimeoutException(
                    $"Text of '{automationId}' did not stabilize within {effectiveTimeout.TotalSeconds:0.#}s. Last value: '{current}'");
            }

            previous = current;
        }
    }

    /// <summary>Waits until the element's text satisfies the given predicate.</summary>
    public async Task<string?> WaitForTextMatchAsync(string automationId, Func<string?, bool> predicate, TimeSpan? timeout = null)
    {
        var stopwatch = Stopwatch.StartNew();
        var effectiveTimeout = timeout ?? _defaultTimeout;
        string? lastText = null;

        while (true)
        {
            var element = await FindElementAsync(automationId).ConfigureAwait(false);
            lastText = element?.Text ?? lastText;

            if (element is not null && predicate(element.Text))
            {
                return element.Text;
            }

            if (stopwatch.Elapsed >= effectiveTimeout)
            {
                throw new TimeoutException(
                    $"Element '{automationId}' text did not satisfy the predicate within {effectiveTimeout.TotalSeconds:0.#}s. " +
                    $"Last value: '{lastText ?? "<element not found>"}'");
            }

            await Task.Delay(_pollInterval).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Reads the PLATFORM window system insets (DIPs) through the harness page's safe-area probe
    /// (<c>SafeAreaProbe</c> in the TestApp): taps its refresh button and parses the value label.
    /// </summary>
    /// <remarks>
    /// Insets are ground truth for safe-area assertions — without them a test can only assert
    /// inequalities that a dropped inset contribution still satisfies. A zero inset is a legal
    /// answer (inset-less devices): the CALLER decides whether to skip.
    /// </remarks>
    public async Task<(double Left, double Top, double Right, double Bottom)> GetSafeAreaInsetsAsync()
    {
        await TapAsync("SafeAreaProbeButton").ConfigureAwait(false);

        return await ReadProbeAsync("SafeAreaProbeValue").ConfigureAwait(false);
    }

    private async Task<(double Left, double Top, double Right, double Bottom)> ReadProbeAsync(string automationId)
    {
        var raw = await WaitForTextMatchAsync(
                          automationId,
                          text => text is not null && text.StartsWith("L:", StringComparison.Ordinal)
                      )
                      .ConfigureAwait(false);

        // "L:0 T:47 R:0 B:34" — whole DIPs, invariant by construction (the probe rounds before
        // formatting precisely so the agent's device-locale number serialization cannot mangle it).
        var parts = raw!.Split(' ', StringSplitOptions.RemoveEmptyEntries);

        double Component(string prefix)
            => parts.FirstOrDefault(p => p.StartsWith(prefix, StringComparison.Ordinal)) is { } part
               && int.TryParse(part[prefix.Length..], NumberStyles.Integer, CultureInfo.InvariantCulture, out var value)
                ? value
                : throw new InvalidOperationException($"Malformed safe-area probe value '{raw}'.");

        return (Component("L:"), Component("T:"), Component("R:"), Component("B:"));
    }

    /// <summary>
    /// Rotates the device through the harness's <c>OrientationProbe</c> and waits until the window
    /// has actually flipped.
    /// </summary>
    /// <remarks>
    /// Rotation is driven from INSIDE the app because no host-side tool can rotate an iOS
    /// simulator (simctl has no command, axe has no rotation subcommand, and the Simulator's own
    /// shortcut needs Accessibility trust the test host lacks). The wait is on the WINDOW's own
    /// geometry rather than the probe's label: a rotation request returns long before the window
    /// flips, and the label depends on a platform display-changed event that Android does not
    /// raise dependably when the activity handles the configuration change itself.
    /// </remarks>
    public async Task SetOrientationAsync(bool landscape, TimeSpan? timeout = null)
    {
        await TapAsync(landscape ? "OrientationLandscapeButton" : "OrientationPortraitButton").ConfigureAwait(false);

        var stopwatch = Stopwatch.StartNew();
        var effectiveTimeout = timeout ?? _defaultTimeout;

        while (true)
        {
            var size = await GetWindowSizeAsync().ConfigureAwait(false);

            if (size.Width > size.Height == landscape)
            {
                return;
            }

            if (stopwatch.Elapsed >= effectiveTimeout)
            {
                throw new TimeoutException(
                    $"The window did not rotate to {(landscape ? "landscape" : "portrait")} within {effectiveTimeout.TotalSeconds:0.#}s (last size {size.Width:0}x{size.Height:0}).");
            }

            await Task.Delay(_pollInterval).ConfigureAwait(false);
        }
    }

    /// <summary>Reads a property of the underlying MAUI element (e.g. "Text", "IsVisible").</summary>
    public async Task<string?> GetPropertyAsync(string automationId, string propertyName, TimeSpan? timeout = null)
    {
        var element = await WaitForElementAsync(automationId, timeout).ConfigureAwait(false);

        return await _client.GetPropertyAsync(element.Id, propertyName).ConfigureAwait(false);
    }

    /// <summary>
    /// Reads a NUMERIC property of the underlying MAUI element (e.g. a ScrollView's "ScrollY").
    /// </summary>
    /// <remarks>
    /// The transport formats doubles with the HOST culture ("284,6666" on it-IT), so the raw
    /// string cannot be parsed invariantly: the decimal separator is normalized first.
    /// </remarks>
    public async Task<double> GetDoublePropertyAsync(string automationId, string propertyName, TimeSpan? timeout = null)
    {
        var raw = await GetPropertyAsync(automationId, propertyName, timeout).ConfigureAwait(false);

        if (raw is null)
        {
            throw new InvalidOperationException($"Property '{propertyName}' of '{automationId}' returned no value.");
        }

        return double.Parse(raw.Replace(',', '.'), CultureInfo.InvariantCulture);
    }

    /// <summary>Scrolls (main scrollable when no AutomationId is provided).</summary>
    /// <remarks>
    /// Does NOT work on <c>VirtualScroll</c>: its platform root view is a container, not the
    /// native scroll view, and the DevFlow delta-scroll silently no-ops on it.
    /// Use <see cref="SwipeAsync"/> (or a page-side ScrollTo control) instead.
    /// </remarks>
    public async Task ScrollAsync(string? automationId = null, double deltaX = 0, double deltaY = 0)
    {
        string? elementId = null;

        if (automationId is not null)
        {
            var element = await WaitForElementAsync(automationId).ConfigureAwait(false);
            elementId = element.Id;
        }

        await _client.ScrollAsync(elementId, deltaX, deltaY).ConfigureAwait(false);
    }

    /// <summary>
    /// Performs a swipe gesture on the element ("up"/"down"/"left"/"right").
    /// This is the way to scroll a <c>VirtualScroll</c> by a delta (see <see cref="ScrollAsync"/> remarks).
    /// </summary>
    /// <remarks>
    /// <para>
    /// Direction semantics (verified on iOS DevFlow preview.12): vertically, "up" scrolls FORWARD
    /// (reveals content below); horizontally, "right" scrolls FORWARD (reveals content to the right).
    /// </para>
    /// <para>
    /// Synthetic swipes move the scroll position and raise Scrolled events, but do NOT emulate
    /// real touch physics: they cannot trigger pull-to-refresh, carousel paging snap, or
    /// dragging started/ended platform callbacks.
    /// </para>
    /// </remarks>
    public async Task SwipeAsync(string automationId, string direction, double? distance = null, int? durationMs = null)
    {
        var element = await WaitForElementAsync(automationId).ConfigureAwait(false);

        if (!await _client.GestureAsync("swipe", element.Id, direction, distance, durationMs).ConfigureAwait(false))
        {
            throw new InvalidOperationException($"Swipe {direction} on '{automationId}' (element {element.Id}) failed.");
        }
    }

    /// <summary>Captures a PNG screenshot (useful when diagnosing failing tests).</summary>
    public Task<byte[]?> ScreenshotAsync() => _client.ScreenshotAsync();

    /// <summary>Reads the app-side structured logs (diagnostics).</summary>
    public Task<string> GetLogsAsync(int limit = 100) => _client.GetLogsAsync(limit);

    /// <summary>Reads any MAUI property of an element (e.g. "Text", "Frame", "DesiredSize").</summary>
    public async Task<string?> GetElementPropertyAsync(string automationId, string propertyName)
    {
        var element = await WaitForElementAsync(automationId).ConfigureAwait(false);

        return await _client.GetPropertyAsync(element.Id, propertyName).ConfigureAwait(false);
    }

    /// <summary>Sets any MAUI property of an element (e.g. "Text", "IsVisible").</summary>
    public async Task<bool> SetElementPropertyAsync(string automationId, string propertyName, string value)
    {
        var element = await WaitForElementAsync(automationId).ConfigureAwait(false);

        return await _client.SetPropertyAsync(element.Id, propertyName, value).ConfigureAwait(false);
    }

    /// <summary>Captures a PNG screenshot cropped to a single element (used to produce the docs example images).</summary>
    public async Task<byte[]> ScreenshotElementAsync(string automationId)
    {
        var element = await WaitForElementAsync(automationId).ConfigureAwait(false);

        return await _client.ScreenshotAsync(elementId: element.Id).ConfigureAwait(false)
               ?? throw new InvalidOperationException($"Element screenshot of '{automationId}' failed.");
    }

    /// <summary>
    /// Samples several points of ONE screenshot, addressed as fractions (0..1) of the window —
    /// the only way to observe a page while it MOVES: the visual tree reports layout geometry,
    /// which a platform transform (a sliding page) never changes.
    /// One capture per call on purpose: points sampled from the same frame are comparable, points
    /// sampled from separate captures are not (the animation advances between them).
    /// </summary>
    public async Task<IReadOnlyList<(byte R, byte G, byte B)>> SampleWindowPixelsAsync(params (double X, double Y)[] points)
    {
        var png = await _client.ScreenshotAsync().ConfigureAwait(false)
                  ?? throw new InvalidOperationException("Screenshot capture failed.");

        using var bitmap = SKBitmap.Decode(png)
                           ?? throw new InvalidOperationException("Could not decode the screenshot PNG.");

        var samples = new (byte R, byte G, byte B)[points.Length];

        for (var i = 0; i < points.Length; i++)
        {
            var pixelX = Math.Clamp((int) Math.Round(points[i].X * (bitmap.Width - 1)), 0, bitmap.Width - 1);
            var pixelY = Math.Clamp((int) Math.Round(points[i].Y * (bitmap.Height - 1)), 0, bitmap.Height - 1);
            var color = bitmap.GetPixel(pixelX, pixelY);
            samples[i] = (color.Red, color.Green, color.Blue);
        }

        return samples;
    }

    /// <summary>
    /// Waits until the element is DISPLAYED and still is once a page transition would have
    /// finished — the honest question to ask after a navigation tap.
    /// A page that is LEAVING stays on screen for the whole of its motion (both platforms hold it
    /// there; Android used to tear it down at commit, which is what made a single sample look
    /// reliable), so "is the target displayed?" asked immediately can be answered by the page
    /// being navigated AWAY from — and a navigation that was silently dropped for arriving mid-transition then reads as successful.
    /// </summary>
    public async Task WaitForSettledDisplayAsync(string automationId, TimeSpan? timeout = null)
    {
        await WaitForBoundsAsync(automationId, b => b.Y > 0, timeout).ConfigureAwait(false);

        // Longer than any stock transition: what is still displayed after this is presented.
        await Task.Delay(400).ConfigureAwait(false);

        await WaitForBoundsAsync(automationId, b => b.Y > 0, TimeSpan.FromSeconds(2)).ConfigureAwait(false);
    }

    /// <summary>Gets the window-space bounds of an element (device-independent units).</summary>
    public async Task<ElementBounds> GetBoundsAsync(string automationId, TimeSpan? timeout = null)
    {
        var element = await WaitForElementAsync(automationId, timeout).ConfigureAwait(false);

        // Query results may carry stale/partial geometry: fetch the detailed element info.
        var detail = await _client.GetElementAsync(element.Id).ConfigureAwait(false) ?? element;
        var bounds = detail.WindowBounds ?? detail.Bounds;

        if (bounds is null)
        {
            throw new InvalidOperationException($"Element '{automationId}' has no bounds information.");
        }

        return new ElementBounds(bounds.X, bounds.Y, bounds.Width, bounds.Height);
    }

    /// <summary>Waits until the element's bounds satisfy the given predicate.</summary>
    public async Task<ElementBounds> WaitForBoundsAsync(
        string automationId,
        Func<ElementBounds, bool> predicate,
        TimeSpan? timeout = null)
    {
        var stopwatch = Stopwatch.StartNew();
        var effectiveTimeout = timeout ?? _defaultTimeout;

        while (true)
        {
            var bounds = await GetBoundsAsync(automationId).ConfigureAwait(false);

            if (predicate(bounds))
            {
                return bounds;
            }

            if (stopwatch.Elapsed >= effectiveTimeout)
            {
                throw new TimeoutException(
                    $"Bounds of '{automationId}' did not satisfy the predicate within {effectiveTimeout.TotalSeconds:0.#}s. Last bounds: {bounds}");
            }

            await Task.Delay(_pollInterval).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Waits until the element's bounds stop changing (two identical consecutive reads),
    /// e.g. for size/position animations to settle.
    /// </summary>
    public async Task<ElementBounds> WaitForStableBoundsAsync(string automationId, TimeSpan? timeout = null)
    {
        var stopwatch = Stopwatch.StartNew();
        var effectiveTimeout = timeout ?? _defaultTimeout;
        var previous = await GetBoundsAsync(automationId).ConfigureAwait(false);

        while (true)
        {
            await Task.Delay(_pollInterval).ConfigureAwait(false);
            var current = await GetBoundsAsync(automationId).ConfigureAwait(false);

            if (current == previous)
            {
                return current;
            }

            if (stopwatch.Elapsed >= effectiveTimeout)
            {
                throw new TimeoutException(
                    $"Bounds of '{automationId}' did not stabilize within {effectiveTimeout.TotalSeconds:0.#}s. Last bounds: {current}");
            }

            previous = current;
        }
    }

    /// <summary>
    /// Samples the pixel color at element-relative coordinates (device-independent units)
    /// from a FULL screenshot of the app window.
    /// </summary>
    /// <remarks>
    /// Element-scoped screenshots re-draw the view offscreen and can miss composited visual
    /// effects (verified: Android fading edges only render in the real frame), so sampling
    /// happens on the full capture using the element's window-space bounds.
    /// </remarks>
    public async Task<(byte R, byte G, byte B)> GetPixelColorAsync(string automationId, double x, double y)
    {
        var bounds = await GetBoundsAsync(automationId).ConfigureAwait(false);

        var png = await _client.ScreenshotAsync().ConfigureAwait(false)
                  ?? throw new InvalidOperationException("Screenshot capture failed.");

        using var bitmap = SKBitmap.Decode(png)
                           ?? throw new InvalidOperationException("Could not decode the screenshot PNG.");

        // Screenshots may be scaled: derive the factor from the window root width.
        var windowWidth = await GetWindowWidthAsync().ConfigureAwait(false);
        var scale = bitmap.Width / windowWidth;
        var pixelX = Math.Clamp((int) Math.Round((bounds.X + x) * scale), 0, bitmap.Width - 1);
        var pixelY = Math.Clamp((int) Math.Round((bounds.Y + y) * scale), 0, bitmap.Height - 1);
        var color = bitmap.GetPixel(pixelX, pixelY);

        return (color.Red, color.Green, color.Blue);
    }

    private async Task<double> GetWindowWidthAsync()
    {
        // The tree root may carry no bounds (observed on Android): use the first bounded element.
        var tree = await _client.GetTreeAsync(3).ConfigureAwait(false);

        static double? FindWidth(IEnumerable<ElementInfo> elements)
        {
            foreach (var element in elements)
            {
                var bounds = element.WindowBounds ?? element.Bounds;

                if (bounds is { Width: > 0 })
                {
                    return bounds.Width;
                }

                if (element.Children is { } children && FindWidth(children) is { } width)
                {
                    return width;
                }
            }

            return null;
        }

        return FindWidth(tree)
               ?? throw new InvalidOperationException("Could not determine the window width for pixel sampling.");
    }

    /// <summary>Window size in DIPs, derived from the first fully bounded element in the tree
    /// (the tree root may carry no bounds — same caveat as <see cref="GetWindowWidthAsync"/>).</summary>
    public async Task<(double Width, double Height)> GetWindowSizeAsync()
    {
        var tree = await _client.GetTreeAsync(3).ConfigureAwait(false);

        static (double Width, double Height)? FindSize(IEnumerable<ElementInfo> elements)
        {
            foreach (var element in elements)
            {
                var bounds = element.WindowBounds ?? element.Bounds;

                if (bounds is { Width: > 0, Height: > 0 })
                {
                    return (bounds.Width, bounds.Height);
                }

                if (element.Children is { } children && FindSize(children) is { } size)
                {
                    return size;
                }
            }

            return null;
        }

        return FindSize(tree)
               ?? throw new InvalidOperationException("Could not determine the window size.");
    }

    /// <summary>Waits until the sampled pixel color satisfies the given predicate (e.g. after a re-render).</summary>
    public async Task<(byte R, byte G, byte B)> WaitForPixelColorAsync(
        string automationId,
        double x,
        double y,
        Func<(byte R, byte G, byte B), bool> predicate,
        TimeSpan? timeout = null)
    {
        var stopwatch = Stopwatch.StartNew();
        var effectiveTimeout = timeout ?? _defaultTimeout;

        while (true)
        {
            var color = await GetPixelColorAsync(automationId, x, y).ConfigureAwait(false);

            if (predicate(color))
            {
                return color;
            }

            if (stopwatch.Elapsed >= effectiveTimeout)
            {
                throw new TimeoutException(
                    $"Pixel ({x:0.#},{y:0.#}) of '{automationId}' did not satisfy the predicate within " +
                    $"{effectiveTimeout.TotalSeconds:0.#}s. Last color: RGB({color.R},{color.G},{color.B})");
            }

            await Task.Delay(_pollInterval).ConfigureAwait(false);
        }
    }

    /// <summary>Navigates back (also closes the top-most modal page, e.g. a popup).</summary>
    /// <remarks>
    /// The agent's Back command only understands NavigationPage/Shell stacks: it refuses
    /// ("stack may be empty") on custom hosts like the Nalu Scaffold. Use
    /// <see cref="SystemBackAsync"/> to exercise the platform's real back channel.
    /// </remarks>
    public Task BackAsync() => _client.BackAsync();

    /// <summary>
    /// Presses the platform's system back button. On Android this injects a real key event via
    /// adb — exercising the OnBackPressedDispatcher exactly like a user would, host-agnostic.
    /// On other platforms it falls back to the agent's Back command.
    /// </summary>
    public async Task SystemBackAsync()
    {
        var platform = await GetPlatformAsync().ConfigureAwait(false);

        if (platform.Contains("android", StringComparison.OrdinalIgnoreCase))
        {
            var startInfo = new ProcessStartInfo("adb")
            {
                ArgumentList = { "shell", "input", "keyevent", "4" },
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };

            using var process = Process.Start(startInfo)
                                ?? throw new InvalidOperationException("Could not start 'adb' to send the system back key.");

            await process.WaitForExitAsync().ConfigureAwait(false);

            return;
        }

        await _client.BackAsync().ConfigureAwait(false);
    }

    /// <summary>
    /// Whether the Android device navigates by gestures (navigation_mode 2) — the predictive
    /// back gesture only exists there. False on other platforms.
    /// </summary>
    public async Task<bool> IsAndroidGestureNavigationAsync()
    {
        var platform = await GetPlatformAsync().ConfigureAwait(false);

        if (!platform.Contains("android", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var mode = await RunAdbAsync("shell", "settings", "get", "secure", "navigation_mode").ConfigureAwait(false);

        return mode.Trim() == "2";
    }

    /// <summary>
    /// The callback Android would hand a back press to in the TestApp's window right now, as the
    /// window's own dispatcher reports it (<c>dumpsys activity top</c>). With nothing registered
    /// by the app this is the activity's built-in one (<c>android.app.Activity…</c>) — the only
    /// state in which the system plays its back-to-home preview; as soon as anything in the app
    /// has an enabled <c>OnBackPressedCallback</c> it is AndroidX's instead. Null where the
    /// platform does not print that section (or the app has no window).
    /// </summary>
    public async Task<string?> GetAndroidTopBackCallbackAsync()
    {
        var dump = await RunAdbAsync("shell", "dumpsys", "activity", "top").ConfigureAwait(false);
        var start = dump.IndexOf($"ACTIVITY {_testAppId}/", StringComparison.Ordinal);

        if (start < 0)
        {
            return null;
        }

        // The dump lists the top activity of EVERY task: stop at the next one.
        var end = dump.IndexOf("\nTASK ", start, StringComparison.Ordinal);
        var section = end < 0 ? dump[start..] : dump[start..end];
        var match = System.Text.RegularExpressions.Regex.Match(section, @"WindowOnBackDispatcher:\s*Top Callback:\s*(\S+)");

        return match.Success ? match.Groups[1].Value : null;
    }

    /// <summary>
    /// What Android reports as resumed on top (<c>dumpsys activity activities</c>, one line per
    /// display). Empty when it reports nothing — adb failed, or a transition is in flight — which
    /// is "cannot tell", never "nothing is on top".
    /// </summary>
    private static async Task<IReadOnlyList<string>> GetAndroidTopResumedActivitiesAsync()
    {
        var activities = await RunAdbAsync("shell", "dumpsys", "activity", "activities").ConfigureAwait(false);

        return activities.Split('\n').Where(line => line.Contains("topResumedActivity", StringComparison.Ordinal)).ToList();
    }

    private static bool IsTestApp(string resumedActivity) => resumedActivity.Contains($"{_testAppId}/", StringComparison.Ordinal);

    /// <summary>Whether the TestApp's activity is the one Android has resumed on top.</summary>
    public async Task<bool> IsAndroidAppInForegroundAsync()
        => (await GetAndroidTopResumedActivitiesAsync().ConfigureAwait(false)).Any(IsTestApp);

    /// <summary>
    /// Waits until something else than the TestApp is resumed on top (it was sent to the
    /// background). Needs to SEE that other activity: a dump that names none does not count.
    /// </summary>
    public async Task WaitForAndroidAppBackgroundedAsync(TimeSpan? timeout = null)
    {
        var stopwatch = Stopwatch.StartNew();
        var effectiveTimeout = timeout ?? TimeSpan.FromSeconds(10);

        while (true)
        {
            var resumed = await GetAndroidTopResumedActivitiesAsync().ConfigureAwait(false);

            if (resumed.Count > 0 && !resumed.Any(IsTestApp))
            {
                return;
            }

            if (stopwatch.Elapsed > effectiveTimeout)
            {
                throw new TimeoutException(
                    resumed.Count == 0
                        ? $"Android reported no resumed activity for {effectiveTimeout.TotalSeconds:0.#}s (is adb reaching the device?)."
                        : $"The app was still in the foreground after {effectiveTimeout.TotalSeconds:0.#}s."
                );
            }

            await Task.Delay(_pollInterval).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Performs a SLOW committed predictive-back edge scrub (Android, gesture navigation) via
    /// discrete adb motion events. A plain 'input swipe' commits as a canned fling (and can even
    /// dispatch a second back); the stepped scrub is what exercises the peek-mount path.
    /// </summary>
    public async Task PredictiveBackScrubAsync()
    {
        var size = await RunAdbAsync("shell", "wm", "size").ConfigureAwait(false);
        var dimensions = size[(size.IndexOf(':') + 1)..].Trim().Split('x');
        var width = int.Parse(dimensions[0], CultureInfo.InvariantCulture);
        var height = int.Parse(dimensions[1], CultureInfo.InvariantCulture);

        var y = height / 2;
        var stops = new[] { 0.04, 0.1, 0.18, 0.28, 0.38, 0.48, 0.58 };

        var script = $"input motionevent DOWN 5 {y}; "
                     + string.Join("; ", stops.Select(s => $"input motionevent MOVE {(int) (width * s)} {y}"))
                     + $"; input motionevent UP {(int) (width * 0.58)} {y}";

        await RunAdbAsync("shell", script).ConfigureAwait(false);
    }

    /// <summary>
    /// Starts a predictive-back edge scrub and HOLDS it mid-way (DOWN + stepped MOVEs, no UP), so
    /// the caller can observe the peek state; finish with <see cref="PredictiveBackReleaseAsync"/>.
    /// </summary>
    public async Task PredictiveBackHoldAsync()
    {
        var (width, height) = await GetAndroidScreenSizeAsync().ConfigureAwait(false);
        var y = height / 2;
        var stops = new[] { 0.04, 0.1, 0.18, 0.28, 0.38 };

        var script = $"input motionevent DOWN 5 {y}; "
                     + string.Join("; ", stops.Select(s => $"input motionevent MOVE {(int) (width * s)} {y}"));

        await RunAdbAsync("shell", script).ConfigureAwait(false);
    }

    /// <summary>Releases a held predictive-back scrub: <paramref name="commit"/> lifts far out (back), otherwise it slides back to the edge and cancels.</summary>
    public async Task PredictiveBackReleaseAsync(bool commit)
    {
        var (width, height) = await GetAndroidScreenSizeAsync().ConfigureAwait(false);
        var y = height / 2;

        var script = commit
            ? $"input motionevent MOVE {(int) (width * 0.48)} {y}; input motionevent MOVE {(int) (width * 0.58)} {y}; input motionevent UP {(int) (width * 0.58)} {y}"
            : $"input motionevent MOVE {(int) (width * 0.2)} {y}; input motionevent MOVE {(int) (width * 0.05)} {y}; input motionevent UP 5 {y}";

        await RunAdbAsync("shell", script).ConfigureAwait(false);
    }

    private static async Task<(int Width, int Height)> GetAndroidScreenSizeAsync()
    {
        var size = await RunAdbAsync("shell", "wm", "size").ConfigureAwait(false);
        var dimensions = size[(size.IndexOf(':') + 1)..].Trim().Split('x');

        return (int.Parse(dimensions[0], CultureInfo.InvariantCulture), int.Parse(dimensions[1], CultureInfo.InvariantCulture));
    }

    private static async Task<string> RunAdbAsync(params string[] arguments)
    {
        var startInfo = new ProcessStartInfo("adb")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };

        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        using var process = Process.Start(startInfo)
                            ?? throw new InvalidOperationException("Could not start 'adb'.");

        var output = await process.StandardOutput.ReadToEndAsync().ConfigureAwait(false);
        await process.WaitForExitAsync().ConfigureAwait(false);

        return output;
    }

    #region App restart (host-side process control, restore tests)

    private const string _testAppId = "com.nalu.maui.testapp";

    /// <summary>
    /// KILLS and relaunches the TestApp — the §9 snapshot-restore flow needs a real process
    /// death (the in-app ResetButton keeps the process alive). Android: adb force-stop +
    /// launcher intent; iOS simulator: simctl terminate + launch. The agent connection is then
    /// re-established on the same platform's port pair (base / +1000 broker fallback), so the
    /// discovery can never latch onto another platform's app mid-restart.
    /// </summary>
    /// <summary>
    /// Fails when the agent we reached belongs to a DIFFERENT app.
    /// </summary>
    /// <remarks>
    /// Any agent-enabled app answers on the platform port, and the port is claimed by whoever
    /// starts first: the DailyHelper took 9223 twice in one session and the suite then drove IT,
    /// every test failing on its own 10s waits — three hundred vague failures and the better part
    /// of an hour for one wrong app. One clear failure here costs seconds.
    /// Tolerant by design: when the agent will not say who it is, the run continues.
    /// </remarks>
    private async Task EnsureAgentBelongsToTestAppAsync()
    {
        var appId = await ReadAgentAppIdAsync().ConfigureAwait(false);

        if (appId is null || appId.Contains(_testAppId, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        throw new InvalidOperationException(
            $"The DevFlow agent at {_client.BaseUrl} belongs to '{appId}', not the TestApp ('{_testAppId}'). "
            + "Another agent-enabled app holds the port (the DailyHelper is the usual culprit) — force-stop or "
            + "uninstall it, relaunch the TestApp, and check the agent's 'HTTP server started' log line carries "
            + "the TestApp's pid before re-running.");
    }

    /// <summary>The app id the agent reports, or null when this preview does not report one.</summary>
    private async Task<string?> ReadAgentAppIdAsync()
    {
        try
        {
            var status = await _client.GetStatusAsync().ConfigureAwait(false);

            return status is null ? null : FindAppId(status, depth: 0);
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>
    /// Reads the app id out of the status STRUCTURALLY rather than through a pinned property path:
    /// the agent is an experimental preview whose status shape moves between builds, and this file
    /// exists to absorb exactly that churn.
    /// </summary>
    private static string? FindAppId(object status, int depth)
    {
        if (depth > 2)
        {
            return null;
        }

        foreach (var property in status.GetType().GetProperties())
        {
            if (property.GetIndexParameters().Length > 0)
            {
                continue;
            }

            object? value;

            try
            {
                value = property.GetValue(status);
            }
            catch (Exception)
            {
                continue;
            }

            switch (value)
            {
                case string text when property.Name is "PackageId" or "BundleId" or "ApplicationId" or "AppId":
                    return text;

                case not null and not string when property.Name is "App" or "Application":
                    return FindAppId(value, depth + 1);
            }
        }

        return null;
    }

    /// <summary>
    /// Waits until the app is not merely CONNECTED but actually showing something.
    /// </summary>
    /// <remarks>
    /// The agent answers while the app is still starting: after a kill-and-relaunch it accepts a
    /// status call before any page is laid out, and taps sent into that gap land nowhere at all.
    /// The restore scenarios relaunch the app for a living and were the flakiest class in the
    /// suite — spinning through a convergence budget against a window that had not drawn yet.
    /// "Showing something" is the honest signal: at least one element with real window bounds.
    /// </remarks>
    public async Task WaitForAppForegroundAsync(TimeSpan? timeout = null)
    {
        var stopwatch = Stopwatch.StartNew();
        var effectiveTimeout = timeout ?? TimeSpan.FromSeconds(30);

        while (true)
        {
            try
            {
                var tree = await _client.GetTreeAsync().ConfigureAwait(false);

                if (HasRenderedElement(tree))
                {
                    return;
                }
            }
            catch (Exception) when (stopwatch.Elapsed < effectiveTimeout)
            {
                // Still coming up: the agent may refuse a tree while the window is being created.
            }

            if (stopwatch.Elapsed >= effectiveTimeout)
            {
                throw new TimeoutException(
                    $"The app was reachable but never drew anything within {effectiveTimeout.TotalSeconds:0.#}s "
                    + "— it is running without a presented window (still starting, or in the background).");
            }

            await Task.Delay(_pollInterval).ConfigureAwait(false);
        }
    }

    private static bool HasRenderedElement(IEnumerable<ElementInfo> elements)
        => elements.Any(element => (element.WindowBounds ?? element.Bounds) is { Height: > 0, Width: > 0 }
                                   || (element.Children is { } children && HasRenderedElement(children)));

    public async Task RestartAppAsync()
    {
        var platform = await GetPlatformAsync().ConfigureAwait(false);

        if (platform.Contains("android", StringComparison.OrdinalIgnoreCase))
        {
            await RunAdbAsync("shell", "am", "force-stop", _testAppId).ConfigureAwait(false);
            await RunAdbAsync("shell", "monkey", "-p", _testAppId, "-c", "android.intent.category.LAUNCHER", "1").ConfigureAwait(false);
        }
        else if (platform.Contains("ios", StringComparison.OrdinalIgnoreCase))
        {
            // Explicit device: 'booted' is ambiguous with a second simulator up (another run or
            // agent) — the kill/relaunch would land on the wrong one and this app would just keep running.
            var udid = await GetBootedSimulatorUdidAsync().ConfigureAwait(false);
            await RunSimctlAsync("terminate", udid, _testAppId).ConfigureAwait(false);
            await RunSimctlAsync("launch", udid, _testAppId).ConfigureAwait(false);
        }
        else
        {
            throw new NotSupportedException($"RestartAppAsync supports the Android emulator and the iOS simulator only (platform: {platform}).");
        }

        await ReconnectSamePlatformAsync().ConfigureAwait(false);

        // Reconnected is not ready: the caller's next tap must land on a window that exists.
        await WaitForAppForegroundAsync().ConfigureAwait(false);
    }

    private static async Task RunSimctlAsync(params string[] arguments)
    {
        var startInfo = new ProcessStartInfo("xcrun")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };

        startInfo.ArgumentList.Add("simctl");

        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        using var process = Process.Start(startInfo)
                            ?? throw new InvalidOperationException("Could not start 'xcrun simctl'.");

        // Failures tolerated on purpose: 'terminate' errors when the app is already dead.
        await process.WaitForExitAsync().ConfigureAwait(false);
    }

    private async Task ReconnectSamePlatformAsync()
    {
        var host = Environment.GetEnvironmentVariable("DEVFLOW_HOST") ?? "localhost";
        var currentPort = int.Parse(_client.BaseUrl[(_client.BaseUrl.LastIndexOf(':') + 1)..], CultureInfo.InvariantCulture);

        // The platform's port pair: base and the +1000 broker fallback (TIME_WAIT lingering).
        var basePort = currentPort >= 10000 ? currentPort - 1000 : currentPort;
        int[] candidatePorts = [basePort, basePort + 1000];

        var stopwatch = Stopwatch.StartNew();
        var timeout = TimeSpan.FromSeconds(60);

        while (true)
        {
            foreach (var port in candidatePorts)
            {
                var client = new AgentClient(host, port);

                try
                {
                    if (await client.GetStatusAsync().ConfigureAwait(false) is not null)
                    {
                        _client.Dispose();
                        _client = client;

                        return;
                    }
                }
                catch (Exception)
                {
                    // The relaunched app is not up yet: keep polling.
                }

                client.Dispose();
            }

            if (stopwatch.Elapsed >= timeout)
            {
                throw new InvalidOperationException(
                    $"The TestApp did not come back after the restart (ports {string.Join(", ", candidatePorts)})."
                );
            }

            await Task.Delay(_pollInterval).ConfigureAwait(false);
        }
    }

    #endregion

    #region Background/kill lifecycle (iOS simulator + physical device)

    private const string _settingsAppId = "com.apple.Preferences";
    private bool? _isPhysicalIos;
    private string? _deviceCtlId;

    /// <summary>True when the connected agent runs on a PHYSICAL iOS device.</summary>
    /// <remarks>
    /// Read STRUCTURALLY from the agent status (a "DeviceType" string equal to "Physical"
    /// anywhere in the first two levels) for the same reason as <see cref="FindAppId" />: the
    /// preview's status shape moves between builds and this file absorbs that churn.
    /// </remarks>
    public async Task<bool> IsPhysicalIosDeviceAsync()
    {
        if (_isPhysicalIos is { } cached)
        {
            return cached;
        }

        var platform = await GetPlatformAsync().ConfigureAwait(false);

        if (!platform.Contains("ios", StringComparison.OrdinalIgnoreCase))
        {
            return (_isPhysicalIos = false).Value;
        }

        var status = await _client.GetStatusAsync().ConfigureAwait(false);
        var deviceType = status is null ? null : FindStringProperty(status, "DeviceType", 0);

        return (_isPhysicalIos = string.Equals(deviceType, "Physical", StringComparison.OrdinalIgnoreCase)).Value;
    }

    private static string? FindStringProperty(object source, string propertyName, int depth)
    {
        if (depth > 2)
        {
            return null;
        }

        foreach (var property in source.GetType().GetProperties())
        {
            if (property.GetIndexParameters().Length > 0)
            {
                continue;
            }

            object? value;

            try
            {
                value = property.GetValue(source);
            }
            catch (Exception)
            {
                continue;
            }

            switch (value)
            {
                case string text when string.Equals(property.Name, propertyName, StringComparison.OrdinalIgnoreCase):
                    return text;

                case not null and not string when property.PropertyType.Namespace?.StartsWith("System", StringComparison.Ordinal) != true:
                    if (FindStringProperty(value, propertyName, depth + 1) is { } nested)
                    {
                        return nested;
                    }

                    break;
            }
        }

        return null;
    }

    /// <summary>
    /// The CoreDevice identifier for devicectl commands (DEVFLOW_DEVICE_ID overrides discovery,
    /// which takes the first available paired device).
    /// </summary>
    private async Task<string> GetDeviceCtlIdAsync()
    {
        if (_deviceCtlId is not null)
        {
            return _deviceCtlId;
        }

        if (Environment.GetEnvironmentVariable("DEVFLOW_DEVICE_ID") is { Length: > 0 } configured)
        {
            return _deviceCtlId = configured;
        }

        var output = await RunProcessAsync("xcrun", "devicectl list devices").ConfigureAwait(false);

        var match = System.Text.RegularExpressions.Regex.Match(
            output,
            @"([0-9A-Fa-f]{8}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{12})\s+available"
        );

        return _deviceCtlId = match.Success
            ? match.Groups[1].Value
            : throw new InvalidOperationException($"No available paired device found. devicectl said:\n{output}");
    }

    /// <summary>
    /// Sends the TestApp to the BACKGROUND by foregrounding the Settings app — the honest way to
    /// exercise background URL-session behavior (there is no direct "background it" command).
    /// On Android: the HOME key, which stops the activity without finishing it.
    /// </summary>
    public async Task BackgroundAppAsync()
    {
        if ((await GetPlatformAsync().ConfigureAwait(false)).Contains("android", StringComparison.OrdinalIgnoreCase))
        {
            await RunAdbAsync("shell", "input", "keyevent", "KEYCODE_HOME").ConfigureAwait(false);
            await WaitForAndroidAppBackgroundedAsync().ConfigureAwait(false);

            return;
        }

        if (await IsPhysicalIosDeviceAsync().ConfigureAwait(false))
        {
            await RunProcessAsync("xcrun", $"devicectl device process launch --device {await GetDeviceCtlIdAsync().ConfigureAwait(false)} {_settingsAppId}").ConfigureAwait(false);
        }
        else
        {
            await RunSimctlAsync("launch", await GetBootedSimulatorUdidAsync().ConfigureAwait(false), _settingsAppId).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Brings the TestApp back to the FOREGROUND (launch activates an already-running app on
    /// both simctl and devicectl) and waits until the agent answers with a rendered window.
    /// On Android: the launcher intent, which brings the stopped task back to the front.
    /// </summary>
    public async Task ForegroundAppAsync(TimeSpan? timeout = null)
    {
        if ((await GetPlatformAsync().ConfigureAwait(false)).Contains("android", StringComparison.OrdinalIgnoreCase))
        {
            await RunAdbAsync("shell", "monkey", "-p", _testAppId, "-c", "android.intent.category.LAUNCHER", "1").ConfigureAwait(false);

            // The agent answers from a stopped activity too, and its tree still has sizes: only
            // Android can say the activity is resumed on top again.
            var stopwatch = Stopwatch.StartNew();
            var effectiveTimeout = timeout ?? TimeSpan.FromSeconds(10);

            while (!await IsAndroidAppInForegroundAsync().ConfigureAwait(false))
            {
                if (stopwatch.Elapsed > effectiveTimeout)
                {
                    throw new TimeoutException($"The app did not come back to the foreground within {effectiveTimeout.TotalSeconds:0.#}s.");
                }

                await Task.Delay(_pollInterval).ConfigureAwait(false);
            }

            await WaitForAgentReadyAsync(timeout).ConfigureAwait(false);

            return;
        }

        if (await IsPhysicalIosDeviceAsync().ConfigureAwait(false))
        {
            await RunProcessAsync("xcrun", $"devicectl device process launch --device {await GetDeviceCtlIdAsync().ConfigureAwait(false)} {_testAppId}").ConfigureAwait(false);
        }
        else
        {
            await RunSimctlAsync("launch", await GetBootedSimulatorUdidAsync().ConfigureAwait(false), _testAppId).ConfigureAwait(false);
        }

        await WaitForAgentReadyAsync(timeout).ConfigureAwait(false);
    }

    /// <summary>
    /// KILLS the TestApp the way a crash/jetsam does (SIGKILL on devices, simctl terminate on
    /// simulators): background URL-session tasks SURVIVE this — unlike a user's app-switcher
    /// swipe, which cancels them by design.
    /// </summary>
    public async Task KillAppAsync()
    {
        if (await IsPhysicalIosDeviceAsync().ConfigureAwait(false))
        {
            var deviceId = await GetDeviceCtlIdAsync().ConfigureAwait(false);
            var processes = await RunProcessAsync("xcrun", $"devicectl device info processes --device {deviceId}").ConfigureAwait(false);

            // The main executable only — PlugIns (widget appex) lines also carry the app name.
            var match = System.Text.RegularExpressions.Regex.Match(
                processes,
                @"(?m)^\s*(\d+)\s+\S*Nalu\.Maui\.TestApp\.app/Nalu\.Maui\.TestApp\s*$"
            );

            if (!match.Success)
            {
                throw new InvalidOperationException("The TestApp process was not found on the device — is it running?");
            }

            await RunProcessAsync("xcrun", $"devicectl device process signal --device {deviceId} --pid {match.Groups[1].Value} --signal SIGKILL").ConfigureAwait(false);
        }
        else
        {
            await RunSimctlAsync("terminate", await GetBootedSimulatorUdidAsync().ConfigureAwait(false), _testAppId).ConfigureAwait(false);
        }
    }

    /// <summary>Relaunches the TestApp after <see cref="KillAppAsync" /> and waits for the agent.</summary>
    public Task RelaunchAppAsync(TimeSpan? timeout = null) => ForegroundAppAsync(timeout);

    /// <summary>
    /// Waits until the agent answers again AND the app has drawn something — required after any
    /// foreground/relaunch, since the agent is unreachable while the app is suspended. Retries
    /// the platform's port PAIR (base / +1000) because a relaunch after a kill can land on the
    /// fallback port while the base lingers in TIME_WAIT — on a physical device that requires a
    /// second forward: <c>iproxy 10224 10224</c> next to the base one.
    /// </summary>
    public async Task WaitForAgentReadyAsync(TimeSpan? timeout = null)
    {
        await ReconnectSamePlatformAsync().ConfigureAwait(false);
        await WaitForAppForegroundAsync(timeout).ConfigureAwait(false);
    }

    #endregion

    /// <summary>
    /// Brings the app back to the test-selection page.
    /// Uses the "ResetButton" overlay added by the TestApp to every test page.
    /// </summary>
    /// <remarks>
    /// Retried, because a test hands the app over mid-flight more often than not: an async
    /// navigation the test did not wait for can still be settling, and while it is, the page it
    /// is leaving is a second live copy of everything the reset looks for — same automation ids,
    /// same "Exit" text, and a tap on the departing copy does nothing at all. A second attempt a
    /// moment later finds only the page that stayed. A reset that gave up after one silent tap
    /// failed the test that had already passed, and every test after it until the app drifted
    /// back on its own.
    /// </remarks>
    public async Task ResetAsync()
    {
        for (var attempt = 1; attempt <= 3; attempt++)
        {
            // Already on the main page?
            if (await FindElementAsync("TestName").ConfigureAwait(false) is not null)
            {
                return;
            }

            await TryResetOnceAsync().ConfigureAwait(false);

            if (await WaitForElementOrDefaultAsync("TestName", TimeSpan.FromSeconds(4)).ConfigureAwait(false) is not null)
            {
                return;
            }
        }

        // Nothing worked: fail with the tree, which says what the app is actually showing.
        await WaitForElementAsync("TestName", TimeSpan.FromSeconds(2)).ConfigureAwait(false);
    }

    /// <summary>One reset attempt: the decorated overlay, the Shell-style "Exit" button, or back.</summary>
    private async Task TryResetOnceAsync()
    {
        var resetButton = await WaitForElementOrDefaultAsync("ResetButton", TimeSpan.FromSeconds(2)).ConfigureAwait(false);

        if (resetButton is null)
        {
            // Scaffold- and Shell-based test pages have no decorated ResetButton: they expose an
            // app-reset button with text "Exit" on every page instead.
            var exitButtons = (await _client.QueryAsync(text: "Exit").ConfigureAwait(false))
                              .Where(e => e.IsVisible)
                              .ToList();

            if (exitButtons.Count > 0)
            {
                // LAST, not first: when a departing page overlaps the arriving one, the tree
                // still carries both and the arriving page is the later of the two.
                await _client.TapAsync(exitButtons[^1].Id).ConfigureAwait(false);

                return;
            }

            // A modal page (e.g. a popup left open by a failed test) may be covering the test page.
            await _client.BackAsync().ConfigureAwait(false);
            resetButton = await WaitForElementOrDefaultAsync("ResetButton", TimeSpan.FromSeconds(2)).ConfigureAwait(false);
        }

        if (resetButton is not null)
        {
            await _client.TapAsync(resetButton.Id).ConfigureAwait(false);
        }
    }

    /// <summary>Resets the app and opens the test page registered with the given [TestPage] name.</summary>
    public async Task OpenTestPageAsync(string testPageName)
    {
        await ResetAsync().ConfigureAwait(false);
        await FillAsync("TestName", testPageName).ConfigureAwait(false);
        await TapAsync("RunTestButton").ConfigureAwait(false);
    }

    private async Task<IReadOnlyList<string>> GetKnownAutomationIdsAsync()
    {
        try
        {
            var tree = await _client.GetTreeAsync().ConfigureAwait(false);
            var ids = new List<string>();
            CollectAutomationIds(tree, ids);

            return ids.Distinct().Take(50).ToList();
        }
        catch (Exception)
        {
            return [];
        }
    }

    private static void CollectAutomationIds(IEnumerable<ElementInfo> elements, List<string> ids)
    {
        foreach (var element in elements)
        {
            if (!string.IsNullOrEmpty(element.AutomationId))
            {
                ids.Add(element.AutomationId);
            }

            if (element.Children is { } children)
            {
                CollectAutomationIds(children, ids);
            }
        }
    }
}
