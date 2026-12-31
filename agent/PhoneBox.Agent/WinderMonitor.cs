using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;

namespace PhoneBox.Agent;

/// <summary>What the Watch winder widget gets for one winder. Never the address or the key. <paramref name="Group"/>: how many winders its group has. <paramref name="Device"/>: the name in the settings of the winder the group is read through.</summary>
public sealed record WinderStatus(string Id, string Name, string State, string? ErrorKind, WinderReport? Report, IReadOnlyList<string>? Log, int Group, string Device);

/// <summary>The answer to Settings › Watch winders › Test.</summary>
public sealed record WinderTestResult(bool Ok, string? ErrorKind);

/// <summary>
/// The watch winders in the settings. Each one is the way in to its group: the group's server answers for all of its winders, and
/// when another winder takes over, the monitor finds it at the addresses the group gave before. Read and controlled over the API of their firmware, only while a Watch winder widget on
/// an enabled page shows them. An action or a change comes from the phone as the winder's id and checked values, and is sent
/// only for a widget with its control option on (off by default) that shows that winder.
/// </summary>
public sealed class WinderMonitor : BackgroundService
{
    public const string WidgetType = "winder";
    internal const string Off = "off", Connecting = "connecting", Connected = "connected", Error = "error";

    /// <summary>A refusal: the HTTP status, a code the phone translates, and the agent's own words (never an address).</summary>
    public sealed record Refusal(int Status, string Code, string Error);
    internal static readonly Refusal NotAllowed = new(StatusCodes.Status403Forbidden, "not-allowed", "This winder is not on a Watch winder widget that may control it.");
    internal static readonly Refusal BadValue = new(StatusCodes.Status400BadRequest, "value", "The winder does not take this action or value.");
    internal static readonly Refusal TooFast = new(StatusCodes.Status429TooManyRequests, "rate", $"At most {ValueRateGate.PerSecond} commands a second for one winder.");
    internal static readonly Refusal Offline = new(StatusCodes.Status502BadGateway, "offline", "The winder could not be reached. Nothing was sent.");
    internal static readonly Refusal Unknown = new(StatusCodes.Status504GatewayTimeout, "unknown", "The winder did not confirm the command. It may have run it.");
    // what the winder itself answers; its 401 is about the winder's key, so it does not go on as one about this phone
    private static readonly Dictionary<string, Refusal> FromWinder = new Refusal[]
    {
        BadValue,
        new(StatusCodes.Status409Conflict, "changed", "The winder's settings were changed somewhere else."),
        new(StatusCodes.Status409Conflict, "disabled", "The motor is turned off."),
        new(StatusCodes.Status409Conflict, "asleep", "The winder is in its sleep hours."),
        new(StatusCodes.Status409Conflict, "resetting", "The winder is being reset."),
        new(StatusCodes.Status409Conflict, "door", "The winder's door is open."),
        new(StatusCodes.Status409Conflict, "busy", "The winder is looking for its motors."),
        new(StatusCodes.Status409Conflict, "running", "A motor is running."),
        Offline,
        new(StatusCodes.Status503ServiceUnavailable, "noTime", "The winder does not know the time yet."),
        new(StatusCodes.Status502BadGateway, "key", "The winder does not accept the API key."),
    }.ToDictionary(r => r.Code);

    /// <param name="Group">The last one read; it stays while the winders do not answer, so their names do.</param>
    private sealed record Reading(string State, string? ErrorKind, WinderGroup? Group, IReadOnlyDictionary<string, IReadOnlyList<string>> Logs);
    private static readonly Reading Nothing = new(Connecting, null, null, new Dictionary<string, IReadOnlyList<string>>());
    private sealed class Slot
    {
        /// <summary>One request at a time: the winder's web server takes one, and an old answer never lands after a newer one.</summary>
        public readonly SemaphoreSlim Turn = new(1, 1);
        public volatile Reading Last = Nothing;
        /// <summary>The address that answered last: the group's server, or the one in the settings before the first answer.</summary>
        public string? At;
        public DateTime Due;
        public TimeSpan Wait;
    }

