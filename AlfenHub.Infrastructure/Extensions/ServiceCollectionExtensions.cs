using AlfenHub.Application.Abstractions;
using AlfenHub.Domain.Abstractions;
using AlfenHub.Infrastructure.Alfen;
using AlfenHub.Infrastructure.Knx;
using AlfenHub.Infrastructure.Mqtt;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace AlfenHub.Infrastructure.Extensions;

public static class ServiceCollectionExtensions
{
    /// <summary>
    /// Registers the infrastructure adapters: the Alfen Modbus charger gateway and the outputs
    /// (every <see cref="IChargerOutput"/> registered here is fed side by side), plus their options.
    /// </summary>
    public static IServiceCollection AddInfrastructure(this IServiceCollection serviceCollection, IConfiguration configuration)
    {
        serviceCollection.Configure<AlfenModbusOptions>(configuration.GetSection(nameof(AlfenModbusOptions)));
        serviceCollection.AddSingleton<IChargerGateway, AlfenModbusGateway>();

        serviceCollection.Configure<KnxOptions>(configuration.GetSection(nameof(KnxOptions)));
        serviceCollection.AddSingleton<IChargerOutput, KnxBuildingBus>();

        serviceCollection.AddMqttOutput(configuration);

        return serviceCollection;
    }

    /// <summary>
    /// The MQTT output: the port implementation the polling loop hands snapshots to, and the
    /// background service that does all the network work. Registered always. MQTT is on by default
    /// (<c>MqttOptions.Enabled</c>), but does nothing until <c>MqttOptions.Host</c> is set; the
    /// section may be absent.
    /// </summary>
    private static void AddMqttOutput(this IServiceCollection serviceCollection, IConfiguration configuration)
    {
        serviceCollection.Configure<MqttOptions>(configuration.GetSection(nameof(MqttOptions)));
        serviceCollection.TryAddSingleton(TimeProvider.System);
        serviceCollection.AddSingleton(HubInfo.Current);

        serviceCollection.AddSingleton<IMqttConnection, MqttNetConnection>();
        serviceCollection.AddSingleton<MqttOutput>();
        serviceCollection.AddSingleton<IChargerOutput>(provider => provider.GetRequiredService<MqttOutput>());

        // One session per broker connection: the service asks for a fresh one after every connect.
        serviceCollection.AddSingleton<Func<MqttSession>>(provider =>
            () => ActivatorUtilities.CreateInstance<MqttSession>(provider));
        serviceCollection.AddHostedService<MqttPublisherService>();
    }
}
