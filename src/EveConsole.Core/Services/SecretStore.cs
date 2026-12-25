using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using EveConsole.Localization;

namespace EveConsole.Services;

/// <summary>How a secret is being held, for the UI to state plainly.</summary>
public enum SecretProtection
{
    /// <summary>Encrypted by Windows for this user on this machine.</summary>
    Dpapi,
    /// <summary>Held by the desktop keyring, with only a reference in the config file.</summary>
    LibSecret,
    /// <summary>Held by the macOS Keychain, with only a reference in the config file.</summary>
    Keychain,
    /// <summary>Neither was available. The value is in the config file as typed.</summary>
    None,
}

/// <summary>Why a protected secret could not be read back (<see cref="SecretStore.WhyUnreadable"/>).</summary>
public enum SecretUnreadable
{
    /// <summary>Nothing is wrong: it isn't protected, or it was read.</summary>
    None,
    /// <summary>It is in the desktop keyring, and no keyring answers in this session.</summary>
    NoKeyring,
    /// <summary>A keyring answers, but didn't give it: locked, the unlock refused, or the entry gone.</summary>
    KeyringDidNotGiveIt,
    /// <summary>Protected for another account or another computer (Windows or the macOS Keychain), or another system.</summary>
    ProtectedElsewhere,
}

/// <summary>
/// Keeps the database password out of config.json.
///
/// <para>The file already sits beside the executable when a portable config is used, which is the
/// point of that feature and also the reason this matters: copying the program folder to another
/// machine, into a backup, or into a support bundle takes the password along with it. Encryption
/// here is not about an attacker who is already running as this user — they can read anything the
/// app can — it is about the secret not travelling with a file that is meant to travel.</para>
///
/// <para>⚠️ Deliberately platform-specific, and deliberately not portable between platforms. A
/// DPAPI blob is bound to one Windows user on one machine and is meaningless anywhere else; a
/// keyring entry does not leave the keyring at all. Carrying a config between a Windows and a
/// Linux install therefore carries everything EXCEPT the password, which then has to be typed
/// once. That is the intended trade, not a defect.</para>
///
/// <para>⚠️ When neither is available — a headless Linux box with no keyring, most obviously —
/// the value is stored as typed rather than the app refusing to work. The UI says which of the
/// three happened, because "your password is protected" is a claim that must never be made
/// loosely.</para>
/// </summary>
public static class SecretStore
{
    private const string DpapiPrefix     = "dpapi:";
    private const string LibSecretPrefix = "libsecret:";
    private const string KeychainPrefix  = "keychain:";

    // Identifies this app's entries in the keyring. The attribute pair is the lookup key.
    private const string KeyringService = "eveconsole";

    /// <summary>
    /// What protection this machine can actually provide.
    ///
    /// <para>⚠️ On Linux, a keyring that answers, not just secret-tool being installed: the tool
    /// ships with libsecret on most desktops, including ones where no keyring runs (a minimal
    /// window manager, or a desktop other than the one the keyring came with). There, a password
    /// is kept as typed, and the settings screen must not say it is protected.</para>
    /// </summary>
    public static SecretProtection Available =>
        OperatingSystem.IsWindows()  ? SecretProtection.Dpapi
        : OperatingSystem.IsMacOS()  ? HasSecurityTool() ? SecretProtection.Keychain : SecretProtection.None
        : HasSecretTool() && KeyringAnswers() ? SecretProtection.LibSecret
                                     : SecretProtection.None;

    /// <summary>A sentence for the settings screen, in the terms a user cares about.</summary>
    public static string Description => Available switch
    {
        SecretProtection.Dpapi =>
            SettingsText.DbSecretDpapi,
        SecretProtection.LibSecret =>
            SettingsText.DbSecretLibSecret,
        SecretProtection.Keychain =>
            SettingsText.DbSecretKeychain,
        _ =>
            SettingsText.DbSecretNone,
    };