    private readonly ConfigStore _config;
    private readonly ILogger<WinderMonitor> _log;
    private readonly HttpClient _http;
    private readonly ConcurrentDictionary<(string Id, string Address, string? Key), Slot> _slots = new();
    /// <summary>For each address in the settings, the other addresses its group had: one of them answers when that one is off.</summary>
    private readonly Dictionary<string, string[]> _known;
    private readonly string? _knownFile;

    internal TimeSpan PollEvery { get; init; } = TimeSpan.FromSeconds(3);
    internal TimeSpan ConfigCheck { get; init; } = TimeSpan.FromSeconds(1);
    internal TimeSpan ReadLimit { get; init; } = TimeSpan.FromSeconds(5);
    /// <summary>The winder passes a command on to its motors before it answers, which takes it a second or more, and a group's server first passes it on to another winder.</summary>
    internal TimeSpan CommandLimit { get; init; } = TimeSpan.FromSeconds(9);
    /// <summary>How long the motors' board takes to report what a command made of it.</summary>
    internal TimeSpan Settle { get; init; } = TimeSpan.FromMilliseconds(300);

    public WinderMonitor(ConfigStore config, ILogger<WinderMonitor> log) : this(config, log, NewClient(), Path.Combine(config.DataDir, "winders.json")) { }

    internal WinderMonitor(ConfigStore config, ILogger<WinderMonitor> log, HttpClient http, string? knownFile = null)
    {
        _config = config;
        _log = log;
        _http = http;
        _knownFile = knownFile;
        _known = Load(knownFile);
    }

    private static Dictionary<string, string[]> Load(string? file)
    {
        try { return file is not null && File.Exists(file) ? JsonSerializer.Deserialize<Dictionary<string, string[]>>(File.ReadAllText(file)) ?? [] : []; }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { return []; } // found again at the next answer
    }

    private string[] KnownBeside(string address)
    {
        lock (_known) return _known.GetValueOrDefault(address) ?? [];
    }

