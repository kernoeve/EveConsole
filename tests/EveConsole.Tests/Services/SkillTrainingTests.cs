using EveConsole.Services.Skills;

namespace EveConsole.Tests.Services;

public class SkillTrainingTests
{
    // Flying needs Command III, and Command needs nothing. Racing needs Flying IV and Command V. Trading stands alone.
    private const int Command = 1, Flying = 2, Racing = 3, Trading = 4, Ship = 100, Gun = 101, Loop = 5;
    private static readonly DateTimeOffset Now = new(2026, 12, 26, 12, 0, 0, TimeSpan.Zero);

    private static readonly SkillBook Book = new(
        new[]
        {
            Skill(Command, 1, PilotAttribute.Perception, PilotAttribute.Willpower),
            Skill(Flying,  2, PilotAttribute.Perception, PilotAttribute.Willpower),
            Skill(Racing,  5, PilotAttribute.Willpower, PilotAttribute.Perception),
            Skill(Trading, 3, PilotAttribute.Charisma, PilotAttribute.Memory),
            Skill(Loop,    1, PilotAttribute.Memory, PilotAttribute.Charisma),
        }.ToDictionary(s => s.SkillId),
        new Dictionary<int, IReadOnlyList<SkillLevel>>
        {
            [Flying] = [new(Command, 3)],
            [Racing] = [new(Flying, 4), new(Command, 5)],
            [Loop]   = [new(Loop, 1)],
            [Ship]   = [new(Flying, 2)],
            [Gun]    = [new(Trading, 1), new(Flying, 1)],
        });

    private static SkillInfo Skill(int id, double rank, PilotAttribute primary, PilotAttribute secondary) => new(id, $"Skill {id}", "Group", rank, primary, secondary);

    private static SkillPilot Pilot(CloneState clone = CloneState.Omega, AttributePoints? attributes = null, AttributePoints implants = default,
                                    params (int Skill, PilotSkill Has)[] skills) => new()
    {
        CharacterId = 1, Name = "Pilot", Skills = skills.ToDictionary(s => s.Skill, s => s.Has),
        Attributes = attributes ?? new AttributePoints(20, 20, 20, 20, 19), Implants = implants, Clone = clone,
    };

    private static readonly IReadOnlyDictionary<int, int> Nothing = new Dictionary<int, int>();
    private static string Said(IEnumerable<SkillLevel> levels) => string.Join(' ', levels.Select(l => $"{l.SkillId}.{l.Level}"));

    [Theory]
    [InlineData(1, 0, 0)] [InlineData(1, 1, 250)] [InlineData(1, 2, 1_415)] [InlineData(1, 3, 8_000)] [InlineData(1, 4, 45_255)] [InlineData(1, 5, 256_000)]
    [InlineData(2, 2, 2_829)] [InlineData(2, 4, 90_510)] [InlineData(4, 4, 181_020)] [InlineData(5, 2, 7_072)] [InlineData(10, 5, 2_560_000)]
    public void Points_are_the_games(double rank, int level, long points) => Assert.Equal(points, SkillBook.PointsAt(rank, level));

    [Fact]
    public void What_a_skill_needs_comes_before_it_and_nothing_twice()
    {
        Assert.Equal("1.1 1.2 1.3 2.1 2.2", Said(Book.InOrder(Book.NeedsOf(Ship), Nothing)));
        Assert.Equal("1.1 1.2 1.3 2.1 2.2 2.3 2.4 1.4 1.5 3.1", Said(Book.InOrder([new(Racing, 1)], Nothing)));
        Assert.Equal("2.2", Said(Book.InOrder(Book.NeedsOf(Ship), new Dictionary<int, int> { [Command] = 3, [Flying] = 1 })));
        Assert.Equal("4.1 1.1 1.2 1.3 2.1 2.2", Said(Book.InOrder([.. Book.NeedsOf(Gun), .. Book.NeedsOf(Ship)], Nothing)));
    }

    [Fact]
    public void Game_data_that_goes_in_a_circle_ends() => Assert.Contains(new SkillLevel(Loop, 1), Book.InOrder([new(Loop, 1)], Nothing));

