# Scaffold Transitions, Shared Elements & Modals

Every page transition in the Scaffold is Nalu-driven: declarative specs, seekable
animations, interactive gestures on both platforms — no Shell/Fragment animation quirks.

## Page transitions

A `ScaffoldPageTransition` declares how the **pushed** page enters (`Enter` motion: fractional
translation, scale, opacity), what the covered page does behind it (`Behind`), and the
duration. The pop plays the same spec in reverse. The **interactive gestures** (iOS edge
swipe, Android predictive back) deliberately do NOT replay custom specs: a horizontal drag
scrubs the standard slide so the page tracks the finger — the page's own spec plays on
programmatic pushes and pops.

Built-in specs: `Default` (the stock slide from the right, the page behind counter-sliding 35%
out to the left), `SlideUpFade`, `ZoomFade`, `SlideFromBottom` (the modal default), `None`.

```xml
<!-- Scaffold-wide -->
<nalu:Scaffold nalu:Scaffold.PageTransition="{x:Static nalu:ScaffoldPageTransition.Default}">

<!-- Or per page (the spec belongs to the PUSHED page) -->
<ContentPage nalu:Scaffold.PageTransition="{x:Static nalu:ScaffoldPageTransition.SlideUpFade}">
```

Custom specs are plain records:

```csharp
public static readonly ScaffoldPageTransition Reveal = new(
    Enter: new ScaffoldTransitionMotion(FractionY: 0.05, Opacity: 0),
    Behind: new ScaffoldTransitionMotion(Scale: 0.97, Opacity: 0.9),
    DurationSeconds: 0.3);
```

## Shared elements

Tag any view on both pages with the same `Scaffold.TransitionName` — matching pairs fly
between their geometries during push and pop, riding the standard slide:

<img src="assets/images/scaffold-shared-elements.gif" width="300" alt="Hero photo, temperature and icon flying between the card and the detail page" />

*The card's photo, temperature, icon — and even the darkening scrim — fly between the two
layouts on push and pop.*

```xml
<!-- List page: the card photo -->
<Image nalu:Scaffold.TransitionName="weather-photo" Source="..." Aspect="AspectFill" />

<!-- Detail page: the full-bleed hero -->
<Image nalu:Scaffold.TransitionName="weather-photo" Source="..." Aspect="AspectFill" />
```

The engines (custom on both platforms) are built for **truthful flights**:

- Flights travel between the *visible* geometries — clipped/parallaxed content flies as the
  user sees it, not as its unclipped frame says.
- **Image pairs** morph their aspect crop; corner rounding follows (a rounded card un-rounds
  as it expands, including MAUI `Border` clipping).
- **Any other pair** (labels at different font sizes, scrims, boxes) cross-fades between
  rendered copies along the path, stacked in the same order as the live layouts.
- Pair your header **scrims** too (same `TransitionName` on both) so photo dimming stays
  constant mid-flight.
- Unmatched pairs and not-yet-laid-out targets gracefully fall back to the plain slide.

> [!IMPORTANT]
> **Size a shared element to its content.** A flight travels between the two views' *bounds*,
> and the rendered copy is stretched to fill them. A `Label` left at its container's default
> `HorizontalOptions="Fill"` is mostly empty space: paired across two pages it is the same width
> on both, so a font-size change makes the pair differ only in HEIGHT — and the glyphs stretch
> vertically instead of scaling. Give both sides `HorizontalOptions="Start"` (or `Center`/`End`,
> or an explicit size) so the bounds actually describe the text:
>
> ```xml
> <!-- Both pages: bounds that track the glyphs, so the morph scales instead of stretching -->
> <Label nalu:Scaffold.TransitionName="heroTitle" Text="Bot hero"
>        FontSize="14" HorizontalOptions="Start" />
> ```
>
> The same applies to any pair whose two sides differ on only one axis — a box that changes
> height but not width will squash rather than grow.

## Depth cues

Stacked motions (push, pop, and both interactive gestures) carry one automatic depth cue,
identical on iOS and Android: the page revealed **beneath** sits under a well-visible dim
proportional to how covered it still is, lifting as the top page departs. Side-by-side motions
(root switches) get no cue — those pages are adjacent, not stacked.

## Interactive gestures

- **iOS edge-swipe pop**: leading-edge pan (RTL-aware) scrubs the standard slide — including
  shared-element flights — under the finger; release either completes (dispatching the pop
  through the engine) or cancels. On pages whose model implements `ILeavingGuard` the swipe
  simply does not engage — use the back button, which runs the guard.
