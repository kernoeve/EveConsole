using System.Globalization;
using System.Reactive;
using EveConsole.Localization;
using EveConsole.Services;
using ReactiveUI.Reactive;

namespace EveConsole.ViewModels;

/// <summary>
/// The Web Page tool: a page of any site, in a tab. Opened from the navigation it begins with the
/// address last typed there; in a Tool Container, with the one the layout gives it.
///
/// <para>⚠️ A layout can come from somebody else, and showing its page tells that site who is
/// looking. So the layout's page asks once, as one among the articles does, unless this computer
/// shows that site already.</para>
/// </summary>
public sealed class WebPageViewModel : ReactiveObject
{
    private readonly bool _remembers;
    private readonly Uri? _wanted;

    /// <param name="remembers">Whether the address typed is the one the tool opens with next time.</param>
    public WebPageViewModel(string? address, bool remembers)
    {
        _remembers = remembers;
        _wanted    = WebPages.AddressOf(address);
        if (_wanted is not null && WebPages.IsAllowed(_wanted)) _page = _wanted.AbsoluteUri;
        ShowCommand = ReactiveCommand.Create(() =>
        {
            if (_wanted is null) return;
            WebPages.Allow(_wanted);
            Page = _wanted.AbsoluteUri;
        });
    }

    /// <summary>The tool as the navigation opens it.</summary>
    public static WebPageViewModel FromLast() => new(UiState.Get(UiState.PageLast), remembers: true);

    public ReactiveCommand<Unit, Unit> ShowCommand { get; }

    private string? _page;
    /// <summary>The page to show; one typed above it comes back here.</summary>
    public string? Page
    {
        get => _page;
        set
        {
            if (value == _page) return;
            this.RaiseAndSetIfChanged(ref _page, value);
            this.RaisePropertyChanged(nameof(Asks));
            this.RaisePropertyChanged(nameof(IsBlank));
            if (_remembers && value is not null) UiState.Set(UiState.PageLast, value);
        }
    }

    public bool   Asks    => Page is null && _wanted is not null;
    public bool   IsBlank => Page is null && _wanted is null;
    public string AskText => _wanted is null ? "" : string.Format(CultureInfo.CurrentCulture, CommunityText.PageAsk, _wanted.Host);
    public string AskTip  => _wanted?.AbsoluteUri ?? "";

    /// <summary>What a page's tab is called: the name it was given, else its site's.</summary>
    public static string TitleOf(string? name, string? address) =>
        !string.IsNullOrWhiteSpace(name) ? name.Trim() : WebPages.AddressOf(address)?.Host is { } host ? (host.StartsWith("www.", StringComparison.Ordinal) ? host[4..] : host) : CommunityText.TabWebPage;
}
