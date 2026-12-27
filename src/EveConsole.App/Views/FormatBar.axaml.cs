using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using EveConsole.Localization;
using EveConsole.ViewModels;

namespace EveConsole.Views;

/// <summary>What can be made of the words in a <see cref="ChatBox"/>, as icons over it. Over an article there are more, as it has all that Markdown can say.</summary>
public partial class FormatBar : UserControl
{
    private static readonly double[] SizesShown = [12, 21, 16, 13, 12];   // Of words and of the four headings: see MarkdownStyles.

    private ChatBox? _box;
    private Flyout? _open, _emojis;
    private Window? _window;
    private bool _showing;

    public FormatBar()
    {
        InitializeComponent();
        Sizes.ItemsSource = Enumerable.Range(0, SizesShown.Length).Select(i => new ComboBoxItem
        {
            Content    = i == 0 ? EveChatText.FormatNormal : string.Format(System.Globalization.CultureInfo.CurrentCulture, EveChatText.FormatHeading, i),
            FontSize   = SizesShown[i],
            FontWeight = i == 0 ? Avalonia.Media.FontWeight.Normal : Avalonia.Media.FontWeight.SemiBold,
        }).ToList();
    }

    /// <summary>What a flyout opens at. Itself when there is none.</summary>
    public Control? Anchor { get; set; }

    /// <summary>The box it formats. Its kind says what is offered.</summary>
    public ChatBox? Box
    {
        get => _box;
        set
        {
            if (_box is not null) { _box.LooksChanged -= ShowLooks; _box.LinkWanted -= AskLink; }
            _box = value;
            if (_box is null) return;
            _box.LooksChanged += ShowLooks;
            _box.LinkWanted   += AskLink;
            Classes.Set("full", _box.IsArticle);
            EnterApart.IsVisible = EnterChoice.IsVisible = !_box.IsArticle;
            ShowLooks();
        }
    }

    // Over a box at the foot of the window there is room above, and over an article below.
    private PlacementMode Placed => Box is { IsArticle: true } ? PlacementMode.BottomEdgeAlignedLeft : PlacementMode.TopEdgeAlignedLeft;

    /// <summary>Lights up what the caret is in.</summary>
    public void ShowLooks()
    {
        if (!IsVisible || Box is null) return;
        var (style, kind) = (Box.StyleHere, Box.KindHere);
        foreach (var (button, on) in new[]
        {
            (BoldButton, style.HasFlag(ChatStyle.Bold)), (ItalicButton, style.HasFlag(ChatStyle.Italic)), (UnderlineButton, style.HasFlag(ChatStyle.Underline)), (StrikeButton, style.HasFlag(ChatStyle.Strike)),
            (CodeButton, style.HasFlag(ChatStyle.Code)), (BlockButton, style.HasFlag(ChatStyle.Block)), (LinkButton, Box.LinkHere.Url.Length > 0),
            (NumbersButton, kind == ChatLineKind.Numbers), (BulletsButton, kind == ChatLineKind.Bullets), (QuoteButton, kind == ChatLineKind.Quote),
            (HighlightButton, style.HasFlag(ChatStyle.Highlight)), (RaisedButton, style.HasFlag(ChatStyle.Raised)), (LoweredButton, style.HasFlag(ChatStyle.Lowered)),
            (ChecksButton, kind == ChatLineKind.Checks), (TableButton, style.HasFlag(ChatStyle.Raw)),
        }) button.Classes.Set("on", on);
        _showing = true;
        try { Sizes.SelectedIndex = Box.HeadingHere; }
        finally { _showing = false; }
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        // ⚠️ A flyout is a topmost window of its own: left open, it would sit over the next program.
        _window = TopLevel.GetTopLevel(this) as Window;
        if (_window is not null) _window.Deactivated += OnWindowDeactivated;
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        if (_window is not null) _window.Deactivated -= OnWindowDeactivated;
        _window = null;
        OnWindowDeactivated(null, EventArgs.Empty);
    }

    private void OnWindowDeactivated(object? sender, EventArgs e) { _open?.Hide(); _emojis?.Hide(); }

    private void OnSize(object? sender, SelectionChangedEventArgs e)
    {
        if (!_showing && Sizes.SelectedIndex >= 0) Box?.SetHeading(Sizes.SelectedIndex);
    }