    private void Remember(string address, WinderGroup group)
    {
        var now = group.Members.Select(m => m.Address).OfType<string>().ToArray();
        lock (_known)
        {
            if ((_known.GetValueOrDefault(address) ?? []).SequenceEqual(now)) return;
            var used = _config.Get().Winder.Devices.Select(Address).ToHashSet();
            foreach (var gone in _known.Keys.Where(k => !used.Contains(k)).ToList()) _known.Remove(gone);
            _known[address] = now;
            if (_knownFile is null) return;
            try
            {
                File.WriteAllText(_knownFile + ".tmp", JsonSerializer.Serialize(_known));
                File.Move(_knownFile + ".tmp", _knownFile, true);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { _log.LogWarning("winder: could not save the group's addresses"); }
        }
    }

    /// <summary>Local addresses only, no redirects, no proxy, no cookies; an answer has about a kilobyte for each winder.</summary>
    private static HttpClient NewClient()
    {
        var http = KlipperMonitor.NewClient((host, ct) => Resolve(host, Dns.GetHostAddressesAsync, ct));
        http.MaxResponseContentBufferSize = 64 * 1024;
        http.Timeout = Timeout.InfiniteTimeSpan; // every request has its own limit
        return http;
    }

    /// <summary>
    /// The addresses of a winder's name. A ".local" name (winder.local) is asked for its IPv4 address alone first: the ESP32 has
    /// no IPv6 one, and Windows waits seconds for it when asked for both.
    /// </summary>
    internal static async Task<IPAddress[]> Resolve(string host, Func<string, AddressFamily, CancellationToken, Task<IPAddress[]>> dns, CancellationToken ct)
    {
        if (host.EndsWith(".local", StringComparison.OrdinalIgnoreCase))
        {
            try { if (await dns(host, AddressFamily.InterNetwork, ct) is { Length: > 0 } v4) return v4; }
            catch (SocketException) { } // no IPv4 address: any other one
        }
        return await dns(host, AddressFamily.Unspecified, ct);
    }

    /// <summary>
    /// The winders in the settings one widget may show: every one without a name in its option, else the one with that name. A name
    /// no one has there may be one winder's own name, which only the group knows.
    /// </summary>
    private static IEnumerable<WinderDevice> AskedBy(WidgetConfig w, WinderConfig c) =>
        NameIn(w) is { } name && c.Devices.Where(d => Same(d.Name, name)).ToList() is { Count: > 0 } named ? named : c.Devices;

    private static bool Shows(WidgetConfig w, WinderDevice d, WinderMember? member) =>
        NameIn(w) is not { } name || Same(d.Name, name) || (member is not null && Same(member.Name, name));

    private static string? NameIn(WidgetConfig w) => (w.Str("winder") ?? "").Trim() is { Length: > 0 } name ? name : null;
    private static bool Same(string? a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    private static WidgetConfig? Controlling(AgentConfig c, string? deviceId, string? widget) =>
        c.Winder.Enabled && PanelWidgets.Find(c, deviceId, widget, WidgetType) is { } w && w.Bool("control") == true ? w : null;

    /// <summary>What one phone gets: the winders its own widgets show, and the messages only where a widget asks for them.</summary>
    public IReadOnlyList<WinderStatus> Snapshot(string? deviceId) => Snapshot(_config.Get(), deviceId);

    internal IReadOnlyList<WinderStatus> Snapshot(AgentConfig c, string? deviceId)
    {
        var widgets = PanelWidgets.OnPagesOf(c, deviceId, WidgetType).ToList();
        var asked = widgets.SelectMany(w => AskedBy(w, c.Winder)).ToHashSet();
        var seen = new HashSet<string>(); // two winders in the settings may be of the same group
        var list = new List<WinderStatus>();
        foreach (var d in c.Winder.Devices.Where(asked.Contains))
        {
            var r = !c.Winder.Enabled ? Nothing with { State = Off } : _slots.GetValueOrDefault(KeyOf(d))?.Last ?? Nothing;
            // before the first answer the winder has only its name in the settings
            if (r.Group is null) list.Add(new(d.Id!, d.Name!, r.State, r.ErrorKind, null, null, 1, d.Name!));
            foreach (var m in r.Group?.Members ?? [])
            {
                if (!widgets.Any(w => AskedBy(w, c.Winder).Contains(d) && Shows(w, d, m)) || !seen.Add(m.Id)) continue;
                var (state, kind) = r.State == Error ? (Error, r.ErrorKind) : !m.Online ? (Error, "offline") : (m.Report is null ? Connecting : Connected, null);
                var logged = widgets.Any(w => w.Bool("log") == true && Shows(w, d, m));
                list.Add(new($"{d.Id}.{m.Id}", m.Name, state, kind, state == Connected ? m.Report : null, state == Connected && logged ? r.Logs.GetValueOrDefault(m.Id) : null, r.Group!.Members.Count, d.Name!));
            }
        }
        return list;
    }

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                _ = PollOnce(ct); // not waited for: a winder that takes its time must not hold back the others
                await Task.Delay(ConfigCheck, ct);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        finally { _slots.Clear(); }
    }

    /// <summary>Reads each shown winder whose turn it is and that is not busy, and forgets the ones no longer shown.</summary>
    internal Task PollOnce(CancellationToken ct)
    {
        var c = _config.Get();
        var widgets = c.Winder.Enabled ? PanelWidgets.OnEnabledPages(c, WidgetType).ToList() : [];
        var shown = widgets.SelectMany(w => AskedBy(w, c.Winder)).Distinct().ToList();
        var keys = shown.Select(KeyOf).ToHashSet();
        foreach (var (key, old) in _slots)
        {
            // a busy one stays until it is done, so commands stay in order (as for the lights)
            if (keys.Contains(key) || !old.Turn.Wait(0, CancellationToken.None)) continue;
            _slots.TryRemove(key, out _);
            old.Turn.Release();
        }
        return Task.WhenAll(shown.Select(async d =>
        {
            var slot = SlotOf(d);
            if (DateTime.UtcNow < slot.Due || !slot.Turn.Wait(0, CancellationToken.None)) return;
            try { await Read(d, slot, m => widgets.Any(w => w.Bool("log") == true && AskedBy(w, c.Winder).Contains(d) && Shows(w, d, m)), ct); } finally { slot.Turn.Release(); }
        }));
    }

    private static (string, string, string?) KeyOf(WinderDevice d) => (d.Id!, Address(d), d.ApiKey);
    private Slot SlotOf(WinderDevice d) => _slots.GetOrAdd(KeyOf(d), _ => new Slot());

    /// <summary>Waits for the winder's turn. A queue that was forgotten in between is not used: another command may have the new one.</summary>
    private async Task<Slot> TurnOf(WinderDevice d, CancellationToken ct)
    {
        while (true)
        {
            var slot = SlotOf(d);
            await slot.Turn.WaitAsync(ct);
            if (ReferenceEquals(_slots.GetValueOrDefault(KeyOf(d)), slot)) return slot;
            slot.Turn.Release();
        }
    }

    private async Task Read(WinderDevice d, Slot slot, Func<WinderMember, bool>? logged, CancellationToken ct)
    {
        try
        {
            var (at, group) = await Find(d, slot.At ?? Address(d), ct);
            slot.At = at;
            var logs = new Dictionary<string, IReadOnlyList<string>>();
            foreach (var m in group.Members)
            {
                if (logged is null) { if (slot.Last.Logs.GetValueOrDefault(m.Id) is { } old) logs[m.Id] = old; }
                else if (m.Report is not null && logged(m)) logs[m.Id] = WinderProtocol.ParseLog(await Get(at, d.ApiKey, $"winders/{m.Id}/log", ct));
            }
            slot.Last = new(Connected, null, group, logs);
            Remember(Address(d), group);
            slot.Wait = TimeSpan.Zero;
            slot.Due = DateTime.UtcNow + PollEvery;
        }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            var kind = KindOf(e);
            if (slot.Last.ErrorKind != kind) _log.LogInformation("winder {Name}: {Kind}", d.Name, kind); // never the address
            slot.Last = Nothing with { State = Error, ErrorKind = kind, Group = slot.Last.Group };
            slot.Wait = TimeSpan.FromSeconds(Math.Clamp(slot.Wait.TotalSeconds * 2, 3, 30));
            slot.Due = DateTime.UtcNow + slot.Wait;
        }
    }

