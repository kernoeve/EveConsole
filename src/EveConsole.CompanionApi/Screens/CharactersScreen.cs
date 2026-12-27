using System.Globalization;
using EveConsole.Localization;
using EveConsole.Models;
using EveConsole.Services;

namespace EveConsole.Companion;

/// <summary>Every character by how long its skill queue still runs, and a page for each with the queue itself.</summary>
public sealed class CharactersScreen(CharacterSummaryService summaries, CharacterSheet sheet) : ICompanionScreen
{
    public string Id   => "characters";
    public string Name => ShellText.NavCharacters;
    public string Icon => "people";
    public string Heading => ShellText.NavGroupGeneral;

    public async Task<ScreenReply> ShowAsync(ScreenAsk ask, CancellationToken ct)
    {
        var all = await summaries.LoadAsync(ct).ConfigureAwait(false);
        if (ask.Page is not null)
            return all.Find(c => c.CharacterId.ToString(CultureInfo.InvariantCulture) == ask.Page) is { } one ? await PageAsync(one, ct).ConfigureAwait(false) : throw new GoneException();

        var byName = ask.Show == "name";
        var rows   = byName ? all.AsEnumerable() : all.OrderBy(Ends);
        return Say.Listed(new(AppClock.UtcNow,
            [
                new("", [new(CharactersText.ColTotalSp, Value: Sp(all.Sum(c => c.TotalSp))), new(PhoneText.Isk, Value: IskText.Short(all.Sum(c => c.Isk)))], "figures"),
            ], Show: byName ? "name" : "queue", Find: "here", Empty: PhoneText.NoCharacters,
            Choices: [new("queue", CharactersText.ColSkillQueue), new("name", CharactersText.ColCharacter)]), rows, Row);
    }

    /// <summary>When it runs dry; one that has, or stands still, comes first.</summary>
    private static DateTimeOffset Ends(CharacterSummaryRow c) => c.QueueLength > 0 && c.QueueEnds is { } ends ? ends : DateTimeOffset.MinValue;

    private static ScreenRow Row(CharacterSummaryRow c)
    {
        var ends    = Ends(c);
        var running = ends > AppClock.UtcNow;
        return new(c.Name, Say.Lines(Say.Dots(c.CorpName, c.AllianceName), c.Location, c.Ship),
            Value: running ? null : c.QueueLength == 0 ? CharactersText.QueueEmptyShort : c.QueueEnds is null ? CharactersText.QueuePaused : CharactersText.QueueComplete,
            Under: c.Online ? CharactersText.StatusOnline : null, Tone: !running ? "bad" : ends < AppClock.UtcNow.AddDays(1) ? "warn" : null,
            Picture: Say.Portrait(c.CharacterId), Until: running ? ends : null, Passed: CharactersText.QueueComplete,
            Opens: string.Create(CultureInfo.InvariantCulture, $"characters/{c.CharacterId}"));
    }

    private async Task<ScreenReply> PageAsync(CharacterSummaryRow c, CancellationToken ct)
    {
        var skills = await sheet.SkillsAsync(c.CharacterId, ct).ConfigureAwait(false);
        var now    = AppClock.UtcNow;
        var queue  = skills.Queue.Where(q => q.FinishDate is null || q.FinishDate > now).ToList();
        return new(now,
        [
            new(CharactersText.TrainingQueue, queue.Count > 0 ? [.. queue.Select(q => Training(q, skills, now))] : [new(CharactersText.QueueEmpty, Tone: "bad")]),
            new("",
            [
                new(CharactersText.ColTotalSp, Value: Sp(c.TotalSp)), new(PhoneText.Isk, Value: IskText.Short(c.Isk)), new(CharactersText.ColAssets, Value: IskText.Short(c.AssetValue)),
            ], "figures"),
            Say.Facts("",
                (CharactersText.ColStatus, c.Online ? CharactersText.StatusOnline : CharactersText.StatusOffline), (CharactersText.ColCorp, c.CorpName), (CharactersText.ColAlliance, c.AllianceName),
                (CharactersText.ColLocation, c.Location), (CharactersText.ColShip, c.Ship), (CharactersText.ColHomeStation, c.HomeStation),
                (CharactersText.TipManufacturingSlotsFreeOfTotal, Slots(c.UsesManufacturing, c.ManufacturingFree, c.ManufacturingTotal)),
                (CharactersText.TipReactionSlotsFreeOfTotal, Slots(c.UsesReaction, c.ReactionFree, c.ReactionTotal)),
                (CharactersText.TipScienceSlotsFreeOf, Slots(c.UsesScience, c.ScienceFree, c.ScienceTotal))),
        ], Title: c.Name);
    }

    private static ScreenRow Training(StoredSkillQueueEntry q, SheetSkills skills, DateTimeOffset now)
    {
        var name    = skills.Types.TryGetValue(q.SkillId, out var type) ? SdeNames.Type(q.SkillId, type.Name) : string.Format(CharactersText.SkillNumbered, q.SkillId);
        var running = q.StartDate is { } from && from <= now && q.FinishDate is not null;
        return new($"{name} {Level(q.FinishedLevel)}", Value: q.FinishDate is null ? CharactersText.QueuePaused : null, Under: q.FinishDate is { } at ? Say.When(at) : null,
            From: running ? q.StartDate : null, Until: q.FinishDate, Passed: CharactersText.SpanDone, Tone: q.FinishDate is null ? "warn" : null);
    }

    private static string Level(int level) => level switch { 1 => "I", 2 => "II", 3 => "III", 4 => "IV", 5 => "V", _ => level.ToString("N0") };

    /// <summary>A dash for the kinds the worklist may not use this character for, as the PC's list has it.</summary>
    private static string Slots(bool used, int free, int total) => used ? $"{free} / {total}" : "—";
    private static string Sp(long points) => IskText.Short((double)points);
}
