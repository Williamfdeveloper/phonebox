using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging.Abstractions;
using PhoneBox.Agent;
using Xunit;

/// <summary>The Watch winder widget's agent side.</summary>
public sealed class WinderTests
{
    [Fact]
    public void AWinderIsOffByDefaultAndKeepsOnlyLocalAddresses()
    {
        Assert.False(new AgentConfig().Winder.Enabled);
        var c = WinderConfig.Normalized(new()
        {
            Devices = [new() { Name = "Desk", Host = "192.168.1.90" }, new() { Name = "Net", Host = "8.8.8.8" }, new() { Name = "desk", Host = "winder.local", Port = 99999 }, new() { Host = "192.168.1.91" }],
        });
        Assert.Equal(["Desk", "desk 2", "Winder"], c.Devices.Select(d => d.Name));
        Assert.Equal(["desk", "desk-2", "winder"], c.Devices.Select(d => d.Id));
        Assert.All(c.Devices, d => Assert.Equal(80, d.Port));
    }

    [Fact]
    public void TheIdStaysWhenAWinderIsRenamed()
    {
        var c = WinderConfig.Normalized(new() { Devices = [new() { Name = "Desk", Host = "192.168.1.90" }] });
        c.Devices[0].Name = "Shelf";
        c.Devices.Insert(0, new() { Name = "Desk", Host = "192.168.1.91" });
        Assert.Equal(["desk-2", "desk"], WinderConfig.Normalized(c).Devices.Select(d => d.Id));
    }

    [Fact]
    public void AtMostFourWindersAreKept() =>
        Assert.Equal(4, WinderConfig.Normalized(new() { Devices = [.. Enumerable.Range(1, 6).Select(i => new WinderDevice { Host = $"192.168.1.{i}" })] }).Devices.Count);

    [Fact]
    public void ThePhonesSettingsNeverNameAnAddress()
    {
        var c = new AgentConfig { Winder = new() { Enabled = true, Devices = [new() { Name = "Desk", Host = "192.168.1.90", ApiKey = Key }] } };
        var sent = JsonSerializer.Serialize(c.ToPublic());
        Assert.DoesNotContain("192.168.1.90", sent);
        Assert.DoesNotContain(Key, sent);
    }

    private const string Key = "000fa1ff0405060708090a0b0c0d0efe";

    [Fact]
    public void TheSettingsPageLearnsOnlyThatAKeyIsSaved()
    {
        var page = JsonNode.Parse($$$"""{"winder":{"devices":[{"name":"Desk","apiKey":"{{{Key}}}"},{"name":"Shelf","apiKey":null}]}}""")!.AsObject();
        WinderConfig.Redact(page);
        Assert.Equal("""{"winder":{"devices":[{"name":"Desk","apiKeySet":true},{"name":"Shelf","apiKeySet":false}]}}""", page.ToJsonString());
    }

    [Fact]
    public void ASavedKeyStaysWithItsAddressOnly()
    {
        WinderConfig stored = new() { Devices = [new() { Id = "desk", Name = "Desk", Host = "192.168.1.90", ApiKey = Key }] };
        string? After(WinderDevice sent)
        {
            var c = new AgentConfig { Winder = new() { Devices = [sent] } };
            WinderConfig.KeepApiKeys(c, stored);
            return c.Winder.Devices[0].ApiKey;
        }
        Assert.Equal(Key, After(new() { Id = "desk", Name = "Renamed", Host = "192.168.1.90" }));
        Assert.Null(After(new() { Id = "desk", Name = "Desk", Host = "192.168.1.91" }));
        Assert.Null(After(new() { Id = "desk", Name = "Desk", Host = "192.168.1.90", Port = 81 }));
        Assert.Equal("", After(new() { Id = "desk", Name = "Desk", Host = "192.168.1.90", ApiKey = "" }));
        Assert.Equal(Key, WinderConfig.ForTest(new() { Host = "192.168.1.90" }, stored)!.ApiKey);
        Assert.Null(WinderConfig.ForTest(new() { Host = "192.168.1.90", ApiKey = "" }, stored)!.ApiKey);
    }

    // ------------------------------------------------------------ the winder's API

