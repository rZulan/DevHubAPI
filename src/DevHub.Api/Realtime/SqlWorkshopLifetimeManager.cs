using System.Text.Json;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Data.SqlClient;

namespace DevHub.Api.Realtime;

internal sealed record WorkshopEvent(long Id, Guid Origin, string Target, string Method, string Arguments, string Excluded, bool IsUser);

internal sealed class SqlWorkshopLifetimeManager(WorkshopRealtimeDatabase database,
    ILogger<SqlWorkshopLifetimeManager> logger, ILogger<DefaultHubLifetimeManager<WorkshopHub>> localLogger)
    : DefaultHubLifetimeManager<WorkshopHub>(localLogger)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public override async Task SendGroupAsync(string groupName, string methodName, object?[] args, CancellationToken cancellationToken = default)
    {
        await Publish(groupName, methodName, args, [], false, cancellationToken);
        await base.SendGroupAsync(groupName, methodName, args, cancellationToken);
    }

    public override async Task SendGroupExceptAsync(string groupName, string methodName, object?[] args,
        IReadOnlyList<string> excludedConnectionIds, CancellationToken cancellationToken = default)
    {
        await Publish(groupName, methodName, args, excludedConnectionIds, false, cancellationToken);
        await base.SendGroupExceptAsync(groupName, methodName, args, excludedConnectionIds, cancellationToken);
    }

    public override async Task SendUserAsync(string userId, string methodName, object?[] args, CancellationToken cancellationToken = default)
    {
        await Publish(userId, methodName, args, [], true, cancellationToken);
        await base.SendUserAsync(userId, methodName, args, cancellationToken);
    }

    private async Task Publish(string target, string method, object?[] args, IReadOnlyList<string> excluded, bool isUser, CancellationToken ct)
    {
        try
        {
            // Serialize writes so the reader cannot pass an allocated but uncommitted identity.
            await database.Write("""
                INSERT dbo.WorkshopRealtimeEvents WITH (TABLOCKX) (Origin, Target, Method, Arguments, Excluded, IsUser)
                VALUES (@origin, @target, @method, @arguments, @excluded, @isUser);
                """, parameters =>
            {
                parameters.AddWithValue("@origin", database.NodeId);
                parameters.AddWithValue("@target", target);
                parameters.AddWithValue("@method", method);
                parameters.AddWithValue("@arguments", JsonSerializer.Serialize(args, Json));
                parameters.AddWithValue("@excluded", JsonSerializer.Serialize(excluded));
                parameters.AddWithValue("@isUser", isUser);
            }, ct);
        }
        catch (SqlException error) when (!ct.IsCancellationRequested)
        {
            // A failed notification must not turn a committed edit into a failed save.
            logger.LogWarning(error, "Could not send workshop realtime event {Method} to other instances", method);
        }
    }

    internal Task Deliver(WorkshopEvent item, CancellationToken ct)
    {
        var arguments = JsonSerializer.Deserialize<object?[]>(item.Arguments, Json)!;
        if (item.IsUser) return base.SendUserAsync(item.Target, item.Method, arguments, ct);
        var excluded = JsonSerializer.Deserialize<string[]>(item.Excluded)!;
        return excluded.Length > 0
            ? base.SendGroupExceptAsync(item.Target, item.Method, arguments, excluded, ct)
            : base.SendGroupAsync(item.Target, item.Method, arguments, ct);
    }
}
