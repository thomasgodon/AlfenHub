using AlfenHub.Application.Charging;
using AlfenHub.Application.Control;
using AlfenHub.Application.Health;
using AlfenHub.Application.Events;
using AlfenHub.Domain.Abstractions;
using AlfenHub.Domain.Charging;
using AlfenHub.Domain.Common;
using AlfenHub.Domain.ValueObjects;
using AlfenHub.Tests.TestData;
using Microsoft.Extensions.Options;
using Xunit;

namespace AlfenHub.Tests.Application;

/// <summary>
/// "Modbus connected" on the dashboard is the outcome of the most recent poll: the polling loop
/// reports every cycle, answered with a reading or not.
/// </summary>
public class ChargerConnectionStatusTests
{
    private readonly LogSink _log = new();
    private readonly ChargerControlBuffer _buffer = new();

    [Fact]
    public void BeforeTheFirstPoll_TheChargerIsNotConnected()
    {
        Assert.False(new ChargerConnectionStatus().IsConnected);
    }

    [Fact]
    public void TheStatus_IsTheLastReport()
    {
        var status = new ChargerConnectionStatus();

        status.Report(answered: true);
        Assert.True(status.IsConnected);

        status.Report(answered: false);
        Assert.False(status.IsConnected);

        status.Report(answered: true);
        Assert.True(status.IsConnected);
    }

    [Fact]
    public async Task ThePollingLoop_ReportsEveryPoll_AnsweredOrNot()
    {
        // Answers, falls silent, answers again.
        var gateway = new ScriptedGateway(read => read == 2 ? new IOException("no answer") : null);
        var status = new RecordingStatus(reportsToWaitFor: 3);

        await RunUntil(status, gateway, new NoDispatcher());

        Assert.Equal([true, false, true], status.Reports.Take(3));
    }

    [Fact]
    public async Task ASetpointThatCannotBeWritten_IsAPollWithoutAnAnswer()
    {
        _buffer.SetMaxCurrent(new SocketId(1), new ElectricCurrent(10f));
        var gateway = new ScriptedGateway(_ => null) { WriteFailure = new TimeoutException("no answer") };
        var status = new RecordingStatus(reportsToWaitFor: 2);

        await RunUntil(status, gateway, new NoDispatcher());

        Assert.Equal([false, false], status.Reports.Take(2));
        Assert.Equal(0, gateway.Reads);
    }

    [Fact]
    public async Task AFailureAfterTheReading_DoesNotMakeTheChargerDisconnected()
    {
        // The charger answered; what went wrong afterwards (a handler) is not the charger's connection.
        var gateway = new ScriptedGateway(_ => null);
        var status = new RecordingStatus(reportsToWaitFor: 3);

        await RunUntil(status, gateway, new FailingDispatcher());

        Assert.Equal([true, true, true], status.Reports.Take(3));
    }

    private async Task RunUntil(RecordingStatus status, IChargerGateway gateway, IDomainEventDispatcher dispatcher)
    {
        var limit = new MaxCurrentLimit(
            Options.Create(new ChargerControlOptions { MaxCurrent = 32 }), new ListLogger<MaxCurrentLimit>(_log));
        var service = new ChargerPollingService(
            gateway,
            _buffer,
            limit,
            new SetpointTakeover(_buffer, limit, new ListLogger<SetpointTakeover>(_log)),
            dispatcher,
            status,
            new HubHeartbeat(TimeProvider.System),
            Options.Create(new ChargerPollingOptions { PollInterval = TimeSpan.FromMilliseconds(1) }),
            new ListLogger<ChargerPollingService>(_log));

        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var loop = service.RunAsync(stop.Token);
        await status.Reported.Task.WaitAsync(stop.Token);
        await stop.CancelAsync();
        await Task.WhenAny(loop);
    }

    /// <summary>Answers every read with a reading, unless the script gives a failure for that read (counted from 1).</summary>
    private sealed class ScriptedGateway(Func<int, Exception?> failureOfRead) : IChargerGateway
    {
        private int _reads;

        public Exception? WriteFailure { get; init; }

        public int Reads => Volatile.Read(ref _reads);

        public Task<Charger> GetAsync(CancellationToken cancellationToken)
            => failureOfRead(Interlocked.Increment(ref _reads)) is { } failure
                ? Task.FromException<Charger>(failure)
                : Task.FromResult(ChargerFactory.CreateSingleSocket());

        public Task WriteMaxCurrentAsync(SocketId socketId, ElectricCurrent maxCurrent, CancellationToken cancellationToken)
            => WriteFailure is null ? Task.CompletedTask : Task.FromException(WriteFailure);
    }

    private sealed class RecordingStatus(int reportsToWaitFor) : IChargerConnectionStatus
    {
        private readonly List<bool> _reports = [];

        public TaskCompletionSource Reported { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public IReadOnlyList<bool> Reports
        {
            get { lock (_reports) return [.. _reports]; }
        }

        public bool IsConnected
        {
            get { lock (_reports) return _reports.Count > 0 && _reports[^1]; }
        }

        public void Report(bool answered)
        {
            lock (_reports)
            {
                _reports.Add(answered);
                if (_reports.Count == reportsToWaitFor)
                {
                    Reported.TrySetResult();
                }
            }
        }
    }

    private sealed class NoDispatcher : IDomainEventDispatcher
    {
        public Task DispatchAsync(IReadOnlyCollection<IDomainEvent> domainEvents, CancellationToken cancellationToken)
            => Task.CompletedTask;
    }

    private sealed class FailingDispatcher : IDomainEventDispatcher
    {
        public Task DispatchAsync(IReadOnlyCollection<IDomainEvent> domainEvents, CancellationToken cancellationToken)
            => Task.FromException(new InvalidOperationException("a handler failed"));
    }
}
