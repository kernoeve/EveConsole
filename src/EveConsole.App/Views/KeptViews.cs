using System.Runtime.CompilerServices;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Templates;
using Avalonia.VisualTree;
using EveConsole.ViewModels;

namespace EveConsole.Views;

/// <summary>
/// Gives each open tab one view for as long as it is open, so coming back to a tab finds it as it
/// was left: scrolled, sorted, opened out and sized. The view goes with the tab to the other side or
/// to another window, and goes when the tab is closed.
///
/// <para>⚠️ A view not showing is out of the visual tree, not hidden in it: tools stop their timers
/// and their reading when they leave the tree, and take them up again when they return.</para>
/// </summary>
internal sealed class KeptViews(ContentControl host, Func<ToolTab?> showing) : IDataTemplate
{
    private static readonly ConditionalWeakTable<ToolTab, Control> Kept = [];

    public bool Match(object? data) => data is not null;

    public Control? Build(object? data)
    {
        if (data is null || showing() is not { } tab || !ReferenceEquals(tab.ViewModel, data)) return null;
        if (Kept.TryGetValue(tab, out var kept))
        {
            // The side it was on may not have let go of it yet.
            if (kept.GetVisualParent() is ContentPresenter { TemplatedParent: ContentControl old }) old.Content = null;
            return kept;
        }

        var view = host.DataTemplates.FirstOrDefault(t => t.Match(data))?.Build(data);
        if (view is null) return null;
        // Its own, not the one handed down: that is taken away each time it leaves the tree, and
        // every list in it would empty and forget where it was.
        view.DataContext = data;
        Kept.Add(tab, view);
        tab.Closed += () =>
        {
            Kept.Remove(tab);
            view.DataContext = null;   // Lets go of a view model that outlives its tab.
        };
        return view;
    }
}
