namespace EveConsole.Models;

/// <summary>A character's skill plan, by the name the user gave it. What is in it: <see cref="SkillPlanLevel"/>.</summary>
public class SkillPlan
{
    public long   Id          { get; set; }
    public long   CharacterId { get; set; }
    public string Name        { get; set; } = "";
    /// <summary>Goes up with every change, to tell when another PC has changed it meanwhile.</summary>
    public int    Revision    { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

/// <summary>One level of a skill in a plan. A level trained since stays in the plan.</summary>
public class SkillPlanLevel
{
    public long PlanId   { get; set; }
    /// <summary>From 0, in the order the plan is to be trained.</summary>
    public int  Position { get; set; }
    public int  SkillId  { get; set; }
    public int  Level    { get; set; }
}
