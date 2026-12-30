using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace PhoneBox.Agent;

/// <summary>One motor as the winder reports it. <paramref name="Speed"/> is one of <see cref="WinderProtocol.Speeds"/>.</summary>
public sealed record WinderMotor(bool Enabled, int Steps, string Speed, int RunMinutes, int WaitMinutes, string State, int? NextRunSec);

/// <summary>The winder's settings and state. <paramref name="Revision"/> goes back with a change, so one made elsewhere since is not overwritten.</summary>
public sealed record WinderReport(string? Time, int TzOffset, string SleepStart, string SleepEnd, bool Asleep, bool Resetting, string Revision, IReadOnlyList<WinderMotor> Motors);

/// <summary>A change of one motor: only what is not null.</summary>
public sealed record WinderMotorChange(bool? Enabled, int? Steps, string? Speed, int? RunMinutes, int? WaitMinutes);

/// <summary>A change of the winder's settings, as the phone may ask for it: only what is not null, on the settings with this revision.</summary>
public sealed record WinderChange(string? Revision, string? SleepStart, string? SleepEnd, int? TzOffset, IReadOnlyList<WinderMotorChange?>? Motors, bool CopyFirst);

/// <summary>The winder's API v1 (docs/API.md of the QuadWatchWinder firmware). Pure, so the tests feed it saved answers.</summary>
internal static partial class WinderProtocol
{
    internal const int MotorCount = 4;
    internal static readonly string[] Speeds = ["muito_lento", "lento", "normal", "rapido", "muito_rapido"];
    private static readonly string[] States = ["running", "homing", "stopped", "asleep", "disabled"];

    /// <summary>The report in a status answer; a <see cref="JsonException"/> when it is not a winder's.</summary>
    internal static WinderReport Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var o = doc.RootElement;
        if (o.ValueKind != JsonValueKind.Object || Int(o, "api") != 1) throw NotOne();
        var revision = Text(o, "revision");
        if (!RevisionShape().IsMatch(revision) || !o.TryGetProperty("motors", out var motors) || motors.ValueKind != JsonValueKind.Array || motors.GetArrayLength() != MotorCount) throw NotOne();
        return new(IsNull(o, "time") ? null : Clock(o, "time"), Int(o, "tzOffset"), Clock(o, "sleepStart"), Clock(o, "sleepEnd"), Bool(o, "asleep"), Bool(o, "resetting"), revision,
            motors.EnumerateArray().Select(m =>
            {
                if (m.ValueKind != JsonValueKind.Object) throw NotOne();
                var speed = Text(m, "speed");
                var state = Text(m, "state");
                return new WinderMotor(Bool(m, "enabled"), Int(m, "steps"), Speeds.Contains(speed) ? speed : throw NotOne(), Int(m, "runMinutes"), Int(m, "waitMinutes"),
                    States.Contains(state) ? state : "unknown", IsNull(m, "nextRunSec") ? null : Int(m, "nextRunSec"));
            }).ToList());
    }

    /// <summary>The last messages, at most ten short ones.</summary>
    internal static IReadOnlyList<string> ParseLog(string json)
    {
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Object || !doc.RootElement.TryGetProperty("lines", out var lines) || lines.ValueKind != JsonValueKind.Array) throw NotOne();
        return lines.EnumerateArray().Where(l => l.ValueKind == JsonValueKind.String).Take(10)
            .Select(l => new string(l.GetString()!.Where(ch => !char.IsControl(ch)).Take(96).ToArray())).ToList();
    }

    /// <summary>The change a phone asks for, from its JSON; null when it is not one.</summary>
    internal static WinderChange? ParseChange(string? json)
    {
        if (json is not { Length: > 0 and <= 2000 }) return null;
        try { return JsonSerializer.Deserialize<WinderChange>(json, JsonSerializerOptions.Web); }
        catch (JsonException) { return null; }
    }

    /// <summary>The form of a change; null when it changes nothing or a value is one the winder refuses.</summary>
    internal static IReadOnlyList<KeyValuePair<string, string>>? Form(WinderChange c)
    {
        if (c.Revision is null || !RevisionShape().IsMatch(c.Revision) || c.Motors is { Count: > MotorCount }) return null;
        var form = new List<KeyValuePair<string, string>> { new("revision", c.Revision) };
        var ok = true;
        void Add(string key, string value, bool valid) { ok &= valid; form.Add(new(key, value)); }
        void Number(string key, int? value, int min, int max)
        {
            if (value is { } v) Add(key, v.ToString(CultureInfo.InvariantCulture), v >= min && v <= max);
        }

        if (c.SleepStart is { } start) Add("sleepStart", start, ClockShape().IsMatch(start) && start != c.SleepEnd);
        if (c.SleepEnd is { } end) Add("sleepEnd", end, ClockShape().IsMatch(end));
        Number("tzOffset", c.TzOffset, -12, 14);
        for (var i = 0; i < (c.Motors?.Count ?? 0); i++)
        {
            if (c.Motors![i] is not { } m) continue;
            var key = $"m{i + 1}_";
            if (m.Enabled is { } on) Add(key + "enabled", on ? "1" : "0", true);
            Number(key + "steps", m.Steps, 200, 100_000);
            if (m.Speed is { } speed) Add(key + "speed", speed, Speeds.Contains(speed));
            Number(key + "time", m.RunMinutes, 1, 240);
            Number(key + "wait", m.WaitMinutes, 0, 1440);
        }
        if (c.CopyFirst) Add("copyFirst", "1", true);
        return ok && form.Count > 1 ? form : null;
    }

    private static JsonException NotOne() => new("not a watch winder");
    private static bool IsNull(JsonElement o, string name) => o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Null;
    private static int Int(JsonElement o, string name) =>
        o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var i) ? i : throw NotOne();
    private static bool Bool(JsonElement o, string name) =>
        o.TryGetProperty(name, out var v) && v.ValueKind is JsonValueKind.True or JsonValueKind.False ? v.GetBoolean() : throw NotOne();
    private static string Text(JsonElement o, string name) =>
        o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : throw NotOne();
    private static string Clock(JsonElement o, string name) => Text(o, name) is var t && ClockShape().IsMatch(t) ? t : throw NotOne();

    [GeneratedRegex(@"\A[0-9a-f]{1,8}\z")]
    private static partial Regex RevisionShape();
    [GeneratedRegex(@"\A([01][0-9]|2[0-3]):[0-5][0-9]\z")]
    private static partial Regex ClockShape();
}
