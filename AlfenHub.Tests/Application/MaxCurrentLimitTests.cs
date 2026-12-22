using AlfenHub.Application.Charging.Commands;
using AlfenHub.Application.Control;
using AlfenHub.Domain.Charging;
using AlfenHub.Domain.ValueObjects;
using AlfenHub.Tests.TestData;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Xunit;

namespace AlfenHub.Tests.Application;

public class MaxCurrentLimitTests
{
    private readonly LogSink _log = new();

    private MaxCurrentLimit Limit(double? option = null)
        => new(Options.Create(new ChargerControlOptions { MaxCurrent = option }), new ListLogger<MaxCurrentLimit>(_log));

    private static Charger Station(float? maxCurrent)
        => Charger.FromSnapshot(
            maxCurrent is { } amperes ? new ElectricCurrent(amperes) : null, new Temperature(20f), 0, 1, []);

    [Fact]
    public void TheOptionWins_AlsoBeforeTheFirstReading()
    {
        var limit = Limit(option: 16);

        Assert.Equal(16, limit.Amperes);

        limit.Observe(Station(32f));
        Assert.Equal(16, limit.Amperes);
    }

    [Fact]
    public void WithoutTheOption_ItIsUnknownUntilTheFirstReading_ThenTheStationsMaximum()
    {
        var limit = Limit();
        Assert.Null(limit.Amperes);

        limit.Observe(Station(32f));

        Assert.Equal(32, limit.Amperes);
    }

    [Fact]
    public void TheStationsValue_IsKeptUntilTheHubRestarts()
    {
        var limit = Limit();
        limit.Observe(Station(16f));

        // Register 1100 moves at run time: the limit does not follow.
        limit.Observe(Station(10f));
        limit.Observe(Station(32f));
        limit.Observe(Station(null));

        Assert.Equal(16, limit.Amperes);
    }

    [Fact]
    public void TheStationsValue_CarriesNoFloatNoise()
    {
        var limit = Limit();

        limit.Observe(Station(16.1f));

        Assert.Equal(16.1, limit.Amperes);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(0f)]
    [InlineData(-1f)]
    public void WhenNeitherGivesAUsableValue_ThereIsNoLimit_AndOneWarningNamesTheOption(float? stationMaxCurrent)
    {
        var limit = Limit();

        for (var poll = 0; poll < 5; poll++)
        {
            limit.Observe(Station(stationMaxCurrent));
        }

        Assert.Null(limit.Amperes);
        var warning = Assert.Single(_log.At(LogLevel.Warning));
        Assert.Contains("AlfenModbusOptions__MaxCurrent", warning.Message);
    }

    [Fact]
    public void AStationThatReportsItsMaximumLater_StillGivesTheLimit()
    {
        var limit = Limit();
        limit.Observe(Station(null));

        limit.Observe(Station(32f));

        Assert.Equal(32, limit.Amperes);
    }

    [Theory]
    [InlineData(0d)]
    [InlineData(-16d)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void AnUnusableOption_IsReported_AndTheStationsValueIsUsed(double option)
    {
        var limit = Limit(option);

        Assert.Null(limit.Amperes);
        Assert.Contains(_log.At(LogLevel.Warning), entry => entry.Message.Contains("AlfenModbusOptions:MaxCurrent"));

        limit.Observe(Station(32f));
        Assert.Equal(32, limit.Amperes);
    }

    // --- the handler: the same limit for every output, so for a KNX write too ---

    private (SetSocketMaxCurrentCommandHandler Handler, ChargerControlBuffer Buffer) Handler(MaxCurrentLimit limit)
    {
        var buffer = new ChargerControlBuffer();
        return (new SetSocketMaxCurrentCommandHandler(
            buffer, limit, new ListLogger<SetSocketMaxCurrentCommandHandler>(_log)), buffer);
    }

    private static SetSocketMaxCurrentCommand Command(float amperes, int socket = 1)
        => new(new SocketId(socket), new ElectricCurrent(amperes));

    [Fact]
    public async Task Handler_AboveTheLimit_NothingIsStored()
    {
        var (handler, buffer) = Handler(Limit(option: 16));

        await handler.Handle(Command(16.5f), CancellationToken.None);
        await handler.Handle(Command(32f), CancellationToken.None);

        Assert.Empty(buffer.GetPending());
        Assert.Equal(2, _log.At(LogLevel.Warning).Count);
    }

    [Fact]
    public async Task Handler_AnEarlierSetpoint_StaysWhenALaterOneIsRejected()
    {
        var (handler, buffer) = Handler(Limit(option: 16));

        await handler.Handle(Command(10f), CancellationToken.None);
        await handler.Handle(Command(20f), CancellationToken.None);

        var pending = Assert.Single(buffer.GetPending());
        Assert.Equal(10f, pending.MaxCurrent.Amperes);
    }

    [Theory]
    [InlineData(16f)]
    [InlineData(6.5f)]
    [InlineData(0f)]
    public async Task Handler_UpToAndIncludingTheLimit_IsStored(float amperes)
    {
        var (handler, buffer) = Handler(Limit(option: 16));

        await handler.Handle(Command(amperes), CancellationToken.None);

        var pending = Assert.Single(buffer.GetPending());
        Assert.Equal(amperes, pending.MaxCurrent.Amperes);
        Assert.Equal(1, pending.SocketId.Value);
    }

    [Fact]
    public async Task Handler_AFractionalLimit_AcceptsTheLimitItself()
    {
        // (double)16.1f is slightly above 16.1: the comparison must not reject the limit itself.
        var (handler, buffer) = Handler(Limit(option: 16.1));

        await handler.Handle(Command(16.1f), CancellationToken.None);

        Assert.Single(buffer.GetPending());
    }

    [Fact]
    public async Task Handler_TheStationsMaximum_IsTheLimitWhenNoOptionIsSet()
    {
        var limit = Limit();
        limit.Observe(Station(16f));
        var (handler, buffer) = Handler(limit);

        await handler.Handle(Command(20f), CancellationToken.None);
        Assert.Empty(buffer.GetPending());

        await handler.Handle(Command(16f), CancellationToken.None);
        Assert.Single(buffer.GetPending());
    }

    [Fact]
    public async Task Handler_WhileTheLimitIsUnknown_AWriteIsAcceptedAsBefore()
    {
        // Before the first reading, with no option: a KNX write must still work.
        var (handler, buffer) = Handler(Limit());

        await handler.Handle(Command(40f), CancellationToken.None);

        Assert.Equal(40f, Assert.Single(buffer.GetPending()).MaxCurrent.Amperes);
    }

    [Fact]
    public async Task Handler_ANegativeSetpoint_IsStillIgnored()
    {
        var (handler, buffer) = Handler(Limit(option: 16));

        await handler.Handle(Command(-1f), CancellationToken.None);

        Assert.Empty(buffer.GetPending());
    }

    [Fact]
    public async Task Handler_EverySocketHasItsOwnSetpoint_UnderTheSameLimit()
    {
        var (handler, buffer) = Handler(Limit(option: 16));

        await handler.Handle(Command(10f, socket: 1), CancellationToken.None);
        await handler.Handle(Command(8f, socket: 2), CancellationToken.None);
        await handler.Handle(Command(20f, socket: 2), CancellationToken.None);

        var pending = buffer.GetPending().OrderBy(setpoint => setpoint.SocketId.Value).ToList();
        Assert.Equal([10f, 8f], pending.Select(setpoint => setpoint.MaxCurrent.Amperes));
    }
}
