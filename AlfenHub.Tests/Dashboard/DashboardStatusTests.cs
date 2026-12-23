using AlfenHub.Application.Charging;
using AlfenHub.Application.Dashboard;
using AlfenHub.Tests.TestData;
using Xunit;

namespace AlfenHub.Tests.Dashboard;

/// <summary>
/// What <c>GET /api/status</c> answers: the charger ("Modbus") and every output that is switched
/// on. The page draws one pill for each: normal when connected, greyed when not.
/// </summary>
public class DashboardStatusTests
{
    private static ChargerConnectionStatus Charger(bool connected)
    {
        var status = new ChargerConnectionStatus();
        status.Report(connected);
        return status;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TheSource_IsModbus_ConnectedWhenTheLastPollWasAnswered(bool answered)
    {
        var status = DashboardStatus.From(Charger(answered), []);

        Assert.Equal(new SourceStatusDto("Modbus", answered), status.Source);
    }

    [Fact]
    public void BeforeTheFirstPoll_TheSourceIsNotConnected()
    {
        Assert.False(DashboardStatus.From(new ChargerConnectionStatus(), []).Source.Connected);
    }

    [Theory]
    [InlineData(false, false)] // switched on, nothing to connect to: "not configured"
    [InlineData(true, false)]  // running, no connection yet: "connecting…"
    [InlineData(true, true)]   // "connected"
    public void AnOutputThatIsSwitchedOn_IsShownInEachOfItsStates(bool runs, bool connected)
    {
        var output = new FakeChargerOutput
        {
            Name = "MQTT", SwitchedOn = true, IsEnabled = runs, IsConnected = connected
        };

        var status = DashboardStatus.From(Charger(true), [output]);

        Assert.Equal([new OutputStatusDto("MQTT", Configured: runs, Connected: connected)], status.Outputs);
    }

    [Fact]
    public void AnOutputThatDoesNotRun_IsNeverConnected()
    {
        // Whatever its transport claims: without what it needs it is "not configured".
        var output = new FakeChargerOutput { Name = "MQTT", SwitchedOn = true, IsEnabled = false, IsConnected = true };

        Assert.Equal(
            [new OutputStatusDto("MQTT", Configured: false, Connected: false)],
            DashboardStatus.From(Charger(true), [output]).Outputs);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)] // not even when it claims to be connected
    public void AnOutputThatIsSwitchedOff_IsLeftOut(bool isConnected)
    {
        var output = new FakeChargerOutput { Name = "KNX", IsEnabled = false, IsConnected = isConnected };

        Assert.Empty(DashboardStatus.From(Charger(true), [output]).Outputs);
    }

    [Fact]
    public void TheOutputs_KeepTheRegistrationOrder()
    {
        var status = DashboardStatus.From(Charger(true),
        [
            new FakeChargerOutput { Name = "KNX", IsEnabled = true },
            new FakeChargerOutput { Name = "Other", IsEnabled = false },
            new FakeChargerOutput { Name = "MQTT", IsEnabled = true, IsConnected = true }
        ]);

        Assert.Equal(
            [new OutputStatusDto("KNX", true, false), new OutputStatusDto("MQTT", true, true)],
            status.Outputs);
    }

    [Fact]
    public void TheJson_IsWhatThePageReads()
    {
        var status = DashboardStatus.From(Charger(true),
        [
            new FakeChargerOutput { Name = "KNX", IsEnabled = true },
            new FakeChargerOutput { Name = "Off", IsEnabled = false },
            new FakeChargerOutput { Name = "MQTT", SwitchedOn = true, IsEnabled = false }
        ]);

        // camelCase, one line, the source first; nothing but names and yes/no answers.
        Assert.Equal(
            "{\"source\":{\"name\":\"Modbus\",\"connected\":true}," +
            "\"outputs\":[{\"name\":\"KNX\",\"configured\":true,\"connected\":false}," +
            "{\"name\":\"MQTT\",\"configured\":false,\"connected\":false}]}",
            status.ToJson());
    }

    [Fact]
    public void TheJson_WithNoOutputSwitchedOn_HasAnEmptyList()
    {
        Assert.Equal(
            "{\"source\":{\"name\":\"Modbus\",\"connected\":false},\"outputs\":[]}",
            DashboardStatus.From(new ChargerConnectionStatus(), []).ToJson());
    }
}
