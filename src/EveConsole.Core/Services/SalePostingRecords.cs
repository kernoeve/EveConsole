namespace EveConsole.Services;

// Result of the Add/Edit Posting dialog.
/// <param name="HeaderColor">Colour for the header text — or for a Static block's whole content,
/// which has no header of its own.</param>
/// <param name="FooterColor">Colour for the footer text. Unused by a Static block.</param>
public record PostBlockDraft(
    string PostType, string Name, string? StaticContent, string Header, string Footer,
    string HeaderColor = "", string FooterColor = "");

// Inline styles a preview run can carry (combinable). Emoji render as a placeholder glyph.
[Flags]
public enum SegStyle { None = 0, Bold = 1, Italic = 2, Underline = 4, Strike = 8, Link = 16 }

// A run of preview text with its styles.
public readonly record struct DisplaySeg(string Text, SegStyle Style);

// A rendered post block for the Posting tab: a header label, the raw markup (what the Copy button
// puts on the clipboard — with real *bold*/tags and literal :emoji:), and the styled preview segments.
public class RenderedBlock
{
    public string Header { get; }
    public string RawText { get; }
    public IReadOnlyList<DisplaySeg> Segments { get; }
    public RenderedBlock(string header, string rawText, IReadOnlyList<DisplaySeg> segments)
    { Header = header; RawText = rawText; Segments = segments; }
}

public record SectionDialogResult(
    string Name, string Prefix, string HeaderColor, string RowColor,
    bool OverrideScope, string Scope, long? LocationId, string LocationName,
    bool OverridePricing, string PricingBasis, double PricePercent,
    long? MarketStationId, string MarketStationName, string MarketPriceType,
    bool OverrideOnlyPackaged, bool OnlyPackaged);

public record PostingDialogResult(
    string Name, string Scope, long? LocationId, string LocationName,
    string PricingBasis, double PricePercent,
    long? MarketStationId, string MarketStationName, string MarketPriceType,
    bool ShowInStock, bool ShowInBuild, bool ShowReserved, bool IncludeCompletionDate,
    bool OnlyPackaged,
    bool ColorByState, string ColorInStock, string ColorInBuild, string ColorNone,
    IReadOnlyList<PostBlockDraft> Posts, bool ShowNeed = true);