    private void OnBold(object? sender, RoutedEventArgs e) => Box?.Toggle(ChatStyle.Bold);
    private void OnItalic(object? sender, RoutedEventArgs e) => Box?.Toggle(ChatStyle.Italic);
    private void OnUnderline(object? sender, RoutedEventArgs e) => Box?.Toggle(ChatStyle.Underline);
    private void OnStrike(object? sender, RoutedEventArgs e) => Box?.Toggle(ChatStyle.Strike);
    private void OnHighlight(object? sender, RoutedEventArgs e) => Box?.Toggle(ChatStyle.Highlight);
    private void OnRaised(object? sender, RoutedEventArgs e) => Box?.Toggle(ChatStyle.Raised);
    private void OnLowered(object? sender, RoutedEventArgs e) => Box?.Toggle(ChatStyle.Lowered);
    private void OnCode(object? sender, RoutedEventArgs e) => Box?.Toggle(ChatStyle.Code);
    private void OnBlock(object? sender, RoutedEventArgs e) => Box?.Toggle(ChatStyle.Block);
    private void OnNumbers(object? sender, RoutedEventArgs e) => Box?.Toggle(ChatLineKind.Numbers);
    private void OnBullets(object? sender, RoutedEventArgs e) => Box?.Toggle(ChatLineKind.Bullets);
    private void OnChecks(object? sender, RoutedEventArgs e) => Box?.Toggle(ChatLineKind.Checks);
    private void OnQuote(object? sender, RoutedEventArgs e) => Box?.Toggle(ChatLineKind.Quote);
    private void OnRule(object? sender, RoutedEventArgs e) => Box?.InsertRule();
    private void OnLink(object? sender, RoutedEventArgs e) => AskLink();

    private void AskLink()
    {
        if (Box is null) return;
        var (from, to, url) = Box.LinkHere;
        var words   = new TextBox { Text = (Box.Text ?? "")[from..to], Width = 280 };
        var address = new TextBox { Text = url, Width = 280, PlaceholderText = "https://" };
        var save    = new Button { Content = EveChatText.LinkSave, IsDefault = true };
        var buttons = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 8, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right };
        var content = new StackPanel { Spacing = 4, Children = { new TextBlock { Text = EveChatText.LinkWords, FontSize = 11 }, words, new TextBlock { Text = EveChatText.LinkAddress, FontSize = 11, Margin = new Thickness(0, 4, 0, 0) }, address, buttons } };
        var asking  = _open = new Flyout { Content = content, Placement = Placed };
        if (url.Length > 0)
        {
            var remove = new Button { Content = EveChatText.LinkRemove };
            remove.Click += (_, _) => { asking.Hide(); Box.SetLink(from, to, words.Text ?? "", ""); };
            buttons.Children.Add(remove);
        }
        buttons.Children.Add(save);

        void Save()
        {
            if (ChatComposer.AddressOf(address.Text) is not { } good) { address.Focus(); return; }
            asking.Hide();
            Box.SetLink(from, to, words.Text?.Trim() ?? "", good);
        }
        save.Click += (_, _) => Save();
        content.KeyDown += (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; Save(); } };
        asking.Opened += (_, _) => (from == to ? words : address).Focus();
        asking.ShowAt(Anchor ?? this);
    }

    private void OnTable(object? sender, RoutedEventArgs e)
    {
        var columns = Number(3, 10);
        var rows    = Number(3, 50);
        var insert  = new Button { Name = "InsertTableButton", Content = EveChatText.TableInsert, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right };
        var asking  = _open = new Flyout
        {
            Placement = Placed,
            Content   = new StackPanel
            {
                Spacing  = 4,
                Children = { new TextBlock { Text = EveChatText.TableColumns, FontSize = 11 }, columns, new TextBlock { Text = EveChatText.TableRows, FontSize = 11 }, rows, insert },
            },
        };
        insert.Click += (_, _) =>
        {
            asking.Hide();
            Box?.InsertTable((int)(columns.Value ?? 1), (int)(rows.Value ?? 1), i => string.Format(System.Globalization.CultureInfo.CurrentCulture, EveChatText.TableHeading, i));
        };
        asking.ShowAt(Anchor ?? this);

        static NumericUpDown Number(int now, int most) => new() { Value = now, Minimum = 1, Maximum = most, Increment = 1, FormatString = "0", Width = 160, FontSize = 12 };
    }

    private void OnEmoji(object? sender, RoutedEventArgs e)
    {
        if (_emojis?.Content is not ReactionPicker picker)
        {
            picker  = new ReactionPicker();
            _emojis = new Flyout { Content = picker, Placement = Placed };
            picker.Picked += emoji => { _emojis.Hide(); Box?.Insert(emoji); };
        }
        picker.Reset();
        _emojis!.ShowAt(ArticleEmojiButton);
    }
}