    private const string Motor = """{"enabled":true,"steps":3200,"speed":"normal","runMinutes":3,"waitMinutes":10,"state":"running","nextRunSec":412}""";
    private const string LastMotor = """{"enabled":false,"steps":3200,"speed":"lento","runMinutes":5,"waitMinutes":0,"state":"waltzing","nextRunSec":null}""";
    private const string Frame = """{"api":1,"time":"14:32","tzOffset":-3,"sleepStart":"22:00","sleepEnd":"07:00","asleep":false,"resetting":false,"revision":"REV","motors":[MOTORS]}""";
    private static string Status(string revision = "9f3c21ab", string? motors = null) =>
        Frame.Replace("REV", revision).Replace("MOTORS", motors ?? string.Join(',', Motor, Motor, Motor, LastMotor));

    [Fact]
    public void AStatusIsReadWithItsFourMotors()
    {
        var r = WinderProtocol.Parse(Status());
        Assert.Equal(("14:32", -3, "22:00", "07:00", false, false, "9f3c21ab"), (r.Time, r.TzOffset, r.SleepStart, r.SleepEnd, r.Asleep, r.Resetting, r.Revision));
        Assert.Equal(new WinderMotor(true, 3200, "normal", 3, 10, "running", 412), r.Motors[0]);
        Assert.Equal(new WinderMotor(false, 3200, "lento", 5, 0, "unknown", null), r.Motors[3]); // a state this version doesn't know
        Assert.Null(WinderProtocol.Parse(Status().Replace("\"14:32\"", "null")).Time);
    }

    [Fact]
    public void AnotherDevicesAnswerIsNotAWinders()
    {
        foreach (var other in new[] { "<html>router</html>", "[]", "{}", "null", Status().Replace("\"api\":1", "\"api\":2"), Status(motors: Motor), Status().Replace("3200", "\"3200\""), Status().Replace("9f3c21ab", "../x") })
            Assert.ThrowsAny<JsonException>(() => WinderProtocol.Parse(other));
    }

    private static string? Form(WinderChange c) => WinderProtocol.Form(c) is { } f ? string.Join('&', f.Select(p => $"{p.Key}={p.Value}")) : null;
    private static WinderChange Change(params WinderMotorChange?[] motors) => new("9f3c21ab", null, null, null, motors, false);

    [Fact]
    public void AChangeCarriesOnlyWhatChanged()
    {
        Assert.Equal("revision=9f3c21ab&m2_enabled=0&m2_speed=rapido", Form(Change(null, new(false, null, "rapido", null, null))));
        Assert.Equal("revision=9f3c21ab&m1_steps=200&m1_time=240&m1_wait=1440", Form(Change(new WinderMotorChange(null, 200, null, 240, 1440))));
        Assert.Equal("revision=1&sleepStart=22:30&sleepEnd=06:00&tzOffset=-12&copyFirst=1", Form(new("1", "22:30", "06:00", -12, null, true)));
    }

    [Fact]
    public void AChangeIsReadFromThePhonesJson()
    {
        Assert.Equal("revision=9f3c21ab&m2_enabled=0&m2_wait=5", Form(WinderProtocol.ParseChange("""{"revision":"9f3c21ab","motors":[null,{"enabled":false,"waitMinutes":5}]}""")!));
        foreach (var bad in new[] { null, "", "null", "[]", "{", """{"tzOffset":"x"}""", new string(' ', 2001) }) Assert.Null(WinderProtocol.ParseChange(bad));
    }

    [Fact]
    public void AChangeTheWinderWouldRefuseIsNotSent()
    {
        foreach (var bad in new[] { new WinderMotorChange(null, 199, null, null, null), new(null, 100001, null, null, null), new(null, null, "turbo", null, null), new(null, null, null, 0, null), new(null, null, null, 241, null), new(null, null, null, null, -1), new(null, null, null, null, 1441) })
            Assert.Null(Form(Change(bad)));
        foreach (var bad in new WinderChange[] { new("1", "7:00", null, null, null, false), new("1", "24:00", null, null, null, false), new("1", "07:00", "07:00", null, null, false), new("1", null, null, 13, null, false), new("1", null, null, null, null, false), new(null, null, null, 1, null, false), new("1&x=2", null, null, 1, null, false) })
            Assert.Null(Form(bad));
        Assert.Null(Form(Change(null, null, null, null, new(true, null, null, null, null))));
    }

