using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace PhoneBox.Agent;

/// <summary>One watch winder on the local network (an ESP32 with the QuadWatchWinder firmware). Its address stays on this computer.</summary>
public sealed class WinderDevice
{
    /// <summary>What the phone sends to mean this winder. Made from the name once, then kept when the winder is renamed.</summary>
    public string? Id { get; set; }
    /// <summary>The name on the phone, and what a Watch winder widget's "Winder name" option matches.</summary>
    public string? Name { get; set; }
    /// <summary>The winder's IP address or host name on the local network.</summary>
    public string? Host { get; set; }
    public int Port { get; set; } = WinderConfig.DefaultPort;
    /// <summary>The key the winder's own page shows. Write-only: Settings gets "apiKeySet".</summary>
    public string? ApiKey { get; set; }
}

/// <summary>Watch winders for the Watch winder widget (Settings › Connections › Watch winders). Off by default.</summary>
public sealed partial class WinderConfig
{
    internal const int MaxDevices = 4, DefaultPort = 80, MaxName = 40;

    /// <summary>Only <c>true</c> turns it on; any other value a hand edit leaves turns it off.</summary>
    [JsonConverter(typeof(OptInBoolJsonConverter))]
    public bool Enabled { get; set; }
    public List<WinderDevice> Devices { get; set; } = [];

    internal static WinderConfig Normalized(WinderConfig? c)
    {
        c ??= new();
        c.Devices = (c.Devices ?? []).Where(d => d is not null).Select(Usable).OfType<WinderDevice>().Take(MaxDevices).ToList();
        // a widget picks a winder by its name, so a repeated one gets a number, never one another winder already has
        var reserved = new HashSet<string>(c.Devices.Select(d => d.Name!), StringComparer.OrdinalIgnoreCase);
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var d in c.Devices)
        {
            var stem = d.Name!;
            if (names.Add(stem)) continue;
            for (var i = 2; ; i++)
            {
                var suffix = $" {i}";
                d.Name = stem[..Math.Min(stem.Length, MaxName - suffix.Length)].TrimEnd() + suffix;
                if (!reserved.Contains(d.Name) && names.Add(d.Name)) break;
            }
        }
        // the ids already given come first, so adding a winder never moves another one's id
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var d in c.Devices)
            if (d.Id is null || !IdShape().IsMatch(d.Id) || !ids.Add(d.Id)) d.Id = null;
        foreach (var d in c.Devices.Where(d => d.Id is null))
        {
            var stem = NotInId().Replace(d.Name!.ToLowerInvariant(), "-").Trim('-') is { Length: > 0 } slug ? slug : "winder";
            var id = stem;
            for (var i = 2; !ids.Add(id); i++) id = $"{stem}-{i}";
            d.Id = id;
        }
        return c;
    }

    /// <summary>A usable winder (an address on the local network), cleaned; null when it is not one.</summary>
    internal static WinderDevice? Usable(WinderDevice d)
    {
        // a name instead of an address is checked when it connects
        if (MqttConfig.CleanHost(d.Host) is not { } host || KlipperConfig.IsPublicLiteral(host)) return null;
        var key = d.ApiKey?.Trim();
        var name = new string((d.Name ?? "").Where(ch => !char.IsControl(ch)).ToArray()).Trim();
        return new WinderDevice
        {
            Id = d.Id,
            Name = name.Length == 0 ? "Winder" : name.Length > MaxName ? name[..MaxName].TrimEnd() : name,
            Host = host,
            Port = d.Port is > 0 and <= 65535 ? d.Port : DefaultPort,
            // it goes into a request header, which takes plain text only
            ApiKey = string.IsNullOrEmpty(key) || key.Length > 128 || key.Any(ch => ch is <= ' ' or > '~') ? null : key,
        };
    }

    /// <summary>The settings page's copy: each winder's "apiKeySet" instead of its key, as for the Klipper printers.</summary>
    internal static void Redact(JsonObject config)
    {
        if (config["winder"]?["devices"] is not JsonArray devices) return;
        foreach (var node in devices)
        {
            if (node is not JsonObject d) continue;
            d["apiKeySet"] = d["apiKey"] is JsonValue v && v.TryGetValue<string>(out var key) && key.Length > 0;
            d.Remove("apiKey");
        }
    }

    /// <summary>
    /// A save that leaves a winder's key out (the page never had it) keeps the stored one; "" clears it. The key stays only
    /// with the address and port it was saved for, so it is never sent to another device.
    /// </summary>
    internal static bool KeepApiKeys(AgentConfig? proposed, WinderConfig stored)
    {
        if (proposed?.Winder?.Devices is not { } devices) return false;
        var kept = false;
        foreach (var d in devices)
            if (d is { ApiKey: null } && StoredKey(d, stored) is { } key) { d.ApiKey = key; kept = true; }
        return kept;
    }

    /// <summary>The winder to test: with the key typed on the page, or the stored one for the same address.</summary>
    internal static WinderDevice? ForTest(WinderDevice sent, WinderConfig stored)
    {
        var typed = sent.ApiKey is not null; // "" is a key removed on the page, not one left out
        var test = Usable(sent);
        if (test is not null && !typed) test.ApiKey = StoredKey(test, stored);
        return test;
    }

    private static string? StoredKey(WinderDevice d, WinderConfig stored)
    {
        var host = MqttConfig.CleanHost(d.Host);
        var port = d.Port is > 0 and <= 65535 ? d.Port : DefaultPort;
        return stored.Devices.FirstOrDefault(s => s.Port == port && s.ApiKey is not null && string.Equals(s.Host, host, StringComparison.OrdinalIgnoreCase))?.ApiKey;
    }

    [GeneratedRegex("^[a-z0-9-]{1,48}$")]
    private static partial Regex IdShape();
    [GeneratedRegex("[^a-z0-9]+")]
    private static partial Regex NotInId();
}
