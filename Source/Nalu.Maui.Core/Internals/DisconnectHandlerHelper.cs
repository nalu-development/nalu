using System.ComponentModel;
using System.Reflection;
using System.Runtime.CompilerServices;
using Microsoft.Extensions.Logging;

#pragma warning disable CS0618 // Type or member is obsolete
#pragma warning disable CS1591 // Missing XML comment for publicly visible type or member

namespace Nalu.Internals;

[EditorBrowsable(EditorBrowsableState.Never)]
public static class DisconnectHandlerHelper
{
    // .NET10 https://github.com/dotnet/runtime/pull/114881
    // [UnsafeAccessor("Microsoft.Maui.Platform.ViewExtensions", UnsafeAccessorKind.StaticMethod, Name = "OnUnloaded")]
    // internal static IDisposable OnUnloaded(IElement element, Action action)

    // Reflection for now: unlike the accessor above, a method MAUI renames or removes leaves a null
    // here and DisconnectHandlers falls back to a plain disconnect instead of throwing.
    private static readonly Func<IElement, Action, IDisposable>? _onUnloaded =
        typeof(Microsoft.Maui.Platform.ViewExtensions).GetMethod(
            "OnUnloaded",
            BindingFlags.Static | BindingFlags.NonPublic, [typeof(IElement), typeof(Action)]
        )?.CreateDelegate<Func<IElement, Action, IDisposable>>();

    public static void DisconnectHandlers(IView view)
    {
        if (view is VisualElement { IsLoaded: true } && _onUnloaded is not null)
        {
            _onUnloaded(view, () =>
            {
                SafeDisconnectHandlers(view);
            });
        }
        else
        {
            SafeDisconnectHandlers(view);
        }
    }

    private static void SafeDisconnectHandlers(IView view)
    {
        try
        {
            view.DisconnectHandlers();
        }
        catch (Exception ex)
        {
            // Log the exception or handle it as needed
            Application.Current?.GetLogger<IViewHandler>()
                       ?.LogError(ex, "Error disconnecting handlers for view: {ViewType}", view.GetType().Name);
        }
    }

    [UnsafeAccessor(UnsafeAccessorKind.StaticField, Name = "StaticId")]
    public static extern ref Guid GetUnsafeStaticField();
}