    // ------------------------------------------------------------ reading and controlling it

    private sealed class Fixture : HttpMessageHandler
    {
        private static int _writes;
        private readonly string _file = Path.Combine(Directory.CreateTempSubdirectory("phonebox-winder-").FullName, "config.json");
        public readonly ConfigStore Config;
        public readonly WinderMonitor Monitor;
        public readonly List<string> Calls = [];
        public Func<HttpRequestMessage, Task<HttpResponseMessage>>? Override;
        public int Busiest;
        public string[] Sent => Calls.Where(c => c.StartsWith("POST")).ToArray();
        private int _now;

        public Fixture(bool enabled = true, bool control = true, string winder = "", bool page = true, bool log = false)
        {
            Write(enabled, control, winder, page, log);
            Config = new ConfigStore(_file, TimeSpan.Zero);
            Monitor = new(Config, NullLogger<WinderMonitor>.Instance, new HttpClient(this, false)) { PollEvery = TimeSpan.Zero, CommandLimit = TimeSpan.FromMilliseconds(400), Settle = TimeSpan.Zero };
        }

        public void Write(bool enabled = true, bool control = true, string winder = "", bool page = true, bool log = false)
        {
            File.WriteAllText(_file, JsonSerializer.Serialize(new
            {
                winder = new { enabled, devices = new[] { new { name = "Desk", host = "192.168.1.90", port = 80, apiKey = Key }, new { name = "Shelf", host = "192.168.1.91", port = 80, apiKey = Key } } },
                pages = new object[] { new { id = "home", title = "Home", widgets = Array.Empty<object>() }, new { id = "desk", title = "Desk", enabled = page, widgets = new[] { new { id = "w1", type = "winder", x = 0, y = 0, w = 8, h = 4, options = new { control, winder, log } } } } },
            }));
            File.SetLastWriteTimeUtc(_file, DateTime.UtcNow.AddSeconds(Interlocked.Increment(ref _writes)));
        }

