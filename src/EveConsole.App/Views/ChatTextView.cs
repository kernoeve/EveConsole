using Avalonia;
using Avalonia.Controls;
using EveConsole.Services.Online;

namespace EveConsole.Views;

/// <summary>An EVEChat message's words, with their formatting: see <see cref="MarkdownRenderer.RenderChat"/>.</summary>
public sealed class ChatTextView : ContentControl
{
    public static readonly StyledProperty<EveChatSaid?> SaidProperty = AvaloniaProperty.Register<ChatTextView, EveChatSaid?>(nameof(Said));

    public EveChatSaid? Said { get => GetValue(SaidProperty); set => SetValue(SaidProperty, value); }

    protected override Type StyleKeyOverride => typeof(ContentControl);

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == SaidProperty)
            Content = Said is { Message.Body.Length: > 0 } said ? MarkdownRenderer.RenderChat(said.Message, said.Session.Me.CharacterId) : null;
    }
}
