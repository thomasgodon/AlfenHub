using AlfenHub.Application.Charging;
using AlfenHub.Application.Control;
using AlfenHub.Application.Health;
using AlfenHub.Application.Events;
using AlfenHub.Domain.Abstractions;
using AlfenHub.Domain.Charging;
using AlfenHub.Domain.Common;
using AlfenHub.Domain.ValueObjects;
using AlfenHub.Tests.TestData;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Xunit;

namespace AlfenHub.Tests.Application;

/// <summary>
/// After a restart the hub takes over the setpoint the charger still holds, so a paused car does
/// not start charging at the safe current once the setpoint's valid time has run out.
/// </summary>
public class SetpointTakeoverTests
{
    private readonly LogSink _log = new();
    private readonly ChargerControlBuffer _buffer = new();

    private MaxCurrentLimit Limit(double? option = null)
        => new(Options.Create(new ChargerControlOptions { MaxCurrent = option }), new ListLogger<MaxCurrentLimit>(_log));

    private SetpointTakeover Takeover(MaxCurrentLimit? limit = null)
        => new(_buffer, limit ?? Limit(option: 32), new ListLogger<SetpointTakeover>(_log));

    /// <summary>A station whose sockets hold the given setpoints (amperes, remaining valid seconds).</summary>
    private static Charger Station(params (float? Amperes, int ValidSeconds)[] setpoints)
    {
        var template = ChargerFactory.CreateSingleSocket().Sockets.Single();
        var sockets = setpoints.Select((setpoint, index) => new Socket(
            new SocketId(index + 1),
            template.EnergyMeasurements,
            template.Status with
            {
                SlaveMaxCurrent = new MaxCurrentSetpoint(
                    setpoint.Amperes is { } amperes ? new ElectricCurrent(amperes) : null,
                    TimeSpan.FromSeconds(setpoint.ValidSeconds))
            })).ToList();

        return Charger.FromSnapshot(new ElectricCurrent(32f), new Temperature(20f), 0, (ushort)sockets.Count, sockets);
    }

    [Theory]
    [InlineData(0f)]
    [InlineData(6f)]
    [InlineData(16.5f)]
    [InlineData(32f)]
    public void AValidSetpointAtTheCharger_IsTakenOver(float amperes)
    {
        Takeover().Observe(Station((amperes, 43)));

        var pending = Assert.Single(_buffer.GetPending());
        Assert.Equal(1, pending.SocketId.Value);
        Assert.Equal(amperes, pending.MaxCurrent.Amperes);
        Assert.Contains(_log.At(LogLevel.Information), entry => entry.Message.Contains("took over"));
    }

    [Fact]
    public void AnExpiredSetpoint_IsNotTakenOver()
    {
        // The charger is already on its safe current: that register value is not a decision any more.
        Takeover().Observe(Station((0f, 0)));

        Assert.Empty(_buffer.GetPending());
    }

    [Fact]
    public void AnUnknownSetpoint_IsNotTakenOver()
    {
        Takeover().Observe(Station((null, 60)));

        Assert.Empty(_buffer.GetPending());
    }

    [Fact]
    public void ASocketWhoseRegistersAreUnavailable_IsNotTakenOver()
    {
        var charger = Charger.FromSnapshot(
            new ElectricCurrent(32f), new Temperature(20f), 0, 1, [ChargerFactory.UnknownSocket(new SocketId(1))]);

        Takeover().Observe(charger);

        Assert.Empty(_buffer.GetPending());
    }

    [Fact]
    public void OnlyTheFirstReadingCounts()
    {
        var takeover = Takeover();
        takeover.Observe(Station((0f, 0)));

        // Somebody else wrote a setpoint to the charger later: not the hub's to keep alive.
        takeover.Observe(Station((10f, 60)));

        Assert.Empty(_buffer.GetPending());
    }

    [Fact]
    public void ASetpointAnOutputHasSet_IsNotReplaced()
    {
        // A KNX write or an MQTT command that arrived before the first reading.
        _buffer.SetMaxCurrent(new SocketId(1), new ElectricCurrent(8f));

        Takeover().Observe(Station((16f, 60)));

        Assert.Equal(8f, Assert.Single(_buffer.GetPending()).MaxCurrent.Amperes);
    }

    [Fact]
    public void ATakenOverSetpoint_IsReplacedByTheNextCommand()
    {
        Takeover().Observe(Station((0f, 60)));

        _buffer.SetMaxCurrent(new SocketId(1), new ElectricCurrent(16f));

        Assert.Equal(16f, Assert.Single(_buffer.GetPending()).MaxCurrent.Amperes);
    }