- **Android predictive back**: the system back gesture peeks the page below — padded for
  where it will land (its own nav/tab bar footprints, not the scrubbed page's) — and scrubs
  the pop under the finger, **including shared-element flights**: matching
  `Scaffold.TransitionName` pairs fly between the two pages driven by the gesture, complete
  with the settle on commit, and reverse home on cancel. Committing hands off to the engine
  pop (guards honored, `enableOnBackInvokedCallback` required). At a root page with nothing
  open the Scaffold claims no back at all, so the system plays its own back-to-home preview —
  unless the app asked for back there (`OnBackPressed` delegates, or a Scaffold subclass
  overriding `OnBackButtonPressed`), see [Android back interop](#android-back-interop).

Neither gesture engages while one of the Scaffold's own overlays is open (popup, bottom sheet,
flyout, tab bar panel): back belongs to the overlay there, and one that opens under a finger
already scrubbing sends the page back to rest. For anything the Scaffold cannot see — typically
a popup presented by another library — say so yourself with `IsInteractiveBackEnabled`:

```csharp
scaffold.IsInteractiveBackEnabled = false; // while the foreign popup is up
scaffold.IsInteractiveBackEnabled = true;  // once it is gone
```

It holds back the *scrub*, not back itself: on iOS the edge swipe simply does not engage, on
Android the gesture completes without a preview and then counts as a plain back press — see
[Android back interop](#android-back-interop) for who gets to handle it.

## Android back interop

Predictive back requires `android:enableOnBackInvokedCallback="true"` in the manifest — and
that opt-in is **application-wide**: every window of the app (dialogs and third-party popup
windows included) switches to the new back dispatch and stops receiving the legacy
`KEYCODE_BACK`. The Scaffold plays well with the rest of the ecosystem on top of that:

- **The Scaffold's callback keeps itself topmost** on the activity's `OnBackPressedDispatcher`.
  Libraries register permanently-enabled callbacks of their own (analytics SDKs, popup
  frameworks); if one sits above the Scaffold's it swallows the predictive stream in its empty
  `Started`/`Progressed` defaults — pages still pop, but the scrub silently never runs.
- **`AndroidLifecycle.OnBackPressed` delegates keep working.** MAUI's activity only calls those
  delegates while its own window content can consume back (a Shell, a `NavigationPage`), which
  is not the case under a Scaffold — so the Scaffold pumps the event itself: delegates run first,
  and one that returns `true` wins over every Scaffold concern — no overlay is dismissed, no
  page is popped, no leaving guard is consulted. When nothing at all consumes, the press is
  re-dispatched below, exactly like MAUI's own handling.
  The one press that skips the delegates is a predictive-back scrub the user completed: by then
  the page is most of the way out, and that press is the pop it previewed.
  Those delegates have a price at root pages: to be able to call them the Scaffold has to keep
  claiming back there too, and a claimed back gets no system back-to-home preview (the app
  still leaves on back, the preview just does not play). An app that registers none keeps the
  preview — the delegate .NET MAUI itself adds to every app does not count. The same price is
  charged by anything else that keeps a back callback enabled on the activity, such as the SDKs
  of the next point.
  A Scaffold subclass that overrides `OnBackButtonPressed` is served the same way, at the same
  price: the override sees back at root pages too — return `true` to consume the press (an
  exit confirmation, say), call the base otherwise. (.NET MAUI 10.0.110 and later claim back
  themselves for a window page with such an override. So that the override and the delegates
  are not asked twice about one press, at a root page the Scaffold then leaves it to MAUI to
  ask them — which MAUI does after any other back callback registered above its own has had
  its turn, as in an app without a Scaffold.)
  `Scaffold` itself does not override `OnBackButtonPressed` — on those MAUI versions doing so
  would take the back-to-home preview away from every root page — so calling
  `SendBackButtonPressed()` on a plain Scaffold does nothing: pop through `INavigationService`.
- **SDKs that capture back with a permanently-enabled callback** (typically analytics/
  guide SDKs): a callback that is always enabled and only overrides `HandleOnBackPressed`
  breaks the predictive scrub for the whole app when it happens to sit topmost — so the
  Scaffold deliberately stays above it, and such an SDK then only receives the presses
  nothing else consumes. To keep feeding it back presses, bridge it from the app with an
  observing delegate — the Scaffold invokes these first, including on the presses that pop
  pages (a completed predictive-back scrub aside, as noted above):

  ```csharp
  builder.ConfigureLifecycleEvents(events => events.AddAndroid(android =>
      android.OnBackPressed(activity =>
      {
          // Forward to your SDK's tracking API here.
          return false; // observe, never consume
      })));
  ```

- **Third-party popups living in the activity's own window** (a view laid over the page,
  rather than a window of its own): the Scaffold cannot tell such a popup is there, so on its
  own it treats back as a page-back — the gesture scrubs the page away from under the popup.
  Hand back to the popup from the app, in two moves: turn `IsInteractiveBackEnabled` off while
  the popup is up, and close it from an `OnBackPressed` delegate that returns `true`.

  ```csharp
  // 1. No back scrub while a popup is up — wire this to your popup library's notifications.
  void OnPopupStackChanged(int openPopups)
      => scaffold.IsInteractiveBackEnabled = openPopups == 0;

  // 2. Back closes the popup, and only the popup (`popups` stands for your library's service).
  builder.ConfigureLifecycleEvents(events => events.AddAndroid(android =>
      android.OnBackPressed(activity =>
      {
          if (!popups.HasOpenPopup)
          {
              return false;
          }

          popups.CloseTopmost();

          return true; // consumed: the page under the popup stays
      })));
  ```

  The delegate is needed even when the library closes its popups on back by itself: it usually
  does so from a callback registered once on the activity's dispatcher, which ends up *below*
  the Scaffold's (see the first point) and never hears a press the Scaffold consumed. (That
  delegate is an app delegate like any other: it trades away the back-to-home preview at root
  pages, as described above.)
