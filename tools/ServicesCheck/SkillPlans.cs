using EveConsole.Models;
using EveConsole.Services;
using EveConsole.Services.Skills;
using Microsoft.EntityFrameworkCore;
using static EveConsole.Tools.ServicesCheck.Checks;

namespace EveConsole.Tools.ServicesCheck;

/// <summary>
/// Skills and skill plans (SkillService, SkillPlanStore): what the game data says each item needs, a character as the last poll left
/// them (a queue entry finished since, implants, an Alpha, nobody's skills read), and plans kept, changed on two PCs and deleted.
/// </summary>
internal static class SkillPlanChecks
{
    private const int Group = 972_001, Command = 972_101, Flying = 972_102, Hull = 972_201, Implant = 972_301;
    private const long Omega = 97_200_001, Alpha = 97_200_002, Unread = 97_200_003;

    public static async Task RunAsync(World world)
    {
        var (skills, store) = (world.Get<SkillService>(), world.Get<SkillPlanStore>());
        var now = DateTimeOffset.UtcNow;
        await world.WithAsync(db =>
        {
            if (!db.SdeCategories.Any(c => c.CategoryId == 16)) db.SdeCategories.Add(new SdeCategory { CategoryId = 16, Name = "Skill", Published = true });
            db.SdeGroups.AddRange(new SdeGroup { GroupId = Group, CategoryId = 16, Name = "Test Piloting", Published = true },
                                  new SdeGroup { GroupId = Group + 1, CategoryId = 972_006, Name = "Test Hulls", Published = true });
            foreach (var (id, group, name) in new[] { (Command, Group, "Test Command"), (Flying, Group, "Test Flying"), (Hull, Group + 1, "Test Racer"), (Implant, Group + 1, "Test Implant") })
                db.SdeTypes.Add(new SdeType { TypeId = id, GroupId = group, Name = name, Published = true, PortionSize = 1 });
            void Set(int type, params (int Attribute, double Value)[] values) =>
                db.SdeTypeDogmaAttributes.AddRange(values.Select(v => new SdeTypeDogmaAttribute { TypeId = type, AttributeId = v.Attribute, Value = v.Value }));
            Set(Command, (275, 1), (180, 167), (181, 168));
            Set(Flying,  (275, 2), (180, 167), (181, 168), (182, Command), (277, 3));
            Set(Hull,    (182, Flying), (277, 4), (183, Command), (278, 1));
            Set(Implant, (178, 4), (331, 1));

            db.Characters.AddRange(new Character { Id = Omega, Name = "Skill Omega" }, new Character { Id = Alpha, Name = "Skill Alpha" }, new Character { Id = Unread, Name = "Skill Unread" });
            StoredSkill Has(long who, int skill, int trained, int active, long points) =>
                new() { CharacterId = who, SkillId = skill, TrainedSkillLevel = trained, ActiveSkillLevel = active, SkillpointsInSkill = points };
            // Command II as ESI last said, but III came out of the queue an hour ago and IV is half done.
            db.EsiSkills.AddRange(Has(Omega, Command, 2, 2, 1_415), Has(Alpha, Command, 5, 4, 256_000), Has(Alpha, Flying, 4, 4, 90_510));
            db.EsiSkillQueue.AddRange(
                new StoredSkillQueueEntry { CharacterId = Omega, QueuePosition = 0, SkillId = Command, FinishedLevel = 3, StartDate = now.AddHours(-5), FinishDate = now.AddHours(-1), TrainingStartSp = 1_415, LevelEndSp = 8_000 },
                new StoredSkillQueueEntry { CharacterId = Omega, QueuePosition = 1, SkillId = Command, FinishedLevel = 4, StartDate = now.AddHours(-1), FinishDate = now.AddHours(1), TrainingStartSp = 8_000, LevelEndSp = 45_255 });
            // Intelligence 20, memory 20, perception 20 and 4 more from the implant, willpower 20, charisma 19.
            db.EsiCharacterAttributes.Add(new StoredCharacterAttributes { CharacterId = Omega, Intelligence = 20, Memory = 20, Perception = 24, Willpower = 20, Charisma = 19, BonusRemaps = 0, LastRemapDate = now.AddDays(-100) });
            db.EsiImplants.Add(new StoredImplant { CharacterId = Omega, TypeId = Implant });
        });
        skills.Forget();

        var book = await skills.BookAsync();
        Check("book: a skill's rank and attributes", book.Skills.GetValueOrDefault(Flying) is { Rank: 2, Primary: PilotAttribute.Perception, Secondary: PilotAttribute.Willpower, Group: "Test Piloting" });
        Check("book: what an item needs, in the game's order", book.NeedsOf(Hull).SequenceEqual([new(Flying, 4), new(Command, 1)]));
        var targets = await skills.TargetsAsync();
        Check("targets: skills, and items that need one", targets.Any(t => t is { TypeId: Hull, IsSkill: false }) && targets.Any(t => t is { TypeId: Command, IsSkill: true }) && targets.All(t => t.TypeId != Implant));

        var pilots = await skills.PilotsAsync();
        var omega  = pilots.Find(p => p.CharacterId == Omega)!;
        Equal("omega: a level that finished since the poll is trained", 3, omega.Of(Command).Trained);
        Check("omega: the level under way counts as far as it has come", omega.Of(Command).Points is > 24_000 and < 30_000, $"{omega.Of(Command).Points}");
        Equal("omega: only what is still to come is in the queue", 1, omega.Queue.Count);
        Check("omega: the implant is told from the attributes", omega.Implants.Perception == 4 && omega.Attributes is { Perception: 20, Total: 99 }, $"{omega.Attributes} with {omega.Implants}");
        Equal("omega: by the speed of the queue", CloneState.Omega, omega.CloneFound);
        Check("omega: the next remap is a year after the last", omega.Remaps is { Bonus: 0, NextYearly: { } next } && Math.Abs((next - now).TotalDays - 265) < 1);
        var alpha = pilots.Find(p => p.CharacterId == Alpha)!;
        Check("alpha: a trained level that doesn't count gives it away", alpha is { CloneFound: CloneState.Alpha, Attributes: null });
        Check("alpha: what needs the level that doesn't count lacks it, with nothing to train",
            SkillCheck.Of(new SkillBook(book.Skills, new Dictionary<int, IReadOnlyList<SkillLevel>> { [1] = [new(Command, 5)] }), alpha, [1]) is { CanUseAll: false, ToTrain.Count: 0 });
        Check("alpha: flies the hull", SkillCheck.Of(book, alpha, [Hull]).CanUseAll);
        Check("unread: nothing is said of them", pilots.Find(p => p.CharacterId == Unread) is { IsKnown: false, Attributes: null, Remaps: null });

        SkillService.SetCloneState(Omega, CloneState.Alpha);
        Check("clone: the user's word goes before what is found", await skills.PilotAsync(Omega) is { Clone: CloneState.Alpha, CloneFound: CloneState.Omega });
        SkillService.SetCloneState(Omega, CloneState.Unknown);
        Check("clone: and can be taken back", await skills.PilotAsync(Omega) is { Clone: CloneState.Omega } && SkillService.CloneStatesSet().Count == 0);

        // Plans: kept in order, and a change made from an older reading is refused.
        List<SkillLevel> wanted = book.InOrder(book.NeedsOf(Hull), omega.Trained);
        var plan = await store.CreateAsync(Omega, "Fly the racer", wanted);
        Check("plan: kept in its order", (await store.OpenAsync(plan.Id))?.Levels.SequenceEqual(wanted) == true);
        List<SkillLevel> shorter = [.. wanted.Take(2)];
        var saved = await store.SaveAsync(plan.Id, plan.Revision, shorter);
        Check("plan: a change is a new revision", saved is not null && saved.Revision != plan.Revision && (await store.OpenAsync(plan.Id))?.Levels.SequenceEqual(shorter) == true);
        Check("plan: a change from what it was before is refused", await store.SaveAsync(plan.Id, plan.Revision, wanted) is null && (await store.OpenAsync(plan.Id))?.Levels.SequenceEqual(shorter) == true);
        await store.RenameAsync(plan.Id, "Fly it");
        var other = await store.CreateAsync(Alpha, "Another's", []);
        Check("plan: each character's own, by name", (await store.ListAsync(Omega)).Select(p => p.Name).SequenceEqual(["Fly it"]) && (await store.ListAsync(Alpha)).Single().Id == other.Id);
        await store.DeleteAsync(plan.Id);
        Check("plan: deleted with its levels", await store.OpenAsync(plan.Id) is null && await world.ReadAsync(db => db.SkillPlanLevels.CountAsync()) == 0);
        Check("plan: a change to a deleted one is refused", await store.SaveAsync(plan.Id, saved!.Revision, wanted) is null);
        await store.DeleteAsync(other.Id);
    }
}
