using System.Globalization;
using EveConsole.Localization;
using EveConsole.Services;
using EveConsole.Services.Skills;

namespace EveConsole.Companion;

/// <summary>The characters' skill plans: how far each has come and when it would be done, and the levels of one in the order they are trained.</summary>
public sealed class SkillPlansScreen(SkillService skills, SkillPlanStore plans) : ICompanionScreen
{
    public string Id   => "skillplans";
    public string Name => ShellText.NavSkillPlans;
    public string Icon => "book";
    public string Heading => ShellText.NavGroupGeneral;

    private sealed record Plan(SkillPlanListed Listed, SkillPilot Pilot, List<SkillLevel> Levels, List<TrainingStep> Steps)
    {
        public int Trained => Levels.Count(l => Pilot.Of(l.SkillId).Trained >= l.Level);
    }

    public async Task<ScreenReply> ShowAsync(ScreenAsk ask, CancellationToken ct)
    {
        await SdeNames.EnsureLoadedAsync(ct).ConfigureAwait(false);
        var book = await skills.BookAsync(ct).ConfigureAwait(false);
        if (ask.Page is { } page) return await OneAsync(book, page, ct).ConfigureAwait(false);

        var sections = new List<ScreenSection>();
        foreach (var pilot in (await skills.PilotsAsync(ct).ConfigureAwait(false)).OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase))
        {
            var rows = new List<ScreenRow>();
            foreach (var listed in await plans.ListAsync(pilot.CharacterId, ct).ConfigureAwait(false))
                if (await OpenAsync(book, listed.Id, pilot, ct).ConfigureAwait(false) is { } plan) rows.Add(Row(plan));
            sections.Add(new(pilot.Name, rows));
        }
        return new(AppClock.UtcNow, Say.Filled(sections), Find: "here", Empty: PhoneText.SkillPlansNone);
    }

    private async Task<Plan?> OpenAsync(SkillBook book, long id, SkillPilot? known, CancellationToken ct)
    {
        if (await plans.OpenAsync(id, ct).ConfigureAwait(false) is not { } open) return null;
        var pilot = known ?? await skills.PilotAsync(open.Plan.CharacterId, ct).ConfigureAwait(false);
        return pilot is null ? null : new(open.Plan, pilot, open.Levels, SkillTraining.Steps(book, pilot, open.Levels, AppClock.UtcNow));
    }

    private static ScreenRow Row(Plan p)
    {
        var isDone = p.Steps.Count == 0;
        return new(p.Listed.Name, string.Format(PhoneText.SkillPlanTrained, p.Trained, p.Levels.Count),
            Value: isDone ? CharactersText.QueueComplete : SkillLabels.Time(SkillTraining.Total(p.Steps)), Under: !isDone && p.Steps[^1].Done is { } done ? Say.When(done) : null,
            Tone: isDone ? "good" : null, Picture: Say.Portrait(p.Pilot.CharacterId), Opens: string.Create(CultureInfo.InvariantCulture, $"skillplans/{p.Listed.Id}"));
    }

    private async Task<ScreenReply> OneAsync(SkillBook book, string page, CancellationToken ct)
    {
        if (!long.TryParse(page, NumberStyles.None, CultureInfo.InvariantCulture, out var id) || await OpenAsync(book, id, null, ct).ConfigureAwait(false) is not { } p) throw new GoneException();

        var left   = p.Steps.ToDictionary(s => s.Skill);
        var queued = p.Pilot.Queue.Select(q => new SkillLevel(q.SkillId, q.Level)).ToHashSet();
        ScreenRow Level(SkillLevel l)
        {
            var step  = left.GetValueOrDefault(l);
            var has   = p.Pilot.Of(l.SkillId);
            var state = has.Trained < l.Level ? queued.Contains(l) ? CharactersText.PlanStateQueued : null : has.Active < l.Level ? CharactersText.PlanStateLimited : CharactersText.PlanStateTrained;
            return new($"{SkillLabels.Name(book, l.SkillId)} {SkillLabels.Level(l.Level)}", state, step is null ? null : SkillLabels.Time(step.Time), step?.Done is { } done ? Say.When(done) : null,
                Tone: has.Trained >= l.Level ? "dim" : null);
        }

        return new(AppClock.UtcNow, Say.Filled(
        [
            new("",
            [
                new(CharactersText.PlanStateTrained, Value: $"{p.Trained:N0} / {p.Levels.Count:N0}"),
                new(CharactersText.ColSkillPoints, Value: $"{p.Steps.Sum(s => s.Points):N0}"),
            ], "figures"),
            Say.Text("", Summary(p), Remap(book, p)),
            // What is left first: it is what the plan is looked at for.
            new(CharactersText.SkillsToTrain, [.. p.Levels.Where(l => p.Pilot.Of(l.SkillId).Trained < l.Level).Select(Level)]),
            new(CharactersText.PlanStateTrained, [.. p.Levels.Where(l => p.Pilot.Of(l.SkillId).Trained >= l.Level).Select(Level)]),
        ]), Title: p.Listed.Name, Find: "here", Empty: PhoneText.SkillPlanEmpty);
    }

    private static string Summary(Plan p) =>
        !p.Pilot.IsKnown ? string.Format(CharactersText.SkillsNotReadLong, p.Pilot.Name)
        : p.Levels.Count == 0 ? ""
        : p.Steps.Count == 0 ? p.Trained == p.Levels.Count ? CharactersText.PlanAllTrained : CharactersText.PlanAllInQueue
        : SkillTraining.Total(p.Steps) is { } time && p.Steps[^1].Done is { } done ? string.Format(CharactersText.PlanSummary, p.Trained, p.Levels.Count, SkillLabels.Time(time), done.ToLocalTime())
        : string.Format(CharactersText.PlanSummaryNoTime, p.Trained, p.Levels.Count);

    /// <summary>What a remap would save, where there is anything to save.</summary>
    private static string? Remap(SkillBook book, Plan p)
    {
        if (p.Pilot.Attributes is not { } own || p.Steps.Count == 0) return null;
        var best  = SkillTraining.Best(book, p.Pilot, p.Steps);
        var saved = SkillTraining.TimeWith(book, p.Pilot, p.Steps, own, p.Pilot.Implants) - best.Time;
        return saved < TimeSpan.FromMinutes(1) ? CharactersText.PlanRemapNoGain : string.Format(CharactersText.PlanRemapSaves, SkillLabels.Time(best.Time), SkillLabels.Time(saved));
    }
}