        public Task<WinderMonitor.Refusal?> Act(string action, int? motor = null, string id = "desk", string? widget = "desk/w1", ValueRateGate? gate = null) =>
            Monitor.Act(null, widget, id, action, motor, gate ?? new ValueRateGate(), default);
        public Task<WinderMonitor.Refusal?> Save(WinderChange change) => Monitor.Save(null, "desk/w1", "desk", change, new ValueRateGate(), default);
        public WinderStatus Desk => Monitor.Snapshot(null).Single(w => w.Id == "desk");

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct)
        {
            var busy = Interlocked.Increment(ref _now);
            Busiest = Math.Max(Busiest, busy);
            try
            {
                var body = r.Content is null ? "" : await r.Content.ReadAsStringAsync(ct);
                Assert.Equal(Key, r.Headers.GetValues("X-Api-Key").Single());
                Assert.True(r.Headers.ConnectionClose);
                lock (Calls) Calls.Add($"{r.Method} {r.RequestUri} {body}".TrimEnd());
                if (Override is not null) return await Override(r).WaitAsync(ct);
                return Json(r.RequestUri!.AbsolutePath.EndsWith("/log") ? """{"lines":["M1 RUN D=750 T=3"]}""" : r.Method == HttpMethod.Get || r.RequestUri.AbsolutePath.EndsWith("/config") ? Status() : """{"ok":true}""");
            }
            finally { Interlocked.Decrement(ref _now); }
        }
    }

    private static HttpResponseMessage Json(string text, int status = 200) => new((HttpStatusCode)status) { Content = new StringContent(text, Encoding.UTF8, "application/json") };

    [Theory]
    [InlineData("run", 1, "motors/1/run")]
    [InlineData("stop", 4, "motors/4/stop")]
    [InlineData("home", 2, "motors/2/home")]
    [InlineData("run", null, "motors/run")]
    [InlineData("stop", null, "motors/stop")]
    [InlineData("home", null, "motors/home")]
    [InlineData("sync", null, "sync")]
    public async Task EachActionGoesToItsOwnPathOnce(string action, int? motor, string path)
    {
        var f = new Fixture();
        Assert.Null(await f.Act(action, motor));
        Assert.Equal([$"POST http://192.168.1.90/api/v1/{path}"], f.Sent);
    }

    [Theory]
    [InlineData(409, "asleep", 409)]
    [InlineData(409, "disabled", 409)]
    [InlineData(409, "changed", 409)]
    [InlineData(409, "resetting", 409)]
    [InlineData(400, "value", 400)]
    [InlineData(503, "noTime", 503)]
    [InlineData(401, "key", 502)] // not a 401: that would mean this phone's own pairing
    public async Task AWindersRefusalReachesThePhoneAsItsCode(int status, string code, int sent)
    {
        var f = new Fixture { Override = _ => Task.FromResult(Json($$"""{"error":"{{code}}"}""", status)) };
        var r = await f.Act("run", 1);
        Assert.Equal((sent, code), (r!.Status, r.Code));
        Assert.Single(f.Calls);
    }

    [Fact]
    public async Task AnAnswerThatNeverComesIsNotSentAgain()
    {
        var f = new Fixture { Override = _ => new TaskCompletionSource<HttpResponseMessage>().Task };
        Assert.Equal("unknown", (await f.Act("run", 1))!.Code);
        Assert.Single(f.Calls);
        f = new Fixture { Override = _ => throw new HttpRequestException("reset", new SocketException((int)SocketError.ConnectionReset)) };
        Assert.Equal("unknown", (await f.Act("run", 1))!.Code);
        f = new Fixture { Override = _ => throw new HttpRequestException("refused", new SocketException((int)SocketError.ConnectionRefused)) };
        Assert.Equal("offline", (await f.Act("run", 1))!.Code); // nothing was sent
        f = new Fixture { Override = _ => throw new TaskCanceledException("connect", new TimeoutException()) };
        Assert.Equal("offline", (await f.Act("run", 1))!.Code); // switched off: the connection timed out
    }

    [Fact]
    public async Task WhatACommandMadeOfTheWinderIsReadBeforeItsAnswer()
    {
        var f = new Fixture();
        Assert.Null(await f.Act("run", 2));
        Assert.Equal(["POST http://192.168.1.90/api/v1/motors/2/run", "GET http://192.168.1.90/api/v1/status"], f.Calls);
        Assert.Equal("connected", f.Desk.State);
    }

    [Fact]
    public async Task ASaveSendsOnlyWhatChangedAndItsAnswerIsShown()
    {
        var f = new Fixture { Override = _ => Task.FromResult(Json(Status("beef"))) };
        Assert.Null(await f.Save(Change(new WinderMotorChange(null, null, "rapido", null, null))));
        Assert.Equal(["POST http://192.168.1.90/api/v1/config revision=9f3c21ab&m1_speed=rapido"], f.Calls);
        Assert.Equal("beef", f.Desk.Report!.Revision);
        Assert.Equal("value", (await f.Save(Change()))!.Code);
        Assert.Single(f.Calls);
    }

    [Fact]
    public async Task WithoutControlNothingIsSent()
    {
        foreach (var f in new[] { new Fixture(control: false), new Fixture(enabled: false), new Fixture(page: false), new Fixture(winder: "Shelf") })
        {
            Assert.Equal(403, (await f.Act("stop"))!.Status);
            Assert.Equal(403, (await f.Save(Change(new WinderMotorChange(true, null, null, null, null))))!.Status);
            Assert.Empty(f.Calls);
        }
        var g = new Fixture();
        Assert.Equal(403, (await g.Act("stop", widget: "desk/other"))!.Status);
        Assert.Equal(403, (await g.Act("stop", id: "nope"))!.Status);
        Assert.Empty(g.Calls);
    }

    [Fact]
    public async Task ControlTakenAwayWhileACommandWaitsStopsIt()
    {
        var f = new Fixture();
        var first = new TaskCompletionSource<HttpResponseMessage>();
        f.Override = _ => first.Task;
        var running = f.Act("run", 1);
        var waiting = f.Act("run", 2);
        f.Write(control: false);
        first.SetResult(Json("""{"ok":true}"""));
        Assert.Null(await running);
        Assert.Equal(403, (await waiting)!.Status);
        Assert.Single(f.Sent);
    }

    [Theory]
    [InlineData("factory_reset", null)]
    [InlineData("run", 0)]
    [InlineData("run", 5)]
    [InlineData("sync", 1)]
    [InlineData("../../save", null)]
    public async Task BadActionsAndMotorsAreRefused(string action, int? motor)
    {
        var f = new Fixture();
        Assert.Equal(400, (await f.Act(action, motor))!.Status);
        Assert.Empty(f.Calls);
    }

    [Fact]
    public async Task TheFifthCommandInASecondIsRefused()
    {
        var f = new Fixture();
        var gate = new ValueRateGate(() => 1000);
        for (var i = 0; i < 4; i++) Assert.Null(await f.Act("home", gate: gate));
        Assert.Equal(429, (await f.Act("home", gate: gate))!.Status);
        Assert.Equal(4, f.Sent.Length);
    }

    [Fact]
    public async Task OnlyAShownWinderIsAskedAndOneRequestAtATime()
    {
        var hidden = new Fixture(page: false);
        await hidden.Monitor.PollOnce(default);
        Assert.Empty(hidden.Calls);

        var f = new Fixture(winder: "desk", log: true) { Override = null };
        await Task.WhenAll(f.Monitor.PollOnce(default), f.Act("run", 1), f.Act("run", 2), f.Monitor.PollOnce(default));
        Assert.Equal(1, f.Busiest);
        Assert.DoesNotContain(f.Calls, c => c.Contains("192.168.1.91"));
    }

    [Fact]
    public async Task ThePhoneGetsNoAddressOrKeyAndTheLogOnlyWhenAsked()
    {
        var f = new Fixture();
        await f.Monitor.PollOnce(default);
        Assert.Equal(("connected", null), (f.Desk.State, f.Desk.Log));
        Assert.DoesNotContain(f.Calls, c => c.Contains("/log"));
        var sent = JsonSerializer.Serialize(f.Monitor.Snapshot(null));
        Assert.DoesNotContain("192.168.1.9", sent);
        Assert.DoesNotContain(Key, sent);
        f = new Fixture(log: true);
        await f.Monitor.PollOnce(default);
        Assert.Equal(["M1 RUN D=750 T=3"], f.Desk.Log!);
    }

    [Theory]
    [InlineData(401, "{}", "key")]
    [InlineData(404, "Nao encontrado", "oldFirmware")]
    [InlineData(404, "<html>Not Found</html>", "notWinder")] // a printer or a router that got the winder's address
    [InlineData(500, "", "notWinder")]
    [InlineData(200, "<html>router</html>", "notWinder")]
    public async Task AFailedReadSaysWhatIsWrong(int status, string body, string kind)
    {
        var f = new Fixture { Override = _ => Task.FromResult(Json(body, status)) };
        await f.Monitor.PollOnce(default);
        Assert.Equal(("error", kind, null), (f.Desk.State, f.Desk.ErrorKind, f.Desk.Report));
        Assert.Equal(new WinderTestResult(false, kind), await f.Monitor.Test(new() { Host = "192.168.1.90", ApiKey = Key }, default));
    }

    [Fact]
    public async Task TestUsesTheSavedKeyAndRefusesAPublicAddress()
    {
        var f = new Fixture();
        Assert.True((await f.Monitor.Test(new() { Host = "192.168.1.90" }, default)).Ok); // the handler checks the key
        Assert.Equal(new WinderTestResult(false, "notLocal"), await f.Monitor.Test(new() { Host = "8.8.8.8" }, default));
    }

    [Fact]
    public void OnlyTheWidgetsPathsAreOpenToThePhone()
    {
        Assert.True(Lan.AllowedOverLan("/api/winder") && Lan.AllowedOverLan("/api/winder/action/desk") && Lan.AllowedOverLan("/api/winder/save/desk"));
        Assert.False(Lan.AllowedOverLan("/api/winder/test"));
    }
}
