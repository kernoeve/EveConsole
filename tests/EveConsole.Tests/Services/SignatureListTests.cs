using EveConsole.Models;
using EveConsole.Services;

namespace EveConsole.Tests.Services;

// The list copied from the probe scanner, in any client language, and what a second paste makes of the first.
public class SignatureListTests
{
    private const int System = 31_000_901;
    private static readonly DateTimeOffset Noon = new(2026, 9, 2, 12, 0, 0, TimeSpan.Zero);
    private static readonly ScannerWords Words = new(new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Cosmic Anomaly", "Kosmische Anomalie" },
                                                     new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Wormhole", "Wurmloch" });

    private static string Line(string code, string group = "", string name = "", string kind = "Cosmic Signature") => $"{code}\t{kind}\t{group}\t{name}\t{(name == "" ? "12,5%" : "100.0%")}\t4.21 AU";

    private static ScannerPaste Read(params string[] lines) => SignatureList.Read(string.Join("\r\n", lines), Words);

    private static SignatureState[] States(List<SystemSignature> kept, DateTimeOffset now) => [.. kept.Select(s => SignatureList.StateOf(s, kept.Max(k => k.LastSeen), now))];

    [Fact]
    public void Each_line_is_a_signature_and_anomalies_are_left_out()
    {
        var read = Read(Line("ABC-123", "Wormhole", "Unstable Wormhole"), Line("DEF-456"), Line("GHI-789", "Combat Site", "Made-up Hideout", "Cosmic Anomaly"), "a line of chat", "");
        Assert.Equal([new("ABC-123", "Wormhole", "Unstable Wormhole", true), new ScannedSignature("DEF-456", "", "", false)], read.Signatures);
        Assert.Equal(1, read.Anomalies);
    }

    [Fact]
    public void Another_client_language_is_read_and_the_star_on_an_untranslated_name_dropped()
    {
        var read = Read(Line("ABC-123", "Wurmloch*", "Instabiles Wurmloch*", "Kosmische Signatur"), Line("DEF-456", kind: "Kosmische Anomalie"));
        Assert.Equal(new ScannedSignature("ABC-123", "Wurmloch", "Instabiles Wurmloch", true), Assert.Single(read.Signatures));
        Assert.Equal(1, read.Anomalies);
    }

    [Fact]
    public void A_second_paste_tells_new_still_there_and_gone_apart()
    {
        var kept = new List<SystemSignature>();
        Assert.Equal(new SignatureChanges(2, 0, 0, 0), SignatureList.Merge(kept, Read(Line("ABC-123"), Line("DEF-456")), System, Noon));
        Assert.Equal(new SignatureChanges(1, 1, 1, 0), SignatureList.Merge(kept, Read(Line("DEF-456"), Line("GHI-789")), System, Noon.AddHours(1)));

        Assert.Equal([SignatureState.Gone, SignatureState.Listed, SignatureState.New], States(kept, Noon.AddHours(1)));
        Assert.Equal((Noon, Noon, Noon.AddHours(1)), (kept[0].FirstSeen, kept[0].LastSeen, kept[0].GoneAt));
        Assert.Equal((Noon, Noon.AddHours(1)), (kept[1].FirstSeen, kept[1].LastSeen));

        // Only part of the list had been copied: it is back, and keeps when it was first seen.
        SignatureList.Merge(kept, Read(Line("ABC-123"), Line("DEF-456"), Line("GHI-789")), System, Noon.AddHours(2));
        Assert.Null(kept[0].GoneAt);
        Assert.Equal(Noon, kept[0].FirstSeen);
    }

    [Fact]
    public void A_paste_with_less_detail_keeps_what_was_known()
    {
        var kept = new List<SystemSignature>();
        SignatureList.Merge(kept, Read(Line("ABC-123", "Wormhole")), System, Noon);
        SignatureList.Merge(kept, Read(Line("ABC-123", "Wormhole", "Unstable Wormhole")), System, Noon.AddMinutes(5));
        (kept[0].WormholeType, kept[0].LeadsTo) = ("K162", "Hollow Deep");
        SignatureList.Merge(kept, Read(Line("ABC-123")), System, Noon.AddMinutes(10));

        Assert.Equal(("Wormhole", "Unstable Wormhole", true, "K162", "Hollow Deep"), (kept[0].Group, kept[0].Name, kept[0].IsWormhole, kept[0].WormholeType, kept[0].LeadsTo));
    }

    [Fact]
    public void After_downtime_all_are_old_and_the_same_id_is_another_signature()
    {
        var kept = new List<SystemSignature>();
        SignatureList.Merge(kept, Read(Line("ABC-123", "Wormhole", "Unstable Wormhole"), Line("DEF-456")), System, Noon);
        kept[0].LeadsTo = "Hollow Deep";
        var before = new DateTimeOffset(2026, 9, 3, 10, 59, 0, TimeSpan.Zero);
        var after  = before.AddMinutes(2);
        Assert.Equal([SignatureState.New, SignatureState.New], States(kept, before));
        Assert.Equal([SignatureState.BeforeDowntime, SignatureState.BeforeDowntime], States(kept, after));

        Assert.Equal(new SignatureChanges(1, 0, 0, 0), SignatureList.Merge(kept, Read(Line("ABC-123")), System, after));
        Assert.Equal([SignatureState.New, SignatureState.BeforeDowntime], States(kept, after));
        Assert.Equal(("", "", false, "", after), (kept[0].Group, kept[0].Name, kept[0].IsWormhole, kept[0].LeadsTo, kept[0].FirstSeen));
    }

    [Fact]
    public void Something_else_on_the_clipboard_changes_nothing()
    {
        var kept = new List<SystemSignature>();
        SignatureList.Merge(kept, Read(Line("ABC-123")), System, Noon);
        Assert.False(SignatureList.Merge(kept, Read("Tritanium\t100", "hello"), System, Noon.AddHours(1)).Any);
        Assert.Null(Assert.Single(kept).GoneAt);
    }
}
