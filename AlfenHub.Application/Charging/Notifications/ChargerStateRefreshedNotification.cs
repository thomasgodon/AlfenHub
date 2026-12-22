using AlfenHub.Domain.Charging;
using MediatR;

namespace AlfenHub.Application.Charging.Notifications;

/// <summary>
/// Application-level notification carrying a fresh charger snapshot. Bridges the domain event
/// <c>ChargerStateRefreshed</c> onto MediatR so handlers (the outputs, the dashboard) can react.
/// </summary>
public sealed record ChargerStateRefreshedNotification(Charger Charger) : INotification;