    /// <summary>
    /// Turns a password into whatever should be written to config.json.
    ///
    /// <para><paramref name="reference"/> distinguishes one stored secret from another; it becomes
    /// the keyring lookup key and is otherwise unused.</para>
    /// </summary>
    public static string Protect(string secret, string reference)
    {
        if (string.IsNullOrEmpty(secret)) return "";

        try
        {
            if (OperatingSystem.IsWindows())
            {
                var blob = ProtectedData.Protect(
                    Encoding.UTF8.GetBytes(secret), optionalEntropy: null, DataProtectionScope.CurrentUser);
                return DpapiPrefix + Convert.ToBase64String(blob);
            }

            if (OperatingSystem.IsMacOS())
            {
                if (HasSecurityTool() && StoreInKeychain(secret, reference))
                    return KeychainPrefix + reference;
            }
            else if (HasSecretTool() && StoreInKeyring(secret, reference))
                return LibSecretPrefix + reference;
        }
        catch
        {
            // Falls through to storing it as typed. A password the user cannot save at all is a
            // worse outcome than one saved unprotected and described as such.
        }

        return secret;
    }

    /// <summary>
    /// Reads back whatever <see cref="Protect"/> wrote, including a plain value from before this
    /// existed.
    ///
    /// <para>⚠️ Returns null rather than throwing when a blob cannot be decrypted — which is the
    /// expected outcome after the config is copied to another machine or another user account.
    /// The caller treats that as "no password configured" and asks for it again.</para>
    /// </summary>
    public static string? Unprotect(string? stored)
    {
        if (string.IsNullOrEmpty(stored)) return null;

        try
        {
            if (stored.StartsWith(DpapiPrefix, StringComparison.Ordinal))
            {
                if (!OperatingSystem.IsWindows()) return null;
                var blob = Convert.FromBase64String(stored[DpapiPrefix.Length..]);
                return Encoding.UTF8.GetString(
                    ProtectedData.Unprotect(blob, optionalEntropy: null, DataProtectionScope.CurrentUser));
            }

            if (stored.StartsWith(LibSecretPrefix, StringComparison.Ordinal))
                return LookupInKeyring(stored[LibSecretPrefix.Length..]);

            if (stored.StartsWith(KeychainPrefix, StringComparison.Ordinal))
                return OperatingSystem.IsMacOS() ? LookupInKeychain(stored[KeychainPrefix.Length..]) : null;
        }
        catch
        {
            return null;
        }

        // No prefix: written before there was any protection, or saved on a machine that had
        // none. Usable as it is, and re-protected the next time it is saved.
        return stored;
    }

    /// <summary>
    /// Why a protected secret that <see cref="Unprotect"/> could not read can't be read, so the
    /// user can be told what to do rather than meeting whatever fails for want of it. Asks
    /// nothing of the secret itself, so no keyring prompt comes of it.
    /// </summary>
    public static SecretUnreadable WhyUnreadable(string? stored)
    {
        if (!IsProtected(stored)) return SecretUnreadable.None;
        if (stored!.StartsWith(LibSecretPrefix, StringComparison.Ordinal))
            return !OperatingSystem.IsLinux() ? SecretUnreadable.ProtectedElsewhere
                : HasSecretTool() && KeyringAnswers(fresh: true) ? SecretUnreadable.KeyringDidNotGiveIt
                : SecretUnreadable.NoKeyring;
        // A DPAPI blob belongs to one Windows account on one machine, and a Keychain item to one
        // Mac's keychain: read nowhere else, and on their own machine only by that account.
        return SecretUnreadable.ProtectedElsewhere;
    }

    /// <summary>True when the stored form is actually protected rather than the raw value.</summary>
    public static bool IsProtected(string? stored) =>
        stored is not null
        && (stored.StartsWith(DpapiPrefix, StringComparison.Ordinal)
            || stored.StartsWith(LibSecretPrefix, StringComparison.Ordinal)
            || stored.StartsWith(KeychainPrefix, StringComparison.Ordinal));

    // ── libsecret, through its command line tool ─────────────────────────────
    //
    // ⚠️ secret-tool rather than P/Invoke into libsecret. Binding the C library would mean
    // marshalling GLib types and a dependency the build has to satisfy on every platform; the
    // tool ships in the same package, is stable, and takes the secret on stdin so it never
    // appears in a command line.

    private static bool? _hasSecretTool;

