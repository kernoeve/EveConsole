using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using EveConsole.Services;

namespace EveConsole.Companion;

/// <summary>
/// Whether phones can reach this PC, on which port, and an address of the user's own to reach it by:
/// companion-settings.json beside the other settings. The phones themselves are the database's (<see cref="CompanionDevices"/>).
/// </summary>
public sealed class CompanionSettings(AppErrorLogger errors)
{
    private sealed record Saved(bool Enabled, int Port, string ExtraAddress);

    private readonly LocalSettingsFile<Saved> _file =
        new("companion-settings.json", new(false, CompanionApi.DefaultPort, ""), s => s is { ExtraAddress: not null, Port: >= 1024 and <= 65535 }, errors);

    public event Action? Changed { add => _file.Changed += value; remove => _file.Changed -= value; }

    public bool   Enabled      => _file.Current.Enabled;
    public int    Port         => _file.Current.Port;
    /// <summary>A name or address this PC cannot find out for itself, as on a VPN: "" for none. With or without a port.</summary>
    public string ExtraAddress => _file.Current.ExtraAddress;

    public void SetEnabled(bool enabled) => _file.Change(s => s with { Enabled = enabled });

    public void SetPort(int port)
    {
        if (port is < 1024 or > 65535) throw new ArgumentOutOfRangeException(nameof(port));
        _file.Change(s => s with { Port = port });
    }

    /// <summary>False, and nothing kept, for what is no address.</summary>
    public bool SetExtraAddress(string text)
    {
        text = text.Trim();
        if (text.Length > 0 && WithPort(text) is null) return false;
        _file.Change(s => s with { ExtraAddress = text });
        return true;
    }

    /// <summary>Where a phone reaches this PC now, best first: the user's own address, then those of its networks.</summary>
    public IReadOnlyList<string> Addresses() =>
        [.. new[] { WithPort(ExtraAddress) }.OfType<string>().Concat(LocalAddresses.Find().Take(4).Select(a => $"{a}:{Port}")).Distinct(StringComparer.OrdinalIgnoreCase)];

    private string? WithPort(string text)
    {
        if (text.Length == 0) return null;
        if (IPAddress.TryParse(text, out var ip) && ip.AddressFamily == AddressFamily.InterNetworkV6) text = $"[{ip}]";
        var bare = text.StartsWith('[') ? text.EndsWith(']') : !text.Contains(':', StringComparison.Ordinal);
        if (bare) text += $":{Port}";
        return PairingLink.ReadAddress(text) is null ? null : text;
    }
}

/// <summary>The IPv4 addresses of this PC that a phone may reach it by, likeliest first.</summary>
public static class LocalAddresses
{
    /// <summary>Networks that end inside this PC: those of virtual machines and containers.</summary>
    private static readonly string[] Inside = ["vEthernet", "Hyper-V", "VirtualBox", "VMware", "docker", "br-", "veth", "virbr", "WSL"];

    public static IReadOnlyList<IPAddress> Find()
    {
        var found = new List<(IPAddress Address, int Rank)>();
        foreach (var net in Networks())
        {
            if (net.OperationalStatus != OperationalStatus.Up || net.NetworkInterfaceType == NetworkInterfaceType.Loopback
                || Inside.Any(i => net.Name.Contains(i, StringComparison.OrdinalIgnoreCase) || net.Description.Contains(i, StringComparison.OrdinalIgnoreCase))) continue;
            var ip = net.GetIPProperties();
            // One with a way out is the home network. One without is a VPN's, mostly.
            var rank = ip.GatewayAddresses.Any(g => !g.Address.Equals(IPAddress.Any)) ? 0 : 1;
            foreach (var own in ip.UnicastAddresses)
                if (own.Address.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(own.Address) && !IsUnassigned(own.Address))
                    found.Add((own.Address, rank));
        }
        return [.. found.OrderBy(f => f.Rank).Select(f => f.Address).Distinct()];
    }

    private static NetworkInterface[] Networks()
    {
        try { return NetworkInterface.GetAllNetworkInterfaces(); }
        catch (NetworkInformationException) { return []; }   // some containers and sandboxes keep it to themselves
    }

    /// <summary>169.254.x.x: what a network card gives itself when nobody gave it an address.</summary>
    private static bool IsUnassigned(IPAddress ip) => ip.GetAddressBytes() is [169, 254, ..];
}
