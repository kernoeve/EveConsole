using System.Globalization;
using Avalonia.Controls;
using Avalonia.Interactivity;
using EveConsole.Agent;
using EveConsole.Services;

namespace EveConsole.Views;

/// <summary>
/// Asks the capsuleer about something the agent wants to do (<see cref="AgentConfirmation"/>). On top and without an owner, as
/// an alarm's window is: they may have asked for it by voice with the game in front. ⚠️ It never takes the keyboard, so what is
/// being typed into the game can't agree to anything.
/// </summary>
public partial class AgentConfirmWindow : Window
{
    private bool _allowed;

    public AgentConfirmWindow() => InitializeComponent();

    /// <summary>True only for a click on Allow; closing it, or being closed when <paramref name="ct"/> is cancelled, is a no.</summary>
    public static Task<bool> AskAsync(AgentRequest request, CancellationToken ct)
    {
        var window = new AgentConfirmWindow { DataContext = request with { Facts = [.. request.Facts.Select(f => f with { Value = Plain(f.Value) })] } };
        var answer = new TaskCompletionSource<bool>();
        window.Show();
        var closing = ct.Register(() => OnUi.Post(window.Close));
        window.Closed += (_, _) =>
        {
            closing.Dispose();
            answer.TrySetResult(window._allowed);
        };
        return answer.Task;
    }

    /// <summary>Characters that aren't seen, or that turn the text around them the other way, shown as a box: what is agreed to is what is read.</summary>
    private static string Plain(string text) =>
        string.Concat(text.Select(c => char.GetUnicodeCategory(c) is UnicodeCategory.Format or UnicodeCategory.Control && c is not ('\n' or '\r' or '\t') ? '□' : c));

    private void OnAllow(object? sender, RoutedEventArgs e) { _allowed = true; Close(); }
    private void OnDeny(object? sender, RoutedEventArgs e)  => Close();
}
