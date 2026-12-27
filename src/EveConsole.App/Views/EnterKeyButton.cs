using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using EveConsole.Localization;
using EveConsole.Services;

namespace EveConsole.Views;

/// <summary>Whether Enter sends or starts a new line, as an icon that is lit while it does the last: see <see cref="EnterKey"/>.</summary>
public sealed class EnterKeyButton : Button
{
    public EnterKeyButton()
    {
        Classes.Add("icon");
        Content = new Viewbox { Width = 15, Height = 15, Child = new Avalonia.Controls.Shapes.Path { Width = 20, Height = 20, Data = Geometry.Parse("M17 4 V11 H4 M8 6.5 L3.5 11 L8 15.5") } };
        Show();
    }

    protected override Type StyleKeyOverride => typeof(Button);

    protected override void OnClick()
    {
        EnterKey.Breaks = !EnterKey.Breaks;
        base.OnClick();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        EnterKey.Changed += Show;
        Show();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        EnterKey.Changed -= Show;
    }

    private void Show()
    {
        Classes.Set("on", EnterKey.Breaks);
        ToolTip.SetTip(this, EnterKey.Breaks ? EveChatText.EnterBreaksTip : EveChatText.EnterSendsTip);
    }
}
