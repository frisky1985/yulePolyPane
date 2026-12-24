using System.Text.Json;
using Npgsql;
using PolyPane.Core.Team;

namespace PolyPane.Server;

/// <summary>
/// PostgreSQL storage for team snapshots. The schema is created on first use; a snapshot is
/// upserted per project because the desktop always pushes the full current state.
/// </summary>
public sealed class PostgresTeamStore : ITeamStore, IAsyncDisposable
{
    private const string Schema = """
        CREATE TABLE IF NOT EXISTS team_projects (
            project_id text PRIMARY KEY,
            name text NOT NULL,
            revision text NOT NULL,
            status text NOT NULL,
            pushed_at timestamptz NOT NULL,
            baseline text NOT NULL DEFAULT '',
            summary text NOT NULL DEFAULT '',
            counts jsonb NOT NULL,
            snapshot jsonb NOT NULL
        );
        """;

    private readonly NpgsqlDataSource _dataSource;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private bool _initialized;

    public PostgresTeamStore(string connectionString)
    {
        _dataSource = NpgsqlDataSource.Create(connectionString);
    }

    public static PostgresTeamStore Create(string connectionString) => new(connectionString);

    public async Task<TeamProjectSummary> UpsertAsync(
        TeamSnapshot snapshot,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        await EnsureSchemaAsync(cancellationToken).ConfigureAwait(false);

        await using var command = _dataSource.CreateCommand("""
            INSERT INTO team_projects (project_id, name, revision, status, pushed_at, baseline, summary, counts, snapshot)
            VALUES ($1, $2, $3, $4, $5, $6, $7, $8::jsonb, $9::jsonb)
            ON CONFLICT (project_id) DO UPDATE SET
                name = EXCLUDED.name,
                revision = EXCLUDED.revision,
                status = EXCLUDED.status,
                pushed_at = EXCLUDED.pushed_at,
                baseline = EXCLUDED.baseline,
                summary = EXCLUDED.summary,
                counts = EXCLUDED.counts,
                snapshot = EXCLUDED.snapshot
            """);
        command.Parameters.Add(new NpgsqlParameter { Value = snapshot.ProjectId });
        command.Parameters.Add(new NpgsqlParameter { Value = snapshot.Name });
        command.Parameters.Add(new NpgsqlParameter { Value = snapshot.Revision });
        command.Parameters.Add(new NpgsqlParameter { Value = snapshot.Status });
        command.Parameters.Add(new NpgsqlParameter { Value = snapshot.PushedAt });
        command.Parameters.Add(new NpgsqlParameter { Value = snapshot.Baseline });
        command.Parameters.Add(new NpgsqlParameter { Value = snapshot.Summary });
        command.Parameters.Add(new NpgsqlParameter
        {
            Value = JsonSerializer.Serialize(snapshot.Counts, TeamJson.Options)
        });
        command.Parameters.Add(new NpgsqlParameter
        {
            Value = JsonSerializer.Serialize(snapshot, TeamJson.Options)
        });
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        return TeamProjectSummary.From(snapshot);
    }

    public async Task<IReadOnlyList<TeamProjectSummary>> ListAsync(CancellationToken cancellationToken = default)
    {
        await EnsureSchemaAsync(cancellationToken).ConfigureAwait(false);
        await using var command = _dataSource.CreateCommand("""
            SELECT project_id, name, revision, status, pushed_at, counts::text
            FROM team_projects
            ORDER BY pushed_at DESC, project_id ASC
            """);
        var projects = new List<TeamProjectSummary>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            var counts = JsonSerializer.Deserialize<TeamCounts>(reader.GetString(5), TeamJson.Options) ?? new TeamCounts();
            projects.Add(new TeamProjectSummary
            {
                ProjectId = reader.GetString(0),
                Name = reader.GetString(1),
                Revision = reader.GetString(2),
                Status = reader.GetString(3),
                PushedAt = reader.GetFieldValue<DateTimeOffset>(4),
                Counts = counts
            });
        }

        return projects;
    }

    public async Task<TeamSnapshot?> GetAsync(string projectId, CancellationToken cancellationToken = default)
    {
        await EnsureSchemaAsync(cancellationToken).ConfigureAwait(false);
        await using var command = _dataSource.CreateCommand(
            "SELECT snapshot::text FROM team_projects WHERE project_id = $1");
        command.Parameters.Add(new NpgsqlParameter { Value = projectId });
        var result = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        return result is string json
            ? JsonSerializer.Deserialize<TeamSnapshot>(json, TeamJson.Options)
            : null;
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
