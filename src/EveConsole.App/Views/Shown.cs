namespace EveConsole.Views;

/// <summary>A search result as a picker lists it: the name in the interface language, which its item template binds.</summary>
/// <param name="Detail">Shown to the right of the name: a system's region.</param>
public abstract record Shown(string Name, string Detail)
{
    public sealed override string ToString() => Name;
}

/// <summary>
/// The same over the result it is for.
///
/// <para>⚠️ The result keeps the English, and that is what a dialog hands back and what is saved: callers store it, and
/// a sale posting and the posted reports print it.</para>
/// </summary>
public sealed record Shown<T>(T Result, string Name, string Detail = "") : Shown(Name, Detail);