    [Fact]
    public void Points_already_in_a_skill_count_and_an_alpha_takes_twice_as_long()
    {
        // Thirty points a minute: twenty and half of twenty.
        var pilot = Pilot(skills: (Command, new PilotSkill(1, 1, 815)));
        var steps = SkillTraining.Steps(Book, pilot, [new(Command, 1), new(Command, 2), new(Command, 3)], Now);
        Assert.Equal([600L, 6_585L], steps.Select(s => s.Points));
        Assert.Equal(20, steps[0].Time!.Value.TotalMinutes, 6);
        Assert.Equal(Now.AddMinutes(20 + 6_585 / 30.0), steps[1].Done!.Value, TimeSpan.FromSeconds(1));

        var alpha = SkillTraining.Steps(Book, Pilot(CloneState.Alpha, skills: (Command, new PilotSkill(1, 1, 815))), [new(Command, 2)], Now);
        Assert.Equal(40, alpha[0].Time!.Value.TotalMinutes, 6);
    }

    [Fact]
    public void Without_attributes_the_points_are_known_and_the_time_is_not()
    {
        var pilot = new SkillPilot { CharacterId = 1, Name = "Pilot", Skills = new Dictionary<int, PilotSkill>() };
        var steps = SkillTraining.Steps(Book, pilot, [new(Command, 1)], Now);
        Assert.Equal(250, steps[0].Points);
        Assert.Null(steps[0].Time);
        Assert.Null(SkillTraining.Total(steps));
        Assert.False(pilot.IsKnown);
    }

    [Fact]
    public void The_best_remap_is_the_best_of_all_that_are_allowed()
    {
        foreach (var implants in new[] { default, AttributePoints.Even(4), new AttributePoints(0, 5, 0, 3, 0) })
            foreach (var wanted in new SkillLevel[][] { [new(Racing, 5)], [new(Trading, 5)], [new(Racing, 3), new(Trading, 5)], [new(Command, 5), new(Trading, 4), new(Loop, 5)] })
            {
                var pilot = Pilot(implants: implants);
                var steps = SkillTraining.Steps(Book, pilot, Book.InOrder(wanted, Nothing), Now);
                var best  = SkillTraining.Best(Book, pilot, steps);

                var (tried, quickest) = (0, TimeSpan.MaxValue);
                for (var i = 17; i <= 27; i++) for (var m = 17; m <= 27; m++) for (var p = 17; p <= 27; p++) for (var w = 17; w <= 27; w++) for (var c = 17; c <= 27; c++)
                {
                    if (i + m + p + w + c != 99) continue;
                    tried++;
                    var with = new AttributePoints(i, m, p, w, c) + implants;
                    var time = steps.Aggregate(TimeSpan.Zero, (sum, s) =>
                        sum + TimeSpan.FromMinutes(s.Points / SkillPilot.PointsPerMinute(Book.Skills[s.Skill.SkillId], with)));
                    if (time < quickest) quickest = time;
                }
                Assert.Equal(tried, SkillTraining.Remaps().Count());
                Assert.Equal(quickest.TotalMinutes, best.Time.TotalMinutes, 3);
                Assert.Equal(99, best.Attributes.Total);
            }
    }

    [Fact]
    public void A_remap_that_gains_nothing_is_the_one_there_is()
    {
        var pilot = Pilot(attributes: new AttributePoints(17, 17, 27, 21, 17));
        var steps = SkillTraining.Steps(Book, pilot, [new(Command, 5)], Now);
        Assert.Equal(pilot.Attributes, SkillTraining.Best(Book, pilot, steps).Attributes);
    }

    [Fact]
    public void Implants_are_told_from_the_sum()
    {
        var implants = AttributePoints.Even(3);
        var own      = new AttributePoints(20, 20, 20, 20, 19);
        Assert.Equal(own, SkillPilot.Own(own + implants, implants));
        Assert.Equal(own, SkillPilot.Own(own, implants));
        Assert.Equal(own, SkillPilot.Own(own, default));
    }

