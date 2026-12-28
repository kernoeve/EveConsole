namespace EveConsole.Companion;

// What most of the phone app's screens are made of. ⚠️ The PC says what is on one (its rows, what they open and what can be done
// to them) and the phone draws it, so that a new screen, or more on one, needs a newer EVE Console and no newer phone app. The words
// come with it, in the PC's language.
//
// ⚠️ Only grows, and everything that may be left out has a default: an older phone passes over what it does not know, and a newer one
// has to manage without what an older PC does not send.

/// <param name="Screens">In the order of the menu, the Overview not among them. The first few get a place at the bottom of the phone.</param>
public sealed record MenuReply(IReadOnlyList<MenuEntry> Screens);

/// <param name="Icon">A word such as "alarm"; a phone that has no drawing of it makes do with a plain one.</param>
/// <param name="Short">For where there is little room, when it is not the name itself.</param>
/// <param name="Group">What it is under in the menu.</param>
public sealed record MenuEntry(string Id, string Name, string Icon, string? Short = null, string? Group = null);

/// <summary>What is asked of a screen.</summary>
/// <param name="Show">One of its <see cref="ScreenReply.Choices"/>, or null for the first.</param>
/// <param name="Find">What was typed into its search box, where the PC does the looking.</param>
/// <param name="Page">A page of it that a row opens, such as one item's.</param>
/// <param name="Fresh">Asked for by hand: what the PC has ready is not good enough if it can do better.</param>
/// <param name="Picks">What was picked from its <see cref="ScreenReply.Picks"/>, by the id of each.</param>
public sealed record ScreenAsk(string? Show = null, string? Find = null, string? Page = null, bool Fresh = false, IReadOnlyDictionary<string, string>? Picks = null);

/// <param name="Title">Of a page; a screen has the name it goes by in the menu.</param>
/// <param name="Show">Which of the choices this is.</param>
/// <param name="Note">Something to know about all of it, above the rows.</param>
/// <param name="Empty">What to say when there are no rows.</param>
/// <param name="MoreSoon">The PC is still at it: worth asking again in a moment.</param>
/// <param name="Find">How it is searched: null not at all, "here" by the phone among the rows it has, "pc" by asking.</param>
/// <param name="Write">A line to write in, where something can be said.</param>
/// <param name="FromEnd">A conversation: the last of it is what is shown first.</param>
/// <param name="AskAgain">After how many seconds to ask for it anew while it is looked at; null for the phone's own idea of it.</param>
/// <param name="Picks">What there is to pick first, each out of a list that may be long: the phone keeps what was picked and sends it along.</param>
public sealed record ScreenReply(
    DateTimeOffset At, IReadOnlyList<ScreenSection> Sections, string? Title = null, string? Show = null, IReadOnlyList<ScreenChoice>? Choices = null,
    string? Note = null, string? Empty = null, bool MoreSoon = false, string? Find = null, ScreenWrite? Write = null,
    bool FromEnd = false, int? AskAgain = null, IReadOnlyList<ScreenPick>? Picks = null);

/// <param name="Group">What it stands under in a list to pick from; those of one group follow each other.</param>
public sealed record ScreenChoice(string Id, string Name, string? Group = null);

/// <param name="Picked">The id of the one in <paramref name="Options"/> that is picked, or null for none yet.</param>
public sealed record ScreenPick(string Id, string Name, IReadOnlyList<ScreenChoice> Options, string? Picked = null);

/// <param name="Hint">In the empty line.</param>
/// <param name="Action">What sending it does: <see cref="ActRequest.Action"/>, with what was written as its text.</param>
public sealed record ScreenWrite(string Hint, string Button, string Action);

/// <param name="Look">null: a card for each row. "figures": a tile for each, its value large. "facts": a name and its value on one line. "text": sentences. "talk": who said it, and what.</param>
/// <param name="Id">With <paramref name="Actions"/>: what they are done to.</param>
public sealed record ScreenSection(
    string Title, IReadOnlyList<ScreenRow> Rows, string? Look = null, string? Id = null, IReadOnlyList<RowAction>? Actions = null, ScreenChart? Chart = null);

/// <param name="Text">Under the title; it may be several lines.</param>
/// <param name="Value">At the end of the row, and <paramref name="Under"/> in small below it.</param>
/// <param name="Tone">"good", "warn", "bad" or "dim"; null for nothing to notice. Of what was said, "mine" is the user's own.</param>
/// <param name="Picture">A path at EVE's image server, such as types/34/icon.</param>
/// <param name="From">With <paramref name="Until"/>: when what is running began, for a bar that fills up.</param>
/// <param name="Until">Counted down to by the phone, in place of the value, and then <paramref name="Passed"/> is said.</param>
/// <param name="Id">What <paramref name="Actions"/> are done to.</param>
/// <param name="More">What it opens into.</param>
/// <param name="Opens">A page to ask the PC for: "items/34", or a whole screen: "orders".</param>
/// <param name="Images">Pictures that go with what was said.</param>
public sealed record ScreenRow(
    string Title, string? Text = null, string? Value = null, string? Under = null, string? Tone = null, string? Picture = null,
    DateTimeOffset? From = null, DateTimeOffset? Until = null, string? Passed = null,
    string? Id = null, IReadOnlyList<RowAction>? Actions = null, IReadOnlyList<ScreenSection>? More = null, string? Opens = null, IReadOnlyList<ScreenImage>? Images = null);

/// <summary>A picture only the PC can get at, which the phone asks it for: see <see cref="CompanionApi.Image"/>.</summary>
/// <param name="Of">Which one, to the screen it is on.</param>
/// <param name="Width">In pixels, so that there is room for it before it is there.</param>
public sealed record ScreenImage(string Of, int Width, int Height);

/// <param name="Ask">Asked before it is done, where it should not happen by a stray thumb.</param>
/// <param name="Quick">On the row itself, as a cross: for being rid of it.</param>
public sealed record RowAction(string Id, string Name, string? Ask = null, bool Quick = false);

/// <summary>Lines over time.</summary>
/// <param name="Times">The same for each of the lines.</param>
public sealed record ScreenChart(IReadOnlyList<DateTimeOffset> Times, IReadOnlyList<ChartLine> Lines, string? Look = null);

/// <param name="Values">One for each of the times; null where there is none.</param>
public sealed record ChartLine(string Name, IReadOnlyList<double?> Values);

public sealed record ActRequest(string Row, string Action, string? Text = null);

/// <param name="Say">What came of it, where that is not plain from the screen.</param>
/// <param name="Failed">It was not done, and <paramref name="Say"/> is why: what was written stays in its line.</param>
public sealed record ActReply(string? Say = null, bool Failed = false);