    // ⚠️ By full path, never by bare name: the tool is handed the database password on stdin,
    // and a bare name runs whatever "secret-tool" comes first on PATH. These are where
    // distributions install it (NixOS keeps system packages under /run/current-system).
    private static readonly string[] SecretToolPaths =
    [
        "/usr/bin/secret-tool", "/bin/secret-tool", "/usr/local/bin/secret-tool",
        "/run/current-system/sw/bin/secret-tool",
    ];

    private static readonly Lazy<string?> SecretTool =
        new(() => OperatingSystem.IsWindows() ? null : SecretToolPaths.FirstOrDefault(File.Exists));

    private static bool HasSecretTool()
    {
        if (_hasSecretTool is { } known) return known;
        if (SecretTool.Value is not { } tool) return (_hasSecretTool = false).Value;

        try
        {
            using var proc = Process.Start(new ProcessStartInfo(tool)
            {
                RedirectStandardOutput = true,
                RedirectStandardError  = true,
                UseShellExecute        = false,
                CreateNoWindow         = true,
                ArgumentList           = { "--version" },
            });
            proc?.WaitForExit(3000);
            return (_hasSecretTool = proc is not null).Value;
        }
        catch { return (_hasSecretTool = false).Value; }
    }

    private static bool? _keyringAnswers;
    private static DateTime _keyringAskedAt;

    /// <summary>
    /// Whether a keyring answers on the session bus (org.freedesktop.secrets: GNOME Keyring, KDE
    /// Wallet, KeePassXC and others). Asked with a search that matches nothing, which reads no
    /// secret and so never prompts: it succeeds whenever a keyring answers, and fails with "not
    /// provided by any .service files" when none does. Remembered briefly, as the settings screen
    /// asks often; <paramref name="fresh"/> asks again, for "Try again".
    /// </summary>
    private static bool KeyringAnswers(bool fresh = false)
    {
        if (!fresh && _keyringAnswers is { } known && AppClock.UtcDateTime - _keyringAskedAt < TimeSpan.FromSeconds(30)) return known;
        var answers = false;
        if (SecretTool.Value is { } tool)
        {
            try
            {
                var psi = new ProcessStartInfo(tool)
                {
                    RedirectStandardOutput = true,
                    RedirectStandardError  = true,
                    UseShellExecute        = false,
                    CreateNoWindow         = true,
                };
                psi.ArgumentList.Add("search");
                psi.ArgumentList.Add("service");
                psi.ArgumentList.Add(KeyringService);
                psi.ArgumentList.Add("key");
                psi.ArgumentList.Add("--is-a-keyring-there--");
                using var proc = Process.Start(psi);
                if (proc is not null)
                {
                    // ⚠️ Read as it comes, not to the end first: ReadToEnd waits for the tool to
                    // close its output, so a keyring that takes the call and never answers held
                    // startup and the settings screen for good, the time limit never reached.
                    proc.OutputDataReceived += (_, _) => { };
                    proc.ErrorDataReceived += (_, _) => { };
                    proc.BeginOutputReadLine();
                    proc.BeginErrorReadLine();
                    if (proc.WaitForExit(5000)) answers = proc.ExitCode == 0;
                    else
                    {
                        try { proc.Kill(); } catch (InvalidOperationException) { }
                        answers = false;
                    }
                }
            }
            catch { answers = false; }
        }
        _keyringAskedAt = AppClock.UtcDateTime;
        return (_keyringAnswers = answers).Value;
    }

    private static bool StoreInKeyring(string secret, string reference)
    {
        if (SecretTool.Value is not { } tool) return false;
        var psi = new ProcessStartInfo(tool)
        {
            RedirectStandardInput = true,
            RedirectStandardError = true,
            UseShellExecute       = false,
            CreateNoWindow        = true,
        };
        psi.ArgumentList.Add("store");
        psi.ArgumentList.Add("--label=EVE Console database password");
        psi.ArgumentList.Add("service");
        psi.ArgumentList.Add(KeyringService);
        psi.ArgumentList.Add("key");
        psi.ArgumentList.Add(reference);

        using var proc = Process.Start(psi);
        if (proc is null) return false;

        proc.StandardInput.Write(secret);
        proc.StandardInput.Close();
        proc.WaitForExit(10000);
        return proc.HasExited && proc.ExitCode == 0;
    }

