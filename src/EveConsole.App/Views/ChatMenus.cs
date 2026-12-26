using System.Globalization;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.VisualTree;
using EveConsole.Localization;
using EveConsole.Services.Online;

namespace EveConsole.Views;

/// <summary>The right-click menus of the chat tools.</summary>
internal static class ChatMenus
{
    public static MenuItem Line(string header, Func<Task> act)
    {
        var item = new MenuItem { Header = header };
        item.Click += async (_, _) => await act();
        return item;
    }

    /// <summary>
    /// Opens the menu on what was right-clicked, and only while it is open. ⚠️ Closed when the window stops being the one
    /// in use: a menu is a topmost window of its own and would otherwise sit over the next program.
    /// </summary>
    public static void Show(Control at, List<Control> lines)
    {
        if (lines.Count == 0) return;

        var menu = new ContextMenu { ItemsSource = lines };
        var window = TopLevel.GetTopLevel(at) as Window;
        void Leave(object? s, EventArgs a) => menu.Close();
        if (window is not null) window.Deactivated += Leave;
        menu.Closed += (_, _) =>
        {
            at.ContextMenu = null;
            if (window is not null) window.Deactivated -= Leave;
        };
        at.ContextMenu = menu;
        menu.Open(at);
    }

    /// <summary>Whether a right-click is on text that is selected, where copying that is what it is for.</summary>
    public static bool IsOnSelection(ContextRequestedEventArgs e) =>
        (e.Source as Avalonia.Visual)?.GetSelfAndVisualAncestors().OfType<SelectableTextBlock>().FirstOrDefault() is { SelectedText.Length: > 0 };

    /// <summary>What can be done with an EVEChat message, for whoever is reading it.</summary>
    /// <param name="tell">Shows how it went, or why it did not.</param>
    /// <param name="thread">Opens its thread. Null where there is none to open.</param>
    /// <param name="direct">Writes to its author. Null where that is what this is already.</param>
    public static List<Control> ForMessage(Control view, EveChatSaid said, Action<string> tell, Action? thread, Action? direct)
    {
        var (session, m) = (said.Session, said.Message);
        var channel = session.ChannelOf(m.ChannelId);
        var text    = ChatWords.Shown(m);
        var lines   = new List<Control>();

        if (thread is not null) lines.Add(Line(EveChatText.MenuThread, () => { thread(); return Task.CompletedTask; }));
        if (text.Length > 0) lines.Add(Line(EveChatText.MenuCopy, async () =>
        {
            if (TopLevel.GetTopLevel(view)?.Clipboard is { } clipboard) await clipboard.SetTextAsync(text);
        }));
        if (said.IsOwn) return lines;

        if (direct is not null && session.State is { Settings.Directs: true }) lines.Add(Line(GroupChatText.MenuDirectMessage, () => { direct(); return Task.CompletedTask; }));
        if (lines.Count > 0) lines.Add(new Separator());
        lines.Add(Line(EveChatText.MenuReport, async () =>
        {
            if (Owner() is { } owner && await new ReportDialog(m.Author.Name, channel is null ? EveChatText.ReportDirectNote : EveChatText.ReportChannelNote).ShowDialog<ReportRequest?>(owner) is { } report)
                Tell(await session.ReportAsync(m.Id, report), EveChatText.Reported);
        }));
        if (channel is null && session.DirectOf(m.ChannelId) is { } between)
            lines.Add(Line(Named(between.Blocked ? EveChatText.MenuUnblock : EveChatText.MenuBlock), async () =>
            {
                if (between.Blocked || await AskAsync(Named(EveChatText.ConfirmBlock))) Tell(await session.BlockAsync(m.Author.Id, !between.Blocked), "");
            }));
        if (channel is { MayModerate: true })
        {
            lines.Add(new Separator());
            lines.Add(Line(EveChatText.TakeDown, async () =>
            {
                if (await AskAsync(Named(EveChatText.ConfirmTakeDown))) Tell(await session.RemoveAsync(m.Id), "");
            }));
            lines.Add(Line(Named(EveChatText.MenuMute), async () =>
            {
                if (Owner() is { } owner && await new MuteDialog(m.Author, channel, session.State is { Admin: true }).ShowDialog<ChatMute?>(owner) is { } mute)
                    Tell(await session.MuteAsync(mute), EveChatText.Saved);
            }));
        }
        return lines;

        Window? Owner() => TopLevel.GetTopLevel(view) as Window;
        async Task<bool> AskAsync(string message) => Owner() is { } owner && await new ConfirmDialog(message).ShowDialog<bool>(owner);
        string Named(string words) => string.Format(CultureInfo.CurrentCulture, words, m.Author.Name);
        void Tell<T>(OnlineAnswer<T> answer, string done) where T : class => tell(answer.Ok ? done : answer.Error ?? "");
    }
}
