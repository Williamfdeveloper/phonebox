using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;

namespace PhoneBox.Agent;

/// <summary>What the Watch winder widget gets for one winder. Never the address or the key.</summary>
public sealed record WinderStatus(string Id, string Name, string State, string? ErrorKind, WinderReport? Report, IReadOnlyList<string>? Log);

/// <summary>The answer to Settings › Watch winders › Test.</summary>
public sealed record WinderTestResult(bool Ok, string? ErrorKind);

/// <summary>
/// The watch winders in the settings, read and controlled over the API of their firmware, only while a Watch winder widget on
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
        new(StatusCodes.Status503ServiceUnavailable, "noTime", "The winder does not know the time yet."),
        new(StatusCodes.Status502BadGateway, "key", "The winder does not accept the API key."),
    }.ToDictionary(r => r.Code);

    private sealed record Reading(string State, string? ErrorKind, WinderReport? Report, IReadOnlyList<string>? Log);
    private sealed class Slot
    {
        /// <summary>One request at a time: the winder's web server takes one, and an old answer never lands after a newer one.</summary>
        public readonly SemaphoreSlim Turn = new(1, 1);
        public volatile Reading Last = new(Connecting, null, null, null);
        public DateTime Due;
        public TimeSpan Wait;
    }

    private readonly ConfigStore _config;
    private readonly ILogger<WinderMonitor> _log;
    private readonly HttpClient _http;
    private readonly ConcurrentDictionary<(string Id, string Address, string? Key), Slot> _slots = new();

    internal TimeSpan PollEvery { get; init; } = TimeSpan.FromSeconds(3);
    internal TimeSpan ConfigCheck { get; init; } = TimeSpan.FromSeconds(1);
    internal TimeSpan ReadLimit { get; init; } = TimeSpan.FromSeconds(4);
    /// <summary>The winder passes a command on to its motors before it answers, which takes it a second or more.</summary>
    internal TimeSpan CommandLimit { get; init; } = TimeSpan.FromSeconds(7);
    /// <summary>How long the motors' board takes to report what a command made of it.</summary>
    internal TimeSpan Settle { get; init; } = TimeSpan.FromMilliseconds(300);

    public WinderMonitor(ConfigStore config, ILogger<WinderMonitor> log) : this(config, log, NewClient()) { }

    internal WinderMonitor(ConfigStore config, ILogger<WinderMonitor> log, HttpClient http)
    {
        _config = config;
        _log = log;
        _http = http;
    }

    /// <summary>Local addresses only, no redirects, no proxy, no cookies; an answer is a few hundred bytes.</summary>
    private static HttpClient NewClient()
    {
        var http = KlipperMonitor.NewClient(Dns.GetHostAddressesAsync);
        http.MaxResponseContentBufferSize = 64 * 1024;
        http.Timeout = Timeout.InfiniteTimeSpan; // every request has its own limit
        return http;
    }

    /// <summary>The winders one widget shows: every one without a name in its option, else the one with that name.</summary>
    private static IEnumerable<WinderDevice> ShownBy(WidgetConfig w, WinderConfig c) =>
        (w.Str("winder") ?? "").Trim() is { Length: > 0 } name ? c.Devices.Where(d => string.Equals(d.Name, name, StringComparison.OrdinalIgnoreCase)) : c.Devices;

    private static WinderDevice? Controlled(AgentConfig c, string? deviceId, string? widget, string id) =>
        c.Winder.Enabled && PanelWidgets.Find(c, deviceId, widget, WidgetType) is { } w && w.Bool("control") == true
            ? ShownBy(w, c.Winder).FirstOrDefault(d => d.Id == id) : null;

    /// <summary>What one phone gets: the winders its own widgets show, and the messages only where a widget asks for them.</summary>
    public IReadOnlyList<WinderStatus> Snapshot(string? deviceId) => Snapshot(_config.Get(), deviceId);

    internal IReadOnlyList<WinderStatus> Snapshot(AgentConfig c, string? deviceId)
    {
        var widgets = PanelWidgets.OnPagesOf(c, deviceId, WidgetType).ToList();
        var shown = widgets.SelectMany(w => ShownBy(w, c.Winder)).ToHashSet();
        var logged = widgets.Where(w => w.Bool("log") == true).SelectMany(w => ShownBy(w, c.Winder)).ToHashSet();
        return c.Winder.Devices.Where(shown.Contains).Select(d =>
        {
            var r = !c.Winder.Enabled ? new(Off, null, null, null) : _slots.GetValueOrDefault(KeyOf(d))?.Last ?? new(Connecting, null, null, null);
            return new WinderStatus(d.Id!, d.Name!, r.State, r.ErrorKind, r.Report, logged.Contains(d) ? r.Log : null);
        }).ToList();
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
        var shown = widgets.SelectMany(w => ShownBy(w, c.Winder)).Distinct().ToList();
        var logged = widgets.Where(w => w.Bool("log") == true).SelectMany(w => ShownBy(w, c.Winder)).ToHashSet();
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
            try { await Read(d, slot, logged.Contains(d), ct); } finally { slot.Turn.Release(); }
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

    private async Task Read(WinderDevice d, Slot slot, bool withLog, CancellationToken ct)
    {
        try
        {
            var report = WinderProtocol.Parse(await Get(d, "status", ct));
            slot.Last = new(Connected, null, report, withLog ? WinderProtocol.ParseLog(await Get(d, "log", ct)) : slot.Last.Log);
            slot.Wait = TimeSpan.Zero;
            slot.Due = DateTime.UtcNow + PollEvery;
        }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            var kind = KindOf(e);
            if (slot.Last.ErrorKind != kind) _log.LogInformation("winder {Name}: {Kind}", d.Name, kind); // never the address
            slot.Last = new(Error, kind, null, null);
            slot.Wait = TimeSpan.FromSeconds(Math.Clamp(slot.Wait.TotalSeconds * 2, 3, 30));
            slot.Due = DateTime.UtcNow + slot.Wait;
        }
    }

    /// <summary>One action: run, stop or home for a motor (1 to 4) or for all, or sync, which sends the time to the motors' board.</summary>
    /// <returns>Null when the winder took it, or why not.</returns>
    public Task<Refusal?> Act(string? deviceId, string? widget, string id, string? action, int? motor, ValueRateGate gate, CancellationToken ct)
    {
        var path = (action, motor) switch
        {
            ("run" or "stop" or "home", null) => $"motors/{action}",
            ("run" or "stop" or "home", >= 1 and <= WinderProtocol.MotorCount) => $"motors/{motor}/{action}",
            ("sync", null) => "sync",
            _ => null,
        };
        return Command(deviceId, widget, id, path, null, gate, ct);
    }

    /// <summary>A change of the settings. The winder refuses it when they were changed since the revision it was made on.</summary>
    public Task<Refusal?> Save(string? deviceId, string? widget, string id, WinderChange? change, ValueRateGate gate, CancellationToken ct) =>
        change is not null && WinderProtocol.Form(change) is { } form ? Command(deviceId, widget, id, "config", form, gate, ct) : Command(deviceId, widget, id, null, null, gate, ct);

    private async Task<Refusal?> Command(string? deviceId, string? widget, string id, string? path, IReadOnlyList<KeyValuePair<string, string>>? form, ValueRateGate gate, CancellationToken ct)
    {
        if (Controlled(_config.Get(), deviceId, widget, id) is not { } d) return NotAllowed;
        if (path is null) return BadValue;
        if (!gate.TryTake("winder:" + id)) return TooFast;
        var slot = await TurnOf(d, ct);
        try
        {
            // Settings may have changed while this waited: what was taken away then is not sent any more
            if (Controlled(_config.GetLive().Config, deviceId, widget, id) is not { } still || KeyOf(still) != KeyOf(d)) return NotAllowed;
            var (status, body) = await Ask(d, HttpMethod.Post, path, form, CommandLimit, ct);
            slot.Due = DateTime.MinValue;
            if (status == HttpStatusCode.OK)
            {
                if (form is not null) slot.Last = slot.Last with { State = Connected, ErrorKind = null, Report = WinderProtocol.Parse(body) };
                else
                {
                    // the phone sees what the command did with its answer; the command went through, whatever this reading says
                    await Task.Delay(Settle, CancellationToken.None);
                    await Read(d, slot, false, CancellationToken.None);
                }
                return null;
            }
            return FromWinder.GetValueOrDefault(Code(body) ?? "") ?? Unknown;
        }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            _log.LogInformation("winder {Name}: command not confirmed ({Kind})", d.Name, KindOf(e));
            return NeverSent(e) ? Offline : Unknown;
        }
        finally { slot.Turn.Release(); }
    }

    /// <summary>Settings › Test: asks the typed address once, with the typed key or the one saved for it.</summary>
    internal async Task<WinderTestResult> Test(WinderDevice typed, CancellationToken ct)
    {
        if (WinderConfig.ForTest(typed, _config.Get().Winder) is not { } d) return new(false, KlipperConfig.IsPublicLiteral(typed.Host) ? "notLocal" : "network");
        try
        {
            WinderProtocol.Parse(await Get(d, "status", ct));
            return new(true, null);
        }
        catch (Exception e) when (!ct.IsCancellationRequested) { return new(false, KindOf(e)); }
    }

    private async Task<string> Get(WinderDevice d, string path, CancellationToken ct)
    {
        var (status, body) = await Ask(d, HttpMethod.Get, path, null, ReadLimit, ct);
        if (status == HttpStatusCode.OK) return body;
        // the firmware from before the API says exactly this; any other device has its own page for a missing address
        throw status == HttpStatusCode.NotFound && body.Trim() == "Nao encontrado" ? new OldFirmwareException() : new HttpRequestException("status", null, status);
    }

    private async Task<(HttpStatusCode Status, string Body)> Ask(WinderDevice d, HttpMethod method, string path, IReadOnlyList<KeyValuePair<string, string>>? form, TimeSpan time, CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(time);
        using var req = new HttpRequestMessage(method, $"http://{Address(d)}/api/v1/{path}");
        // a connection of its own: HttpClient sends a request again by itself when a kept one turns out to be closed
        req.Headers.ConnectionClose = true;
        if (d.ApiKey is { } key) req.Headers.TryAddWithoutValidation("X-Api-Key", key);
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