    private static string? LookupInKeyring(string reference)
    {
        if (SecretTool.Value is not { } tool) return null;
        var psi = new ProcessStartInfo(tool)
        {
            RedirectStandardOutput = true,
            RedirectStandardError  = true,
            UseShellExecute        = false,
            CreateNoWindow         = true,
        };
        psi.ArgumentList.Add("lookup");
        psi.ArgumentList.Add("service");
        psi.ArgumentList.Add(KeyringService);
        psi.ArgumentList.Add("key");
        psi.ArgumentList.Add(reference);

        using var proc = Process.Start(psi);
        if (proc is null) return null;

        var value = proc.StandardOutput.ReadToEnd();
        proc.WaitForExit(10000);

        // ⚠️ Not trimmed of everything: secret-tool prints the secret with no trailing newline,
        // and a password may legitimately end in whitespace. Only the newline the shell would add
        // is removed.
        if (!proc.HasExited || proc.ExitCode != 0) return null;
        return value.TrimEnd('\n');
    }

    // ── The macOS Keychain, through its command line tool ────────────────────
    //
    // ⚠️ `security -i`, reading its command from stdin: the secret never appears in a command
    // line, where any process could read it. A bare -w at the end of the arguments would prompt
    // on the terminal instead, and the app has none.
    //
    // ⚠️ The item holds the secret's UTF-8 as HEX TEXT, not the secret. `find-generic-password -w`
    // prints a password with any non-ASCII byte as hex instead of text, so what came back could not
    // be told from a password that is itself hex digits. Hex text is plain ASCII both ways and
    // needs no quoting in the command.

    private static bool? _hasSecurityTool;

    private static bool HasSecurityTool()
    {
        if (_hasSecurityTool is { } known) return known;
        return (_hasSecurityTool = OperatingSystem.IsMacOS() && File.Exists("/usr/bin/security")).Value;
    }

    private static bool StoreInKeychain(string secret, string reference)
    {
        var psi = new ProcessStartInfo("/usr/bin/security")
        {
            RedirectStandardInput  = true,
            RedirectStandardOutput = true,
            RedirectStandardError  = true,
            UseShellExecute        = false,
            CreateNoWindow         = true,
        };
        psi.ArgumentList.Add("-i");

        using var proc = Process.Start(psi);
        if (proc is null) return false;

        // -U replaces an entry already there, so saving a changed password updates it.
        var hex = Convert.ToHexString(Encoding.UTF8.GetBytes(secret));
        proc.StandardInput.WriteLine(
            $"add-generic-password -U -s {KeyringService} -a {reference} -l \"EVE Console\" -w {hex}");
        proc.StandardInput.Close();
        proc.StandardOutput.ReadToEnd();
        var errors = proc.StandardError.ReadToEnd();
        proc.WaitForExit(10000);

        // ⚠️ `security -i` exits 0 whatever its commands did, so the entry is read back to be sure
        // it is there and holds what was written.
        return proc.HasExited && errors.Trim().Length == 0 && LookupInKeychain(reference) == secret;
    }

    private static string? LookupInKeychain(string reference)
    {
        var psi = new ProcessStartInfo("/usr/bin/security")
        {
            RedirectStandardOutput = true,
            RedirectStandardError  = true,
            UseShellExecute        = false,
            CreateNoWindow         = true,
        };
        psi.ArgumentList.Add("find-generic-password");
        psi.ArgumentList.Add("-s");
        psi.ArgumentList.Add(KeyringService);
        psi.ArgumentList.Add("-a");
        psi.ArgumentList.Add(reference);
        psi.ArgumentList.Add("-w");

        using var proc = Process.Start(psi);
        if (proc is null) return null;

        var value = proc.StandardOutput.ReadToEnd();
        proc.WaitForExit(10000);
        if (!proc.HasExited || proc.ExitCode != 0) return null;

        // The hex text StoreInKeychain wrote, and a newline.
        try { return Encoding.UTF8.GetString(Convert.FromHexString(value.Trim())); }
        catch (FormatException) { return null; }
    }
}
