using Microsoft.Data.SqlClient;

namespace DevHub.Api.Realtime;

public sealed class WorkshopRealtimeDatabase(IConfiguration configuration)
{
    private readonly string connectionString = configuration.GetConnectionString("DefaultConnection")
        ?? throw new InvalidOperationException("Workshop realtime requires the DefaultConnection database.");

    public Guid NodeId { get; } = Guid.NewGuid();

    public async Task<T> Execute<T>(string sql, Action<SqlParameterCollection> parameters,
        Func<SqlCommand, CancellationToken, Task<T>> execute, CancellationToken ct)
    {
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(ct);
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        parameters(command.Parameters);
        return await execute(command, ct);
    }

    public Task<int> Write(string sql, Action<SqlParameterCollection> parameters, CancellationToken ct) =>
        Execute(sql, parameters, (command, token) => command.ExecuteNonQueryAsync(token), ct);
}