    [Theory]
    [InlineData(-1f)]
    [InlineData(40f)]
    public void ASetpointOutsideTheLimits_IsNotTakenOver_WithAWarning(float amperes)
    {
        Takeover(Limit(option: 32)).Observe(Station((amperes, 60)));

        Assert.Empty(_buffer.GetPending());
        Assert.Single(_log.At(LogLevel.Warning));
    }

    [Fact]
    public void WithoutALimit_AValidSetpointIsStillTakenOver()
    {
        Takeover(Limit()).Observe(Station((40f, 60)));

        Assert.Equal(40f, Assert.Single(_buffer.GetPending()).MaxCurrent.Amperes);
    }

    [Fact]
    public void EverySocket_IsTakenOverOnItsOwn()
    {
        Takeover().Observe(Station((0f, 60), (10f, 0), (16f, 30)));

        var pending = _buffer.GetPending().OrderBy(setpoint => setpoint.SocketId.Value).ToList();
        Assert.Equal([1, 3], pending.Select(setpoint => setpoint.SocketId.Value));
        Assert.Equal([0f, 16f], pending.Select(setpoint => setpoint.MaxCurrent.Amperes));
    }

    // --- the polling loop: the taken-over setpoint is written on the next cycle ---

    [Fact]
    public async Task ThePollingLoop_WritesTheTakenOverSetpoint_FromItsSecondCycle()
    {
        var gateway = new RecordingGateway(Station((0f, 43)));
        var limit = Limit();
        var service = new ChargerPollingService(
            gateway,
            _buffer,
            limit,
            new SetpointTakeover(_buffer, limit, new ListLogger<SetpointTakeover>(_log)),
            new NoDispatcher(),
            new ChargerConnectionStatus(),
            new HubHeartbeat(TimeProvider.System),
            Options.Create(new ChargerPollingOptions { PollInterval = TimeSpan.FromMilliseconds(1) }),
            new ListLogger<ChargerPollingService>(_log));

        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var loop = service.RunAsync(stop.Token);
        await gateway.FirstWrite.Task.WaitAsync(stop.Token);
        await stop.CancelAsync();
        await Task.WhenAny(loop);

        var (socketId, amperes, readsBefore) = await gateway.FirstWrite.Task;
        Assert.Equal(1, socketId);
        Assert.Equal(0f, amperes);
        // Nothing to write on the first cycle: the setpoint is known only after the first reading.
        Assert.Equal(1, readsBefore);
    }

    [Fact]
    public async Task ThePollingLoop_WritesNothing_WhenTheChargerHoldsNoValidSetpoint()
    {
        var gateway = new RecordingGateway(Station((0f, 0)));
        var limit = Limit();
        var service = new ChargerPollingService(
            gateway,
            _buffer,
            limit,
            new SetpointTakeover(_buffer, limit, new ListLogger<SetpointTakeover>(_log)),
            new NoDispatcher(),
            new ChargerConnectionStatus(),
            new HubHeartbeat(TimeProvider.System),
            Options.Create(new ChargerPollingOptions { PollInterval = TimeSpan.FromMilliseconds(1) }),
            new ListLogger<ChargerPollingService>(_log));

        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var loop = service.RunAsync(stop.Token);
        await gateway.FifthRead.Task.WaitAsync(stop.Token);
        await stop.CancelAsync();
        await Task.WhenAny(loop);

        Assert.False(gateway.FirstWrite.Task.IsCompleted);
    }

    private sealed class RecordingGateway(Charger charger) : IChargerGateway
    {
        private int _reads;

        public TaskCompletionSource<(int SocketId, float Amperes, int ReadsBefore)> FirstWrite { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource FifthRead { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<Charger> GetAsync(CancellationToken cancellationToken)
        {
            if (Interlocked.Increment(ref _reads) == 5)
            {
                FifthRead.TrySetResult();
            }

            return Task.FromResult(charger);
        }

        public Task WriteMaxCurrentAsync(SocketId socketId, ElectricCurrent maxCurrent, CancellationToken cancellationToken)
        {
            FirstWrite.TrySetResult((socketId.Value, maxCurrent.Amperes, Volatile.Read(ref _reads)));
            return Task.CompletedTask;
        }
    }

    private sealed class NoDispatcher : IDomainEventDispatcher
    {
        public Task DispatchAsync(IReadOnlyCollection<IDomainEvent> domainEvents, CancellationToken cancellationToken)
            => Task.CompletedTask;
    }
}