    /// <summary>The group, asked of its server where possible: at the last address, else at every other one the group had.</summary>
    private async Task<(string At, WinderGroup Group)> Find(WinderDevice d, string first, CancellationToken ct)
    {
        async Task<(string At, WinderGroup Group)?> Try(string at)
        {
            try { return (at, WinderProtocol.ParseGroup(await Get(at, d.ApiKey, "group", ct))); }
            catch (Exception) when (!ct.IsCancellationRequested) { return null; }
        }

        (string At, WinderGroup Group) found;
        try { found = (first, WinderProtocol.ParseGroup(await Get(first, d.ApiKey, "group", ct))); }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            var own = Address(d);
            var others = await Task.WhenAll(KnownBeside(own).Append(own).Where(a => a != first).Distinct().Select(Try));
            if (others.OfType<(string At, WinderGroup Group)>().OrderByDescending(o => o.Group.Self == o.Group.Server).Cast<(string, WinderGroup)?>().FirstOrDefault() is not { } other) throw;
            found = other;
        }
        return found.Group.ServerElsewhere is { } server && server != first && await Try(server) is { } atServer && atServer.Group.Self == atServer.Group.Server ? atServer : found;
    }

    /// <summary>One action: run, stop or home for a motor (1 to 4) or for all, sync, which sends the time to the motors' board, or detect, which looks for the motors.</summary>
    /// <returns>Null when the winder took it, or why not.</returns>
    public Task<Refusal?> Act(string? deviceId, string? widget, string id, string? action, int? motor, ValueRateGate gate, CancellationToken ct)
    {
        var path = (action, motor) switch
        {
            ("run" or "stop" or "home", null) => $"motors/{action}",
            ("run" or "stop" or "home", >= 1 and <= WinderProtocol.MotorCount) => $"motors/{motor}/{action}",
            ("sync" or "detect", null) => action,
            _ => null,
        };
        return Command(deviceId, widget, id, path, null, gate, ct);
    }

    /// <summary>A change of the settings. The winder refuses it when they were changed since the revision it was made on.</summary>
    public Task<Refusal?> Save(string? deviceId, string? widget, string id, WinderChange? change, ValueRateGate gate, CancellationToken ct) =>
        change is not null && WinderProtocol.Form(change) is { } form ? Command(deviceId, widget, id, "config", form, gate, ct) : Command(deviceId, widget, id, null, null, gate, ct);

    /// <summary>The winder's name, kept by the group. "" goes back to its number.</summary>
    public Task<Refusal?> Rename(string? deviceId, string? widget, string id, string? name, ValueRateGate gate, CancellationToken ct) =>
        Command(deviceId, widget, id, WinderProtocol.CleanName(name) is null ? null : RenamePath, [new("id", id[(id.IndexOf('.') + 1)..]), new("name", name?.Trim() ?? "")], gate, ct);

    private const string RenamePath = "group/rename";

    private async Task<Refusal?> Command(string? deviceId, string? widget, string id, string? path, IReadOnlyList<KeyValuePair<string, string>>? form, ValueRateGate gate, CancellationToken ct)
    {
        var dot = id.IndexOf('.');
        WinderDevice? Allowed(AgentConfig c) => dot > 0 && Controlling(c, deviceId, widget) is { } w ? AskedBy(w, c.Winder).FirstOrDefault(d => d.Id == id[..dot]) : null;
        if (Allowed(_config.Get()) is not { } d) return NotAllowed;
        if (path is null) return BadValue;
        if (!gate.TryTake("winder:" + id)) return TooFast;
        var slot = await TurnOf(d, ct);
        try
        {
            // after a start of this computer the phone may be first, before the group was read
            if (slot.Last.Group is null) await Read(d, slot, null, ct);
            // Settings may have changed while this waited: what was taken away then is not sent any more
            var c = _config.GetLive().Config;
            if (Allowed(c) is not { } still || KeyOf(still) != KeyOf(d)) return NotAllowed;
            if (slot.Last.Group is null) return Offline;
            if (slot.Last.Group.Members.FirstOrDefault(m => m.Id == id[(dot + 1)..]) is not { } member || !Shows(Controlling(c, deviceId, widget)!, d, member)) return NotAllowed;
            var full = path == RenamePath ? path : $"winders/{member.Id}/{path}";
            for (var again = false; ; again = true)
            {
                var at = slot.At ?? Address(d);
                Refusal refused;
                try
                {
                    var (status, body) = await Ask(at, d.ApiKey, HttpMethod.Post, full, form, CommandLimit, ct);
                    slot.Due = DateTime.MinValue;
                    if (status == HttpStatusCode.OK)
                    {
                        if (path == RenamePath) slot.Last = slot.Last with { State = Connected, ErrorKind = null, Group = WinderProtocol.ParseGroup(body) };
                        else if (form is not null) slot.Last = slot.Last with { State = Connected, ErrorKind = null, Group = With(slot.Last.Group!, member.Id, WinderProtocol.Parse(body)) };
                        else
                        {
                            // the phone sees what the command did with its answer; the command went through, whatever this reading says
                            await Task.Delay(Settle, CancellationToken.None);
                            await Read(d, slot, null, CancellationToken.None);
                        }
                        return null;
                    }
                    var code = Code(body);
                    if (code is not ("notServer" or "notFound")) return FromWinder.GetValueOrDefault(code ?? "") ?? Unknown;
                    refused = Offline;
                }
                catch (Exception e) when (!ct.IsCancellationRequested)
                {
                    slot.Due = DateTime.MinValue;
                    _log.LogInformation("winder {Name}: command not confirmed ({Kind})", d.Name, KindOf(e));
                    if (!NeverSent(e)) return Unknown;
                    refused = Offline;
                }
                // nothing was done. When another winder answers for the group now, the command goes there, once
                if (again) return refused;
                await Read(d, slot, null, ct);
                if (slot.Last.State != Connected || slot.At == at) return refused;
            }
        }
        finally { slot.Turn.Release(); }
    }

    private static WinderGroup With(WinderGroup group, string id, WinderReport report) =>
        group with { Members = group.Members.Select(m => m.Id == id ? m with { Report = report } : m).ToList() };

    /// <summary>Settings › Test: asks the typed address once, with the typed key or the one saved for it.</summary>
    internal async Task<WinderTestResult> Test(WinderDevice typed, CancellationToken ct)
    {
        if (WinderConfig.ForTest(typed, _config.Get().Winder) is not { } d) return new(false, KlipperConfig.IsPublicLiteral(typed.Host) ? "notLocal" : "network");
        try
        {
            WinderProtocol.ParseGroup(await Get(Address(d), d.ApiKey, "group", ct));
            return new(true, null);
        }
        catch (Exception e) when (!ct.IsCancellationRequested) { return new(false, KindOf(e)); }
    }

    private async Task<string> Get(string at, string? apiKey, string path, CancellationToken ct)
    {
        var (status, body) = await Ask(at, apiKey, HttpMethod.Get, path, null, ReadLimit, ct);
        if (status == HttpStatusCode.OK) return body;
        // the firmware from before the groups says exactly this; any other device has its own page for a missing address
        throw status == HttpStatusCode.NotFound && body.Trim() == "Nao encontrado" ? new OldFirmwareException() : new HttpRequestException("status", null, status);
    }

    private async Task<(HttpStatusCode Status, string Body)> Ask(string at, string? apiKey, HttpMethod method, string path, IReadOnlyList<KeyValuePair<string, string>>? form, TimeSpan time, CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(time);
        using var req = new HttpRequestMessage(method, $"http://{at}/api/v1/{path}");
        // a connection of its own: HttpClient sends a request again by itself when a kept one turns out to be closed
        req.Headers.ConnectionClose = true;
        if (apiKey is { } key) req.Headers.TryAddWithoutValidation("X-Api-Key", key);
        if (form is not null) req.Content = new FormUrlEncodedContent(form);
        using var res = await _http.SendAsync(req, limit.Token);
        return (res.StatusCode, await res.Content.ReadAsStringAsync(limit.Token));
    }

    private static string Address(WinderDevice d) => $"{(d.Host!.Contains(':') ? $"[{d.Host}]" : d.Host)}:{d.Port}";

    private static string? Code(string body)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            return doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("error", out var e) && e.ValueKind == JsonValueKind.String ? e.GetString() : null;
        }
        catch (JsonException) { return null; }
    }

    private sealed class OldFirmwareException : Exception;

    /// <summary>True for a failure to connect: the winder cannot have got the command. A TimeoutException is the connection's own limit; an answer that takes too long is a cancel without one.</summary>
    private static bool NeverSent(Exception e)
    {
        for (var x = e; x is not null; x = x.InnerException)
            if (x is KlipperMonitor.NotLocalException or TimeoutException or SocketException { SocketErrorCode: SocketError.ConnectionRefused or SocketError.HostNotFound or SocketError.TryAgain or SocketError.NoData or SocketError.HostUnreachable or SocketError.NetworkUnreachable }) return true;
        return false;
    }

    /// <summary>The kind of a failure for the phone and the settings page; never its text, which names the address.</summary>
    private static string KindOf(Exception e) => e switch
    {
        HttpRequestException { StatusCode: HttpStatusCode.Unauthorized } => "key",
        OldFirmwareException => "oldFirmware",
        HttpRequestException { StatusCode: not null } or JsonException => "notWinder",
        _ => KlipperMonitor.ErrorKind(e) == "notLocal" ? "notLocal" : "network",
    };
}
