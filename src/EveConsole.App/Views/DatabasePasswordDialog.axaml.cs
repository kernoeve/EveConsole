using Avalonia.Controls;
using Avalonia.Interactivity;
using EveConsole.Localization;
using EveConsole.Services;

namespace EveConsole.Views;

/// <summary>
/// Asked at startup when the saved database password can't be read: it is in a desktop keyring
/// that isn't running or didn't give it, or it was protected for another account or computer.
///
/// <para>⚠️ Before anything connects. Without it, startup connected with no password and stopped
/// on the server's "no password has been provided" error, which says nothing of the keyring the
/// password is waiting in. This says where it is and what can be done: start or unlock the
/// keyring and try again, or type it in.</para>
/// </summary>
public partial class DatabasePasswordDialog : Window
{
    private SecretUnreadable _why;

    /// <summary>True when the password can now be read, or a new one was saved: startup carries on.</summary>
    public bool CarryOn { get; private set; }

    public DatabasePasswordDialog(SecretUnreadable why)
    {
        InitializeComponent();
        Show(why);
        Opened += (_, _) => PasswordBox.Focus();
    }

    private void Show(SecretUnreadable why)
    {
        _why = why;
        var server = AppConfig.PostgresServerName();
        ExplainText.Text = string.Format(why switch
        {
            SecretUnreadable.NoKeyring => ShellText.DbPasswordNoKeyring,
            SecretUnreadable.KeyringDidNotGiveIt => ShellText.DbPasswordKeyringDidNotGive,
            _ => ShellText.DbPasswordProtectedElsewhere,
        }, server);
        // Only a keyring can change its mind: one started or unlocked meanwhile.
        RetryButton.IsVisible = why is SecretUnreadable.NoKeyring or SecretUnreadable.KeyringDidNotGiveIt;
    }

    private void OnPasswordChanged(object? sender, TextChangedEventArgs e) =>
        UseButton.IsEnabled = !string.IsNullOrEmpty(PasswordBox.Text);

    private void OnQuit(object? sender, RoutedEventArgs e)
    {
        CarryOn = false;
        Close();
    }

    private async void OnTryAgain(object? sender, RoutedEventArgs e)
    {
        // ⚠️ Off the UI thread, as at startup: asking the keyring runs secret-tool, and a locked
        // keyring may wait on its own unlock prompt. The buttons wait with it.
        RetryButton.IsEnabled = UseButton.IsEnabled = QuitButton.IsEnabled = false;
        SecretUnreadable why;
        try { why = await Task.Run(AppConfig.PostgresPasswordUnreadable); }
        finally
        {
            RetryButton.IsEnabled = QuitButton.IsEnabled = true;
            UseButton.IsEnabled = !string.IsNullOrEmpty(PasswordBox.Text);
        }
        if (why == SecretUnreadable.None)
        {
            CarryOn = true;
            Close();
            return;
        }
        Show(why);
        StatusText.Text = ShellText.DbPasswordStillUnreadable;
        StatusText.IsVisible = true;
    }

    private void OnUse(object? sender, RoutedEventArgs e)
    {
        var password = PasswordBox.Text;
        if (string.IsNullOrEmpty(password)) return;
        AppConfig.SetPostgresPassword(password);
        CarryOn = true;
        Close();
    }
}