    [Fact]
    public void An_alpha_is_told_from_its_levels_or_its_queue()
    {
        var with = new AttributePoints(20, 20, 20, 20, 19);
        QueuedSkill At(double perMinute) => new(Command, 5, Now, Now.AddMinutes(210_745 / perMinute), 45_255, 256_000);
        Assert.Equal(CloneState.Alpha,   SkillPilot.CloneOf(Book, [new PilotSkill(5, 4, 256_000)], [At(30)], with));
        Assert.Equal(CloneState.Alpha,   SkillPilot.CloneOf(Book, [new PilotSkill(4, 4, 45_255)], [At(15)], with));
        Assert.Equal(CloneState.Omega,   SkillPilot.CloneOf(Book, [new PilotSkill(4, 4, 45_255)], [At(30)], with));
        Assert.Equal(CloneState.Unknown, SkillPilot.CloneOf(Book, [new PilotSkill(4, 4, 45_255)], [], with));
        Assert.Equal(CloneState.Unknown, SkillPilot.CloneOf(Book, [new PilotSkill(4, 4, 45_255)], [At(15)], null));
    }

    [Fact]
    public void A_trained_level_that_does_not_count_is_no_missing_one()
    {
        var pilot = Pilot(CloneState.Alpha, null, default, (Command, new PilotSkill(3, 3, 8_000)), (Flying, new PilotSkill(3, 1, 16_000)));
        var check = SkillCheck.Of(Book, pilot, [Ship, Gun]);
        Assert.Equal(new SkillLack(Flying, 2, 1, true), Assert.Single(check.ByType[Ship]));
        Assert.Equal(new SkillLack(Trading, 1, 0, false), Assert.Single(check.ByType[Gun]));
        Assert.Equal("4.1", Said(check.ToTrain));
        Assert.True(SkillCheck.Of(Book, Pilot(skills: (Flying, new PilotSkill(2, 2, 2_829))), [Ship]).CanUseAll);
    }

    [Fact]
    public void A_plan_never_puts_a_level_before_what_it_needs()
    {
        var plan = SkillPlanEdits.Add(Book, [], [new(Trading, 2), new(Racing, 1)], Nothing);
        Assert.Equal("4.1 4.2 1.1 1.2 1.3 2.1 2.2 2.3 2.4 1.4 1.5 3.1", Said(plan));

        Assert.Equal(Said(plan), Said(SkillPlanEdits.Up(Book, plan, new(Command, 2))));     // needs the level before it
        Assert.Equal("4.1 1.1 4.2", Said(SkillPlanEdits.Up(Book, plan, new(Command, 1)).Take(3)));
        Assert.Equal(Said(plan), Said(SkillPlanEdits.Down(Book, plan, new(Command, 3))));   // the next one needs it
        Assert.Equal("4.1 1.1 4.2", Said(SkillPlanEdits.Down(Book, plan, new(Trading, 2)).Take(3)));

        Assert.Equal("1.1 1.2 1.3 2.1 4.1 4.2 2.2", Said(SkillPlanEdits.ToTop(Book, plan, new(Flying, 1)).Take(7)));
        Assert.Equal("4.1 4.2 1.1 1.2 1.3 1.4 1.5 2.1 2.2 2.3 2.4 3.1", Said(SkillPlanEdits.ToEnd(Book, plan, new(Flying, 1))));

        Assert.Equal("4.1 4.2 1.1 1.2 1.3 2.1 2.2 1.4 1.5", Said(SkillPlanEdits.Remove(Book, plan, new(Flying, 3))));
        Assert.Equal("1.1 1.2 1.3 2.1 2.2", Said(SkillPlanEdits.Arrange(Book, [new(Flying, 2), new(Flying, 1), new(Command, 3), new(Command, 1), new(Command, 2)])));
    }

    [Fact]
    public void Two_plans_together_have_each_level_once_and_in_an_order_that_works()
    {
        var one = SkillPlanEdits.Add(Book, [], [new(Trading, 1)], Nothing);
        var two = SkillPlanEdits.Add(Book, [], [new(Flying, 1), new(Trading, 2)], Nothing);
        Assert.Equal("4.1 1.1 1.2 1.3 2.1 4.2", Said(SkillPlanEdits.Merge(Book, one, two)));
        Assert.Equal(Said(two), Said(SkillPlanEdits.Add(Book, two, [new(Flying, 1)], Nothing)));
    }
}
