using AlfenHub.Application.Abstractions;
using AlfenHub.Application.Charging;
using AlfenHub.Application.Dashboard;
using System.Text;

namespace AlfenHub.Dashboard;

public static class DashboardEndpoints
{
    /// <summary>
    /// Serves the single-page dashboard (wwwroot/index.html), a Server-Sent Events stream that
    /// pushes the latest <see cref="DashboardSnapshot"/> JSON to connected browsers on every refresh,
    /// and <c>GET /api/status</c>: the <see cref="DashboardStatus"/> (what the hub is connected to).
    /// </summary>
    public static WebApplication MapDashboard(this WebApplication app)
    {
        // Static page: "/" -> wwwroot/index.html.
        app.UseDefaultFiles();
        app.UseStaticFiles();

        app.MapGet("/events", async (HttpContext context, IChargerSnapshotBroadcaster broadcaster, CancellationToken cancellationToken) =>
        {
            context.Response.Headers.ContentType = "text/event-stream";
            context.Response.Headers.CacheControl = "no-cache";
            context.Response.Headers.Connection = "keep-alive";

            // Flush headers + an SSE comment immediately so the connection opens (and the browser's
            // EventSource fires `onopen`) even before the first snapshot has been published.
            await context.Response.WriteAsync(": connected\n\n", cancellationToken);
            await context.Response.Body.FlushAsync(cancellationToken);

            var (reader, subscription) = broadcaster.Subscribe();
            using (subscription)
            {
                // Send the most recent snapshot immediately so a fresh connection isn't blank.
                if (broadcaster.Latest is { } latest)
                    await WriteEventAsync(context, latest, cancellationToken);

                try
                {
                    await foreach (var json in reader.ReadAllAsync(cancellationToken))
                        await WriteEventAsync(context, json, cancellationToken);
                }
                catch (OperationCanceledException)
                {
                    // Client disconnected — normal SSE teardown.
                }
            }
        });

        // What the hub is connected to right now: the charger and every output that is switched on.
        // Apart from the readings on purpose: while the charger gives no reading, /events is silent,
        // and that is exactly when the page must be able to say so. The page asks every few seconds.
        app.MapGet("/api/status", (HttpContext context, IChargerConnectionStatus source, IEnumerable<IChargerOutput> outputs) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            return Results.Text(DashboardStatus.From(source, outputs).ToJson(), "application/json", Encoding.UTF8);
        });

        return app;
    }

    private static async Task WriteEventAsync(HttpContext context, string json, CancellationToken cancellationToken)
    {
        // Snapshot JSON is single-line (no indentation), so a single data: frame is safe.
        var frame = Encoding.UTF8.GetBytes($"data: {json}\n\n");
        await context.Response.Body.WriteAsync(frame, cancellationToken);
        await context.Response.Body.FlushAsync(cancellationToken);
    }
}
