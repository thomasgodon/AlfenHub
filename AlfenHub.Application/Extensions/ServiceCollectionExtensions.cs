using AlfenHub.Application.Charging;
using AlfenHub.Application.Control;
using AlfenHub.Application.Dashboard;
using AlfenHub.Application.Events;
using AlfenHub.Application.Health;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace AlfenHub.Application.Extensions;

public static class ServiceCollectionExtensions
{
    /// <summary>
    /// Registers the application layer: MediatR (commands, queries, notifications discovered in this
    /// assembly), the domain-event dispatcher, the charger control buffer, the max-current limit, the
    /// polling service with its connection status and the dashboard snapshot broadcaster. (<c>DashboardOptions</c>,
    /// <c>ChargerPollingOptions</c> and <c>ChargerControlOptions</c> are bound by the host in Program.cs.)
    /// </summary>
    public static IServiceCollection AddApplication(this IServiceCollection serviceCollection)
    {
        serviceCollection.AddMediatR(configuration =>
            configuration.RegisterServicesFromAssembly(typeof(ServiceCollectionExtensions).Assembly));

        serviceCollection.AddSingleton<IChargerControlBuffer, ChargerControlBuffer>();
        serviceCollection.AddSingleton<IMaxCurrentLimit, MaxCurrentLimit>();
        serviceCollection.AddSingleton<ISetpointTakeover, SetpointTakeover>();
        serviceCollection.AddSingleton<IDomainEventDispatcher, MediatRDomainEventDispatcher>();
        serviceCollection.AddSingleton<IChargerConnectionStatus, ChargerConnectionStatus>();
        serviceCollection.TryAddSingleton(TimeProvider.System);
        serviceCollection.AddSingleton<HubHeartbeat>();
        serviceCollection.AddSingleton<ChargerPollingService>();
        serviceCollection.AddSingleton<IChargerSnapshotBroadcaster, ChargerSnapshotBroadcaster>();

        return serviceCollection;
    }
}
