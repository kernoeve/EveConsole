using System.Globalization;

namespace EveConsole.Services;

/// <summary>
/// One preference: its key, what it is until somebody sets it, and how it is written. Declared once, by what it
/// belongs to, so no two places can disagree on the key, the default or the form.
/// <para>⚠️ The key and the stored text are in people's databases, and an older build may read them: neither changes.</para>
/// </summary>
public sealed class Setting<T>
{
    internal Setting(string key, T unset, Func<string, (bool Ok, T Value)> read, Func<T, string?> write)
    {
        Key = key; Unset = unset; _read = read; _write = write;
    }

    private readonly Func<string, (bool Ok, T Value)> _read;
    private readonly Func<T, string?> _write;

    public string Key   { get; }
    /// <summary>What it is until it's set, and when what is stored can't be read.</summary>
    public T      Unset { get; }

    internal T Read(string? stored) => stored is not null && _read(stored) is (true, var value) ? value : Unset;
    /// <summary>Null takes the preference away.</summary>
    internal string? Write(T value) => _write(value);
}

/// <summary>Makes a <see cref="Setting{T}"/> of each kind.</summary>
public static class Setting
{
    public static Setting<bool> Bool(string key, bool unset = false) =>
        new(key, unset, s => (true, s == "1" || s.Equals("true", StringComparison.OrdinalIgnoreCase)), v => v ? "1" : "0");

    public static Setting<int> Int(string key, int unset = 0) =>
        new(key, unset, s => (int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var v), v),
            v => v.ToString(CultureInfo.InvariantCulture));

    public static Setting<long> Long(string key, long unset = 0) =>
        new(key, unset, s => (long.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var v), v),
            v => v.ToString(CultureInfo.InvariantCulture));

    public static Setting<decimal> Decimal(string key, decimal unset = 0) =>
        new(key, unset, s => (decimal.TryParse(s, NumberStyles.Number, CultureInfo.InvariantCulture, out var v), v),
            v => v.ToString(CultureInfo.InvariantCulture));

    /// <summary>Text, or null when it isn't set.</summary>
    public static Setting<string?> Text(string key) => new(key, null, s => (true, s), v => v);

    /// <summary>One of an enum's names, stored as that name.</summary>
    public static Setting<T> Choice<T>(string key, T unset) where T : struct, Enum =>
        new(key, unset, s => (Enum.TryParse<T>(s, ignoreCase: true, out var v) && Enum.IsDefined(v), v), v => v.ToString());
}
