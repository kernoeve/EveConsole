using Avalonia.Controls;
using Avalonia.Input;

namespace EveConsole.Views;

/// <summary>
/// A conversation's messages. ⚠️ A list takes the arrows, Space and Enter for choosing a line, also when they come from
/// a box in one: a message changed where it stands could have no spaces typed in it.
/// </summary>
public sealed class ChatLineList : ListBox
{
    protected override Type StyleKeyOverride => typeof(ListBox);

    protected override Control CreateContainerForItemOverride(object? item, int index, object? recycleKey) => new Line();
    protected override bool NeedsContainerOverride(object? item, int index, out object? recycleKey) => NeedsContainer<Line>(item, out recycleKey);

    protected override void OnKeyDown(KeyEventArgs e) { if (e.Source is not TextBox) base.OnKeyDown(e); }

    private sealed class Line : ListBoxItem
    {
        protected override Type StyleKeyOverride => typeof(ListBoxItem);
        protected override void OnKeyDown(KeyEventArgs e) { if (e.Source is not TextBox) base.OnKeyDown(e); }
    }
}
