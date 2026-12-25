using System.Globalization;
using Avalonia.Controls;
using Avalonia.Interactivity;
using EveConsole.Localization;
using EveConsole.Services;
using EveConsole.Services.Online;

namespace EveConsole.Views;

/// <summary>Asks what is wrong with something another person posted. Null if cancelled.</summary>
public partial class ReportDialog : Window
{
    private static readonly Choice<string>[] Reasons =
    [
        new(ReportReason.Spam,         CommunityText.ReasonSpam),
        new(ReportReason.Abuse,        CommunityText.ReasonAbuse),
        new(ReportReason.PersonalInfo, CommunityText.ReasonPersonalInfo),
        new(ReportReason.Scam,         CommunityText.ReasonScam),
        new(ReportReason.Wrong,        CommunityText.ReasonWrong),
        new(ReportReason.Other,        CommunityText.ReasonOther),
    ];

    public ReportDialog() : this("") { }

    public ReportDialog(string author)
    {
        InitializeComponent();
        AboutText.Text = string.Format(CultureInfo.CurrentCulture, CommunityText.ReportAbout, author);
        Reason.ItemsSource = Reasons;
        Reason.SelectedIndex = 0;
    }

    private void OnSend(object? sender, RoutedEventArgs e) =>
        Close(new ReportRequest((Reason.SelectedItem as Choice<string> ?? Reasons[0]).Value, Note.Text?.Trim() ?? ""));

    private void OnCancel(object? sender, RoutedEventArgs e) => Close(null);
}
