using AlfenHub.Application.Abstractions;
using AlfenHub.Domain.Charging;

namespace AlfenHub.Tests.TestData;

/// <summary>A hand-written <see cref="IChargerOutput"/> that records what it was handed.</summary>
internal sealed class FakeChargerOutput : IChargerOutput
{
    public string Name { get; init; } = "Fake";
    public bool IsEnabled { get; init; } = true;
    public bool IsConnected { get; init; }

    /// <summary>Follows <see cref="IsEnabled"/> unless a test sets it: switched on without what it needs.</summary>
    public bool? SwitchedOn { get; init; }
    public bool IsSwitchedOn => SwitchedOn ?? IsEnabled;

    /// <summary>When set, <see cref="PublishAsync"/> throws it after recording the call.</summary>
    public Exception? Failure { get; init; }

    public List<Charger> Published { get; } = [];

    public Task PublishAsync(Charger charger, CancellationToken cancellationToken)
    {
        Published.Add(charger);
        return Failure is null ? Task.CompletedTask : Task.FromException(Failure);
    }
}
