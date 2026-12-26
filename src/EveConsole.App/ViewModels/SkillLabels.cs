using System.Globalization;
using EveConsole.Localization;
using EveConsole.Services;
using EveConsole.Services.Skills;

namespace EveConsole.ViewModels;

/// <summary>Skills, levels and training times as the screens word them.</summary>
public static class SkillLabels
{
    public static string Name(SkillBook book, int skillId) =>
        SdeNames.Type(skillId, book.Skills.TryGetValue(skillId, out var skill) ? skill.Name : string.Format(CharactersText.SkillNumbered, skillId));

    public static string Level(int level) => level == 0 ? "0" : LocationNames.Roman(level);

    /// <summary>"12d 4h 5m"; a dash when it isn't known, as for a character whose attributes haven't been read.</summary>
    public static string Time(TimeSpan? time)
    {
        if (time is not { } t) return "—";
        // Rounded up: only what takes no time at all reads as none.
        t = TimeSpan.FromMinutes(Math.Ceiling(t.TotalMinutes - 1e-6));
        return t.TotalDays >= 1 ? string.Format(CommonText.DurationDaysHoursMinutes, (int)t.TotalDays, t.Hours, t.Minutes)
            : string.Format(CommonText.DurationHoursMinutes, (int)t.TotalHours, t.Minutes);
    }

    public static string Attribute(PilotAttribute attribute) => attribute switch
    {
        PilotAttribute.Intelligence => CharactersText.Intelligence,
        PilotAttribute.Memory       => CharactersText.Memory,
        PilotAttribute.Perception   => CharactersText.Perception,
        PilotAttribute.Willpower    => CharactersText.Willpower,
        _                           => CharactersText.Charisma,
    };

    /// <summary>One lack in words: the skill, the level needed and the one there is.</summary>
    public static string Lack(SkillBook book, SkillLack lack) => string.Format(
        lack.IsTrained ? CharactersText.SkillLackAlpha : CharactersText.SkillLack, Name(book, lack.SkillId), Level(lack.Needed), Level(lack.Has));

    /// <summary>A list to paste elsewhere: a skill and a level on each line, by the English names, as a fit is copied.</summary>
    public static string ToCopy(SkillBook book, IEnumerable<SkillLevel> levels) => string.Join(Environment.NewLine, levels.Select(l =>
        string.Create(CultureInfo.InvariantCulture, $"{(book.Skills.TryGetValue(l.SkillId, out var skill) ? skill.Name : $"{l.SkillId}")} {l.Level}")));
}
