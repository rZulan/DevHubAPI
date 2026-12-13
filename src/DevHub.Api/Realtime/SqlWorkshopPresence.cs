using Microsoft.Data.SqlClient;

namespace DevHub.Api.Realtime;

public sealed class SqlWorkshopPresence(WorkshopRealtimeDatabase database)
{
    private const string SetPresence = """
        SET XACT_ABORT ON;
        SET NOCOUNT ON;
        BEGIN TRANSACTION;
        DECLARE @now datetime2 = SYSUTCDATETIME();
        DECLARE @before nvarchar(10) = 'offline';
        DECLARE @after nvarchar(10) = 'offline';
        -- Serialize changes for a member and verify the membership inside the write transaction.
        IF EXISTS (SELECT 1 FROM dbo.OrganizationMembers WITH (UPDLOCK, HOLDLOCK)
                   WHERE OrganizationId = @org AND UserId = @user)
        BEGIN
            SELECT TOP (1) @before = CASE WHEN Status = 'invisible' THEN 'offline' ELSE Status END
            FROM dbo.WorkshopPresenceLeases
            WHERE OrganizationId = @org AND UserId = @user AND ExpiresAtUtc > @now;

            IF @operation <> 'status' OR EXISTS (
                SELECT 1 FROM dbo.WorkshopPresenceLeases WHERE OrganizationId = @org AND UserId = @user
                    AND ConnectionId = @connection AND NodeId = @node)
            BEGIN
                IF @operation = 'join'
                    DELETE FROM dbo.WorkshopPresenceLeases
                    WHERE OrganizationId = @org AND UserId = @user AND ConnectionId = '';

                UPDATE dbo.WorkshopPresenceLeases SET Status = @status
                WHERE OrganizationId = @org AND UserId = @user;

                IF @operation <> 'status'
                BEGIN
                    UPDATE dbo.WorkshopPresenceLeases SET ExpiresAtUtc = DATEADD(second, 120, @now)
                    WHERE OrganizationId = @org AND UserId = @user AND ConnectionId = @connection;
                    IF @@ROWCOUNT = 0
                        INSERT dbo.WorkshopPresenceLeases (OrganizationId, UserId, ConnectionId, NodeId, Status, ExpiresAtUtc)
                        VALUES (@org, @user, @connection, CASE WHEN @operation = 'heartbeat' THEN NULL ELSE @node END,
                            @status, DATEADD(second, 120, @now));
                END
                SET @after = CASE WHEN @status = 'invisible' THEN 'offline' ELSE @status END;
            END
            ELSE SET @after = @before;
        END
        COMMIT;
        SELECT CONVERT(bit, CASE WHEN @before = @after THEN 0 ELSE 1 END), @after;
        IF @operation <> 'status'
            SELECT UserId, Status FROM dbo.WorkshopPresenceLeases
            WHERE OrganizationId = @org AND ExpiresAtUtc > SYSUTCDATETIME() AND Status <> 'invisible'
            GROUP BY UserId, Status;
        """;

    public Task<PresenceJoinResult> Update(Guid organizationId, Guid userId, string connectionId, string? status, string operation,
        CancellationToken ct) => database.Execute(SetPresence, parameters =>
    {
        parameters.AddWithValue("@org", organizationId);
        parameters.AddWithValue("@user", userId);
        parameters.AddWithValue("@connection", connectionId);
        parameters.AddWithValue("@node", database.NodeId);
        parameters.AddWithValue("@operation", operation);
        parameters.AddWithValue("@status", WorkshopPresenceTracker.NormalizeStatus(status));
    }, async (command, token) =>
    {
        await using var reader = await command.ExecuteReaderAsync(token);
        await reader.ReadAsync(token);
        var changed = reader.GetBoolean(0);
        var current = reader.GetString(1);
        List<WorkshopPresence> members = [];
        if (await reader.NextResultAsync(token))
            while (await reader.ReadAsync(token))
                members.Add(new(reader.GetGuid(0), reader.GetString(1)));
        return new PresenceJoinResult(changed, current, members);
    }, ct);

    public Task<IReadOnlyList<PresenceLeaveResult>> Leave(string connectionId, CancellationToken ct) => Remove(
        "NodeId = @node AND ConnectionId = @connection", parameters => parameters.AddWithValue("@connection", connectionId), ct);

    public Task<IReadOnlyList<PresenceLeaveResult>> RenewAndExpire(CancellationToken ct) => Remove(
        "ExpiresAtUtc <= SYSUTCDATETIME()", _ => { }, ct, """
        UPDATE dbo.WorkshopPresenceLeases SET ExpiresAtUtc = DATEADD(second, 120, SYSUTCDATETIME())
        WHERE NodeId = @node;
        """);

    private Task<IReadOnlyList<PresenceLeaveResult>> Remove(string predicate, Action<SqlParameterCollection> configure,
        CancellationToken ct, string before = "") => database.Execute<IReadOnlyList<PresenceLeaveResult>>($"""
        SET NOCOUNT ON;
        {before}
        DECLARE @removed TABLE (OrganizationId uniqueidentifier, UserId uniqueidentifier, Status nvarchar(10));
        DELETE FROM dbo.WorkshopPresenceLeases
        OUTPUT deleted.OrganizationId, deleted.UserId, deleted.Status INTO @removed
        WHERE {predicate};
        SELECT DISTINCT r.OrganizationId, r.UserId FROM @removed r
        WHERE r.Status <> 'invisible' AND NOT EXISTS (
            SELECT 1 FROM dbo.WorkshopPresenceLeases p WHERE p.OrganizationId = r.OrganizationId
                AND p.UserId = r.UserId AND p.ExpiresAtUtc > SYSUTCDATETIME());
        """, parameters =>
    {
        parameters.AddWithValue("@node", database.NodeId);
        configure(parameters);
    }, async (command, token) =>
    {
        await using var reader = await command.ExecuteReaderAsync(token);
        List<PresenceLeaveResult> results = [];
        while (await reader.ReadAsync(token))
            results.Add(new(reader.GetGuid(0), reader.GetGuid(1), true));
        return results;
    }, ct);
}
