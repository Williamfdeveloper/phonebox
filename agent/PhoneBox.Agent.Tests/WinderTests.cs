using System.Text.Json;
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
        var c = new AgentConfig { Winder = new() { Enabled = true, Devices = [new() { Name = "Desk", Host = "192.168.1.90" }] } };
        Assert.DoesNotContain("192.168.1.90", JsonSerializer.Serialize(c.ToPublic()));
    }
}
