namespace Nalu.Maui.TestApp.Tests;

/// <summary>
/// Makes the NEXT soft-keyboard animation lose its early frames on demand, and reports how far the
/// focused input fell behind the keyboard while it moved. Android only.
/// </summary>
/// <remarks>
/// <para>
/// A keyboard animation that drops frames is what a busy device produces, and it is where
/// per-frame keyboard handling goes wrong: a surface resized frame by frame suddenly takes most of
/// the keyboard's travel in one step. Loading the host does not reproduce that on demand (the
/// frame that matters is one of the first two); holding the UI thread inside one of the
/// animation's progress callbacks does — the animation is time-based, so the next frame the app
/// sees is that much further along.
/// </para>
/// <para>
/// The stall goes into the first frame that carries a non-zero keyboard inset: the animator
/// re-bases its start time on its very first frame precisely to absorb a slow start, so a stall
/// there would be compensated away.
/// </para>
/// <para>
/// The callback sits on the window's content view (<c>android.R.id.content</c>): below the
/// DecorView, where the scaffold's own callback lives, and above MAUI's root, whose callback stops
/// the dispatch. It continues on its subtree, so neither sees a difference.
/// </para>
/// </remarks>
internal static class SoftKeyboardFrameDropper
{
    /// <summary>Label text before anything was requested.</summary>
    public const string IdleText = "drop:idle";

    /// <summary>Label text while the next keyboard animation is due to lose its early frames.</summary>
    public const string ArmedText = "drop:armed";

    /// <summary>
    /// Prefix of the label text once that animation has ended, followed by the furthest the focused
    /// input's bottom edge was found BELOW the keyboard's top edge at the start of a frame (dp,
    /// 0 when it never was).
    /// </summary>
    public const string DonePrefix = "drop:done lag:";

    private static readonly List<WeakReference<Label>> _labels = [];
    private static string _state = IdleText;

    /// <summary>A label reporting the dropper's state (<see cref="IdleText"/>, <see cref="ArmedText"/>, <see cref="DonePrefix"/>…).</summary>
    public static Label CreateLabel(string automationId)
    {
        var label = new Label { Text = _state, AutomationId = automationId, FontSize = 11 };
        _labels.Add(new WeakReference<Label>(label));

        return label;
    }

    private static void SetState(string state)
    {
        _state = state;

        for (var i = _labels.Count - 1; i >= 0; i--)
        {
            if (_labels[i].TryGetTarget(out var label))
            {
                label.Text = state;
            }
            else
            {
                _labels.RemoveAt(i);
            }
        }
    }

    /// <summary>
    /// Arms the dropper: the next keyboard animation holds the UI thread for <paramref name="stall"/>
    /// in its first moving frame. One-shot. Does nothing where it is not supported (the state
    /// stays <see cref="IdleText"/>).
    /// </summary>
    public static void DropEarlyFramesOfNextKeyboardAnimation(TimeSpan stall)
    {
#if ANDROID
        if (Microsoft.Maui.ApplicationModel.Platform.CurrentActivity?.FindViewById(Android.Resource.Id.Content) is not { } host)
        {
            return;
        }

        // Per content view: an activity that was re-created brings a new one.
        if (_host is null || !_host.TryGetTarget(out var installed) || !ReferenceEquals(installed, host))
        {
            _callback = new Callback();
            _host = new WeakReference<Android.Views.View>(host);
            AndroidX.Core.View.ViewCompat.SetWindowInsetsAnimationCallback(host, _callback);
        }

        _callback!.Arm(stall);
        SetState(ArmedText);
#endif
    }

#if ANDROID
    private static WeakReference<Android.Views.View>? _host;
    private static Callback? _callback;

    private sealed class Callback() : AndroidX.Core.View.WindowInsetsAnimationCompat.Callback(DispatchModeContinueOnSubtree)
    {
        private TimeSpan _stall;
        private bool _armed;
        private bool _tracking;
        private int _previousImePx;
        private int _lagPx;

        public void Arm(TimeSpan stall)
        {
            _stall = stall;
            _armed = true;
            _tracking = false;
        }

        private static bool IsIme(AndroidX.Core.View.WindowInsetsAnimationCompat? animation)
            => animation is not null && (animation.TypeMask & AndroidX.Core.View.WindowInsetsCompat.Type.Ime()) != 0;

        public override AndroidX.Core.View.WindowInsetsCompat OnProgress(
            AndroidX.Core.View.WindowInsetsCompat insets,
            IList<AndroidX.Core.View.WindowInsetsAnimationCompat> runningAnimations)
        {
            if ((!_armed && !_tracking) || !runningAnimations.Any(IsIme))
            {
                return insets;
            }

            var imePx = insets.GetInsets(AndroidX.Core.View.WindowInsetsCompat.Type.Ime())?.Bottom ?? 0;

            if (_tracking)
            {
                // What is on screen now is the PREVIOUS frame's layout: measure the input against
                // the keyboard's edge of that frame.
                _lagPx = Math.Max(_lagPx, FocusedInputBelowKeyboardPx(_previousImePx));
            }
            else if (imePx > 0)
            {
                _armed = false;
                _tracking = true;
                _lagPx = 0;
                Thread.Sleep(_stall);
            }

            _previousImePx = imePx;

            return insets;
        }

        public override void OnEnd(AndroidX.Core.View.WindowInsetsAnimationCompat animation)
        {
            base.OnEnd(animation);

            if (_tracking && IsIme(animation))
            {
                _tracking = false;

                var density = Microsoft.Maui.ApplicationModel.Platform.CurrentActivity?.Resources?.DisplayMetrics?.Density ?? 1;
                SetState(FormattableString.Invariant($"{DonePrefix}{_lagPx / density:0}"));
            }
        }

        private static int FocusedInputBelowKeyboardPx(int imePx)
        {
            if (imePx <= 0
                || Microsoft.Maui.ApplicationModel.Platform.CurrentActivity is not { CurrentFocus: { } focus, Window.DecorView: { } decor })
            {
                return 0;
            }

            var location = new int[2];
            focus.GetLocationInWindow(location);

            return Math.Max(0, location[1] + focus.Height - (decor.Height - imePx));
        }
    }
#endif
}
