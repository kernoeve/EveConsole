using Avalonia;
using Avalonia.Controls;

namespace EveConsole.Views;

/// <summary>For a view whose tool reads its data when it is opened and at no other time.</summary>
internal static class Returning
{
    /// <summary>Away for this long, a tab reads its data again. For less, it is left exactly as it was.</summary>
    public static readonly TimeSpan Stale = TimeSpan.FromMinutes(5);

    /// <summary>
    /// Calls <paramref name="then"/> when the view comes back on screen after being off it for
    /// <paramref name="away"/> or longer. Not the first time: opening it has a load of its own.
    /// </summary>
    public static void AfterBeingAway(this Control view, TimeSpan away, Action then)
    {
        long? left = null;
        view.DetachedFromVisualTree += (_, _) => left = Environment.TickCount64;
        view.AttachedToVisualTree   += (_, _) =>
        {
            if (left is { } since && Environment.TickCount64 - since >= away.TotalMilliseconds) then();
            left = null;
        };
    }
}
