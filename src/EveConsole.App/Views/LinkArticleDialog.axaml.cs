using System.Globalization;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using EveConsole.Localization;
using EveConsole.ViewModels;

namespace EveConsole.Views;

/// <summary>Asks which of the user's articles to link to something. Null if cancelled.</summary>
public partial class LinkArticleDialog : Window
{
    public LinkArticleDialog() : this([], "") { }

    public LinkArticleDialog(IReadOnlyList<DocumentRowVm> articles, string subject)
    {
        InitializeComponent();
        AboutText.Text = string.Format(CultureInfo.CurrentCulture, CommunityText.LinkArticleTo, subject);
        Articles.ItemsSource = articles;
    }

    private void OnSelectionChanged(object? sender, SelectionChangedEventArgs e) => LinkButton.IsEnabled = Articles.SelectedItem is not null;
    private void OnDoubleTapped(object? sender, TappedEventArgs e) { if (Articles.SelectedItem is DocumentRowVm chosen) Close(chosen); }
    private void OnLink(object? sender, RoutedEventArgs e) => Close(Articles.SelectedItem as DocumentRowVm);
    private void OnCancel(object? sender, RoutedEventArgs e) => Close(null);
}
