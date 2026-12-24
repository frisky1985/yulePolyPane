using Npgsql;
using PolyPane.Core.Team;

namespace PolyPane.Server;

/// <summary>
/// PostgreSQL storage for uploaded audit lines. The primary key makes re-uploading the same line
/// a no-op, matching the in-memory store's idempotent append.
/// </summary>
public sealed class PostgresAuditStore : IAuditStore, IAsyncDisposable
{
    private const string Schema = """
        CREATE TABLE IF NOT EXISTS team_audit (
            project_id text NOT NULL,
            at timestamptz NOT NULL,
            action text NOT NULL,
            actor text NOT NULL,
            target text NOT NULL DEFAULT '',
            detail text NOT NULL DEFAULT '',
            PRIMARY KEY (project_id, at, action, target)
        );
        CREATE INDEX IF NOT EXISTS team_audit_at ON team_audit (at DESC);
        """;

    private readonly NpgsqlDataSource _dataSource;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private bool _initialized;

    public PostgresAuditStore(string connectionString)
    {
        _dataSource = NpgsqlDataSource.Create(connectionString);
    }

    public static PostgresAuditStore Create(string connectionString) => new(connectionString);

    public async Task<int> AppendAsync(
        string projectId,
        IReadOnlyList<TeamAuditRecord> records,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectId);
        ArgumentNullException.ThrowIfNull(records);
        await EnsureSchemaAsync(cancellationToken).ConfigureAwait(false);

        var added = 0;
        await using var command = _dataSource.CreateCommand("""
            INSERT INTO team_audit (project_id, at, action, actor, target, detail)
            VALUES ($1, $2, $3, $4, $5, $6)
            ON CONFLICT (project_id, at, action, target) DO NOTHING
            """);
        foreach (var record in records)
        {
            command.Parameters.Clear();
            command.Parameters.Add(new NpgsqlParameter { Value = projectId });
            command.Parameters.Add(new NpgsqlParameter { Value = record.At });
            command.Parameters.Add(new NpgsqlParameter { Value = record.Action });
            command.Parameters.Add(new NpgsqlParameter { Value = record.Actor });
            command.Parameters.Add(new NpgsqlParameter { Value = record.Target });
            command.Parameters.Add(new NpgsqlParameter { Value = record.Detail });
            added += await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        return added;
    }

    public async Task<IReadOnlyList<TeamAuditRecord>> QueryAsync(
        string? projectId = null,
        string? action = null,
        DateTimeOffset? since = null,
        int max = 500,
        CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(max);
        await EnsureSchemaAsync(cancellationToken).ConfigureAwait(false);

        await using var command = _dataSource.CreateCommand("""
            SELECT project_id, at, action, actor, target, detail
            FROM team_audit
            WHERE ($1::text IS NULL OR project_id = $1)
              AND ($2::text IS NULL OR action = $2)
              AND ($3::timestamptz IS NULL OR at >= $3)
            ORDER BY at DESC, project_id ASC, action ASC
            LIMIT $4
            """);
        command.Parameters.Add(new NpgsqlParameter
        {
            Value = string.IsNullOrEmpty(projectId) ? DBNull.Value : projectId
        });
        command.Parameters.Add(new NpgsqlParameter
        {
            Value = string.IsNullOrEmpty(action) ? DBNull.Value : action
        });
        command.Parameters.Add(new NpgsqlParameter { Value = (object?)since ?? DBNull.Value });
        command.Parameters.Add(new NpgsqlParameter { Value = max });

        var records = new List<TeamAuditRecord>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            records.Add(new TeamAuditRecord
            {
                ProjectId = reader.GetString(0),
                At = reader.GetFieldValue<DateTimeOffset>(1),
                Action = reader.GetString(2),
                Actor = reader.GetString(3),
                Target = reader.GetString(4),
                Detail = reader.GetString(5)
            });
        }

        return records;
    }

    public async ValueTask DisposeAsync()
    {
        await _dataSource.DisposeAsync().ConfigureAwait(false);
        _gate.Dispose();
    }

    private async Task EnsureSchemaAsync(CancellationToken cancellationToken)
    {
        if (_initialized)
        {
            return;
        }

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_initialized)
            {
                return;
            }

            await using var command = _dataSource.CreateCommand(Schema);
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            _initialized = true;
        }
        finally
        {
            _gate.Release();
        }
    }
}
