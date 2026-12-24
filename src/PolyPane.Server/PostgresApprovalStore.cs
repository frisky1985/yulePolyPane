using System.Text.Json;
using Npgsql;
using PolyPane.Core.Team;

namespace PolyPane.Server;

/// <summary>
/// PostgreSQL storage for approval requests. Decisions are compare-and-swap on the state column,
/// which gives the same "one reviewer wins" guarantee as the in-memory store.
/// </summary>
public sealed class PostgresApprovalStore : IApprovalStore, IAsyncDisposable
{
    private const string Schema = """
        CREATE TABLE IF NOT EXISTS approval_requests (
            id text PRIMARY KEY,
            project_id text NOT NULL,
            kind text NOT NULL,
            state text NOT NULL,
            submitted_by text NOT NULL,
            submitted_at timestamptz NOT NULL,
            decided_at timestamptz,
            request jsonb NOT NULL
        );
        CREATE INDEX IF NOT EXISTS approval_requests_project
            ON approval_requests (project_id, submitted_at DESC);
        """;

    private readonly NpgsqlDataSource _dataSource;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private bool _initialized;

    public PostgresApprovalStore(string connectionString)
    {
        _dataSource = NpgsqlDataSource.Create(connectionString);
    }

    public static PostgresApprovalStore Create(string connectionString) => new(connectionString);

    public async Task<ApprovalRequest> AddAsync(
        ApprovalRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        await EnsureSchemaAsync(cancellationToken).ConfigureAwait(false);

        await using var command = _dataSource.CreateCommand("""
            INSERT INTO approval_requests
                (id, project_id, kind, state, submitted_by, submitted_at, decided_at, request)
            VALUES ($1, $2, $3, $4, $5, $6, $7, $8::jsonb)
            """);
        command.Parameters.Add(new NpgsqlParameter { Value = request.Id });
        command.Parameters.Add(new NpgsqlParameter { Value = request.ProjectId });
        command.Parameters.Add(new NpgsqlParameter { Value = request.Kind.ToString() });
        command.Parameters.Add(new NpgsqlParameter { Value = request.State.ToString() });
        command.Parameters.Add(new NpgsqlParameter { Value = request.SubmittedBy });
        command.Parameters.Add(new NpgsqlParameter { Value = request.SubmittedAt });
        command.Parameters.Add(new NpgsqlParameter { Value = (object?)request.DecidedAt ?? DBNull.Value });
        command.Parameters.Add(new NpgsqlParameter
        {
            Value = JsonSerializer.Serialize(request, TeamJson.Options)
        });
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        return request;
    }

    public async Task<ApprovalRequest?> GetAsync(string id, CancellationToken cancellationToken = default)
    {
        await EnsureSchemaAsync(cancellationToken).ConfigureAwait(false);
        await using var command = _dataSource.CreateCommand(
            "SELECT request::text FROM approval_requests WHERE id = $1");
        command.Parameters.Add(new NpgsqlParameter { Value = id });
        var result = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        return result is string json
            ? JsonSerializer.Deserialize<ApprovalRequest>(json, TeamJson.Options)
            : null;
    }

    public async Task<bool> TryUpdateAsync(
        ApprovalRequest request,
        ApprovalState expectedState,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        await EnsureSchemaAsync(cancellationToken).ConfigureAwait(false);

        await using var command = _dataSource.CreateCommand("""
            UPDATE approval_requests
            SET state = $2, decided_at = $3, request = $4::jsonb
            WHERE id = $1 AND state = $5
            """);
        command.Parameters.Add(new NpgsqlParameter { Value = request.Id });
        command.Parameters.Add(new NpgsqlParameter { Value = request.State.ToString() });
        command.Parameters.Add(new NpgsqlParameter { Value = (object?)request.DecidedAt ?? DBNull.Value });
        command.Parameters.Add(new NpgsqlParameter
        {
            Value = JsonSerializer.Serialize(request, TeamJson.Options)
        });
        command.Parameters.Add(new NpgsqlParameter { Value = expectedState.ToString() });
        return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) == 1;
    }

    public async Task<IReadOnlyList<ApprovalRequest>> ListAsync(
        string? projectId = null,
        ApprovalState? state = null,
        CancellationToken cancellationToken = default)
    {
        await EnsureSchemaAsync(cancellationToken).ConfigureAwait(false);
        await using var command = _dataSource.CreateCommand("""
            SELECT request::text
            FROM approval_requests
            WHERE ($1::text IS NULL OR project_id = $1)
              AND ($2::text IS NULL OR state = $2)
            ORDER BY submitted_at DESC, id ASC
            """);
        command.Parameters.Add(new NpgsqlParameter { Value = (object?)projectId ?? DBNull.Value });
        command.Parameters.Add(new NpgsqlParameter
        {
            Value = state is { } value ? value.ToString() : DBNull.Value
        });

        var requests = new List<ApprovalRequest>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            var request = JsonSerializer.Deserialize<ApprovalRequest>(reader.GetString(0), TeamJson.Options);
            if (request is not null)
            {
                requests.Add(request);
            }
        }

        return requests;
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
