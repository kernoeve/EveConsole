namespace EveConsole.Models;

/// <summary>A tool's filter rows, kept under a name the user gave them.</summary>
public class SavedFilter
{
    public long           Id        { get; set; }
    /// <summary>The tool they are for, by its id: "assets".</summary>
    public string         Tool      { get; set; } = "";
    public string         Name      { get; set; } = "";
    /// <summary>The rows as JSON (<see cref="Services.SavedFilterRow"/>).</summary>
    public string         Rows      { get; set; } = "";
    public DateTimeOffset UpdatedAt { get; set; }
}
