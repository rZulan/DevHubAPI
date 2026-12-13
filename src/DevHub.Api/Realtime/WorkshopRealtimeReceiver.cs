using System.Text.Json;

namespace DevHub.Api.Realtime;

internal sealed class WorkshopRealtimeReceiver(WorkshopRealtimeDatabase database, SqlWorkshopLifetimeManager hub,
    IServiceScopeFactory scopes, WorkshopSubscriptions subscriptions, ILogger<WorkshopRealtimeReceiver> logger) : BackgroundService
{
    private long cursor;

    public override async Task StartAsync(CancellationToken cancellationToken)
    {
        // Clients connecting to a new instance fetch current state when they join.
        cursor = await database.Execute("SELECT COALESCE(MAX(Id), CONVERT(bigint, 0)) FROM dbo.WorkshopRealtimeEvents WITH (READCOMMITTEDLOCK);",
            _ => { }, async (command, ct) => (long)(await command.ExecuteScalarAsync(ct))!, cancellationToken);
        await base.StartAsync(cancellationToken);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var nextMaintenance = DateTimeOffset.UtcNow;
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(250));
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var events = await Read(cursor, stoppingToken);
                foreach (var item in events)
                {
                    cursor = item.Id; // Reconnect refreshes state. Do not replay a possibly delivered notification.
                    if (item.Origin == database.NodeId) continue;
                    try { await Deliver(item, stoppingToken); }
                    catch (Exception error) when (!stoppingToken.IsCancellationRequested)
                    {
                        logger.LogWarning(error, "Could not deliver workshop realtime event {EventId}", item.Id);
                    }
                }
                if (DateTimeOffset.UtcNow >= nextMaintenance)
                {
                    await using var scope = scopes.CreateAsyncScope();
                    var realtime = scope.ServiceProvider.GetRequiredService<WorkshopRealtime>();
                    foreach (var organization in subscriptions.Organizations())
                        await realtime.Revalidate(organization);
                    await database.Write("""
                        DELETE TOP (1000) FROM dbo.WorkshopRealtimeEvents
                        WHERE CreatedAtUtc < DATEADD(minute, -5, SYSUTCDATETIME());
                        """, _ => { }, stoppingToken);
                    nextMaintenance = DateTimeOffset.UtcNow.AddSeconds(30);
                }
                if (events.Count == 200) continue;
            }
            catch (Exception error) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogWarning(error, "Workshop realtime updates are temporarily unavailable");
                await Task.Delay(TimeSpan.FromSeconds(3), stoppingToken);
            }
            await timer.WaitForNextTickAsync(stoppingToken);
        }
    }

    private Task<List<WorkshopEvent>> Read(long cursor, CancellationToken ct) => database.Execute("""
        SELECT TOP (200) Id, Origin, Target, Method, Arguments, Excluded, IsUser
        FROM dbo.WorkshopRealtimeEvents WITH (READCOMMITTEDLOCK)
        WHERE Id > @cursor AND CreatedAtUtc >= DATEADD(minute, -5, SYSUTCDATETIME())
        ORDER BY Id;
        """, parameters =>
    {
        parameters.AddWithValue("@cursor", cursor);
    }, async (command, token) =>
    {
        await using var reader = await command.ExecuteReaderAsync(token);
        List<WorkshopEvent> events = [];
        while (await reader.ReadAsync(token))
            events.Add(new(reader.GetInt64(0), reader.GetGuid(1), reader.GetString(2), reader.GetString(3), reader.GetString(4), reader.GetString(5), reader.GetBoolean(6)));
        return events;
    }, ct);

    private async Task Deliver(WorkshopEvent item, CancellationToken ct)
    {
        if (item.Method == "OrganizationAccessRevoked")
        {
            // Unsubscribe after sending this notice, which contains only the revoked organization ID.
            await hub.Deliver(item, ct);
            using var args = JsonDocument.Parse(item.Arguments);
            if (Guid.TryParse(args.RootElement[0].GetString(), out var revokedOrganization))
            {
                await using var scope = scopes.CreateAsyncScope();
                await scope.ServiceProvider.GetRequiredService<WorkshopRealtime>().Revalidate(revokedOrganization);
            }
            return;
        }
        if (!item.IsUser && item.Method is "OrganizationMembersChanged" or "ProjectToolChanged" or "IdeasChanged" or "IdeasSelectionChanged")
        {
            var target = item.Target.Split(':');
            if (target.Length >= 2 && Guid.TryParse(target[1], out var organization) && subscriptions.HasSubscriptions(organization))
            {
                Guid? project = target.Length == 3 && Guid.TryParse(target[2], out var id) ? id : null;
                await using var scope = scopes.CreateAsyncScope();
                await scope.ServiceProvider.GetRequiredService<WorkshopRealtime>().Revalidate(organization, project);
            }
        }
        await hub.Deliver(item, ct);
    }
}
