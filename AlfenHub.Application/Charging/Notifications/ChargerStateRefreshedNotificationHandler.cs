using AlfenHub.Application.Abstractions;
using MediatR;
using Microsoft.Extensions.Logging;

namespace AlfenHub.Application.Charging.Notifications;

/// <summary>
/// Hands a refreshed charger snapshot to every enabled output. Each output is called in its own
/// try/catch, so one failing output never stops another, nor the handlers that run after this one
/// (the dashboard).
/// </summary>
internal sealed class ChargerStateRefreshedNotificationHandler
    : INotificationHandler<ChargerStateRefreshedNotification>
{
    private readonly IEnumerable<IChargerOutput> _outputs;
    private readonly ILogger<ChargerStateRefreshedNotificationHandler> _logger;

    public ChargerStateRefreshedNotificationHandler(
        IEnumerable<IChargerOutput> outputs,
        ILogger<ChargerStateRefreshedNotificationHandler> logger)
    {
        _outputs = outputs;
        _logger = logger;
    }

    public async Task Handle(ChargerStateRefreshedNotification notification, CancellationToken cancellationToken)
    {
        foreach (var output in _outputs)
        {
            if (!output.IsEnabled)
            {
                continue;
            }

            try
            {
                await output.PublishAsync(notification.Charger, cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception e)
            {
                _logger.LogError(e, "Output {Output} failed: {Message}", output.Name, e.Message);
            }
        }
    }
}