- **Third-party popups hosted in their own window** (some vendors present popups as separate
  focusable windows): while such a popup is focused, the system delivers back to *that*
  window — if the vendor never registered an `OnBackInvokedCallback` there, back does nothing.
  No library on the activity window (Nalu included) can intercept this; until the vendor adds
  predictive-back support, restore the old close-on-back behavior from the app:

  ```csharp
  #if ANDROID
  // Wire these to your popup's Opened/Closed events.
  Android.Window.IOnBackInvokedCallback? _popupBackCallback;

  void OnPopupOpened(object? sender, EventArgs e)
  {
      if (!OperatingSystem.IsAndroidVersionAtLeast(33)
          || (sender as IElement)?.Handler?.PlatformView is not Android.Views.View view
          || view.FindOnBackInvokedDispatcher() is not { } dispatcher)
      {
          return;
      }

      _popupBackCallback = new PopupBackCallback(() =>
      {
          // Close through your vendor's API — or stay vendor-agnostic and synthesize the
          // legacy key the popup's window still understands (verified against DevExpress
          // dropdown windows on Android 16):
          var now = Android.OS.SystemClock.UptimeMillis();
          view.DispatchKeyEvent(new(now, now, Android.Views.KeyEventActions.Down, Android.Views.Keycode.Back, 0));
          view.DispatchKeyEvent(new(now, now, Android.Views.KeyEventActions.Up, Android.Views.Keycode.Back, 0));
      });
      dispatcher.RegisterOnBackInvokedCallback(0 /* PRIORITY_DEFAULT */, _popupBackCallback);
  }

  void OnPopupClosed(object? sender, EventArgs e)
  {
      if (OperatingSystem.IsAndroidVersionAtLeast(33)
          && _popupBackCallback is { } callback
          && (sender as IElement)?.Handler?.PlatformView is Android.Views.View view)
      {
          view.FindOnBackInvokedDispatcher()?.UnregisterOnBackInvokedCallback(callback);
          _popupBackCallback = null;
      }
  }

  sealed class PopupBackCallback(Action onBack) : Java.Lang.Object, Android.Window.IOnBackInvokedCallback
  {
      public void OnBackInvoked() => onBack();
  }
  #endif
  ```

## Modal pages

Modals are **navigation**, not overlays — same stack, same lifecycle, different presentation:

```xml
<ContentPage nalu:Scaffold.PageMode="Modal">              <!-- Default | Modal | DismissableModal -->
```

- `Modal` presents with `SlideFromBottom` (override with a page transition), hides the back
  chevron and drawer buttons, and blocks system back entirely (Android back/predictive back,
  iOS edge swipe) — dismissal is programmatic only.
- `DismissableModal` additionally shows the close (X) button and lets the Android system back
  dismiss; both route through the navigation engine (guards and lifecycle run). Interactive
  previews stay disabled for both modal modes — on iOS the X is the only gesture-free
  affordance.
- Push and pop modals with regular navigations (`Push<MyModalPageModel>()` / `Pop()`); the nav
  bar context exposes `IsModal` / `IsCloseButtonVisible` for custom bars.

## Notes

- Tab/root switches don't use the page spec: neighbouring roots slide in the direction of
  travel, roots in different areas cross-fade.
- Navigating while the soft keyboard is open dismisses it before the swap on both platforms.
- Transitions with and without shared elements move identically — the flights ride the same
  page motion.
