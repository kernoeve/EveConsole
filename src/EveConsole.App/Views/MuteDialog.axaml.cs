using System.Globalization;
using Avalonia.Controls;
using Avalonia.Interactivity;
using EveConsole.Localization;
using EveConsole.Services;
using EveConsole.Services.Online;

namespace EveConsole.Views;

/// <summary>Asks for how long somebody may not post, and where. Null if cancelled.</summary>
public partial class MuteDialog : Window
{
    private readonly OnlineCharacter _who = new(0, "");

    public MuteDialog() => InitializeComponent();

    /// <param name="everywhere">Whether they can be stopped on the whole server, which is for its admins.</param>
    public MuteDialog(OnlineCharacter who, ChatChannel channel, bool everywhere) : this()
    {
        _who = who;
        AboutText.Text        = string.Format(CultureInfo.CurrentCulture, EveChatText.MuteTitle, who.Name);
        HowLong.ItemsSource   = new Choice<int?>[] { new(60, EveChatText.MuteHour), new(24 * 60, EveChatText.MuteDay), new(7 * 24 * 60, EveChatText.MuteWeek), new(null, EveChatText.MutedForever) };
        HowLong.SelectedIndex = 1;
        Place.ItemsSource     = new Choice<string?>[] { new(channel.Id, "#" + channel.Name), new(null, EveChatText.Everywhere) };
        Place.SelectedIndex   = 0;
        WherePart.IsVisible   = everywhere;
    }

    private void OnMute(object? sender, RoutedEventArgs e) =>
        Close(new ChatMute(_who.Id, (Place.SelectedItem as Choice<string?>)?.Value, (HowLong.SelectedItem as Choice<int?>)?.Value, Why.Text?.Trim() ?? ""));

    private void OnCancel(object? sender, RoutedEventArgs e) => Close(null);
}
