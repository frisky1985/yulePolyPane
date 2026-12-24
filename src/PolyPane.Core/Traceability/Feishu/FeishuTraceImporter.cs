using System.Security.Cryptography;
using System.Text;

namespace PolyPane.Core.Traceability;

public sealed record FeishuImportResult
{
    public required TraceScanResult Scan { get; init; }
    public required IReadOnlyDictionary<string, string> RecordIds { get; init; }
    public int TableCount { get; init; }
}

public sealed record FeishuTableFetch
{
    public required FeishuTableBinding Binding { get; init; }
    public IReadOnlyList<FeishuRecord> Records { get; init; } = [];

    /// <summary>Error message when the table could not be read, otherwise null.</summary>
    public string? Failure { get; init; }
}

public sealed record FeishuFetchResult
{
    public IReadOnlyList<FeishuTableFetch> Tables { get; init; } = [];
}

/// <summary>
/// Optional derived cache in front of the mapping step. A hit means the record content
/// and its binding are unchanged since the last sync, so the cached declaration is reused
/// verbatim; a miss only costs work, never correctness.
/// </summary>
public interface IFeishuDeclarationCache
{
    bool TryReuse(FeishuTableBinding binding, FeishuRecord record, out TraceDeclaration declaration);

    void Store(FeishuTableBinding binding, FeishuRecord record, TraceDeclaration declaration);

    /// <summary>Declarations of a table that could not be read in this run.</summary>
    IReadOnlyList<TraceDeclaration> GetCached(FeishuTableBinding binding);
}

/// <summary>
/// Read-only import of bound Bitable tables. Business codes are the identity,
/// record ids only resolve links between tables. Nothing is written back to Feishu.
/// </summary>
public sealed class FeishuTraceImporter
{
    private readonly FeishuApiClient _client;
    private readonly IFeishuSecretStore _secrets;

    public FeishuTraceImporter(FeishuApiClient client, IFeishuSecretStore secrets)
    {
        _client = client ?? throw new ArgumentNullException(nameof(client));
        _secrets = secrets ?? throw new ArgumentNullException(nameof(secrets));
    }

    public async Task<FeishuImportResult> ImportAsync(
        FeishuProjectConfig config,
        CancellationToken cancellationToken = default)
    {
        var fetch = await FetchAsync(config, cancellationToken).ConfigureAwait(false);
        return Build(config, fetch);
    }

    /// <summary>
    /// Reads every bound table. A single table failure is captured in the result instead
    /// of aborting the run; a missing secret or token failure still throws.
    /// </summary>
    public async Task<FeishuFetchResult> FetchAsync(
        FeishuProjectConfig config,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(config);
        if (string.IsNullOrWhiteSpace(config.AppId))
        {
            throw new InvalidOperationException("The Feishu config has no app id.");
        }

        if (config.Tables.Count == 0)
        {
            throw new InvalidOperationException("The Feishu config has no table bindings.");
        }

        var secret = await _secrets.GetSecretAsync(config.AppId, cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(secret))
        {
            throw new InvalidOperationException(
                $"No Feishu app secret is stored for '{config.AppId}'. " +
                $"Set {EnvironmentFeishuSecretStore.VariableName} or write the secret to the Feishu secret file.");
        }

        var accessToken = await _client
            .GetTenantAccessTokenAsync(config.AppId, secret, cancellationToken)
            .ConfigureAwait(false);

        var tables = new List<FeishuTableFetch>();
        foreach (var binding in config.Tables)
        {
            try
            {
                var records = await FetchAllAsync(accessToken, binding, cancellationToken).ConfigureAwait(false);
                tables.Add(new FeishuTableFetch { Binding = binding, Records = records });
            }
            catch (FeishuApiException exception)
            {
                tables.Add(new FeishuTableFetch { Binding = binding, Failure = exception.Message });
            }
        }

        return new FeishuFetchResult { Tables = tables };
    }

    public FeishuImportResult Build(
        FeishuProjectConfig config,
        FeishuFetchResult fetch,
        IFeishuDeclarationCache? cache = null)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(fetch);

        var diagnostics = new List<TraceDiagnostic>();
        var recordIds = new Dictionary<string, string>(StringComparer.Ordinal);
        var firstByKey = new Dictionary<string, TraceSourceLocation>(StringComparer.Ordinal);
        var declarations = new List<TraceDeclaration>();
        var pending = new List<PendingRecord>();
        var tableCount = 0;

        void Accept(TraceDeclaration declaration)
        {
            var key = TraceIdentity.CreateKey(declaration.Id);
            if (firstByKey.TryGetValue(key, out var firstSource))
            {
                diagnostics.Add(new TraceDiagnostic
                {
                    Code = TraceDiagnosticCode.DuplicateId,
                    Severity = TraceDiagnosticSeverity.Error,
                    NodeId = declaration.Id,
                    Source = declaration.Source,
                    Message = $"Business code '{declaration.Id}' is bound more than once ({firstSource.DisplayName} and {declaration.Source.DisplayName}); keeping the first record."
                });
                return;
            }

            firstByKey[key] = declaration.Source;
            declarations.Add(declaration);
        }

        foreach (var table in fetch.Tables)
        {
            var binding = table.Binding;
            var source = SourceFor(binding);
            if (table.Failure is not null)
            {
                diagnostics.Add(new TraceDiagnostic
                {
                    Code = TraceDiagnosticCode.UnreadableFile,
                    Severity = TraceDiagnosticSeverity.Error,
                    Message = $"Feishu table '{binding.TableId}' could not be read: {table.Failure}"
                });

                if (cache is not null)
                {
                    foreach (var cached in cache.GetCached(binding))
                    {
                        Accept(cached);
                    }
                }

                continue;
            }

            tableCount++;
            foreach (var record in table.Records)
            {
                if (cache is not null && cache.TryReuse(binding, record, out var reused))
                {
                    if (record.RecordId.Length > 0)
                    {
                        recordIds[record.RecordId] = reused.Id;
                    }

                    Accept(reused);
                    continue;
                }

                var rawId = FeishuRecordMapper.ReadText(record.Fields, binding.BusinessIdField);
                if (string.IsNullOrWhiteSpace(rawId))
                {
                    diagnostics.Add(new TraceDiagnostic
                    {
                        Code = TraceDiagnosticCode.MissingId,
                        Severity = TraceDiagnosticSeverity.Error,
                        Source = source,
                        Message = $"Feishu record '{record.RecordId}' in table '{binding.TableId}' has no business code in field '{binding.BusinessIdField}'."
                    });
                    continue;
                }

                var id = TraceIdentity.Normalize(rawId);
                if (record.RecordId.Length > 0)
                {
                    recordIds[record.RecordId] = id;
                }

                var key = TraceIdentity.CreateKey(id);
                if (firstByKey.TryGetValue(key, out var firstSource))
                {
                    diagnostics.Add(new TraceDiagnostic
                    {
                        Code = TraceDiagnosticCode.DuplicateId,
                        Severity = TraceDiagnosticSeverity.Error,
                        NodeId = id,
                        Source = source,
                        Message = $"Business code '{id}' is bound more than once ({firstSource.DisplayName} and {source.DisplayName}); keeping the first record."
                    });
                    continue;
                }

                firstByKey[key] = source;
                pending.Add(new PendingRecord(binding, record, id, source));
            }
        }

        foreach (var item in pending)
        {
            var links = new List<TraceLinkDeclaration>();
            foreach (var linkField in item.Binding.LinkFields)
            {
                foreach (var recordId in FeishuRecordMapper.ReadRecordIds(item.Record.Fields, linkField.Field))
                {
                    if (!recordIds.TryGetValue(recordId, out var target))
                    {
                        diagnostics.Add(new TraceDiagnostic
                        {
                            Code = TraceDiagnosticCode.DanglingTarget,
                            Severity = TraceDiagnosticSeverity.Error,
                            NodeId = item.Id,
                            Source = item.Source,
                            Message = $"'{item.Id}' links to record '{recordId}' which is not present in any bound table."
                        });
                        continue;
                    }

                    if (TraceIdentity.IsSameId(target, item.Id) ||
                        links.Any(link => link.Kind == linkField.Relation && TraceIdentity.IsSameId(link.Target, target)))
                    {
                        continue;
                    }

                    links.Add(new TraceLinkDeclaration(linkField.Relation, target));
                }
            }

            var processes = FeishuRecordMapper.ReadProcesses(
                item.Record.Fields,
                item.Binding.ProcessesField,
                out var unknownProcesses);
            foreach (var unknown in unknownProcesses)
            {
                diagnostics.Add(new TraceDiagnostic
                {
                    Code = TraceDiagnosticCode.UnknownProcess,
                    Severity = TraceDiagnosticSeverity.Warning,
                    NodeId = item.Id,
                    Source = item.Source,
                    Message = $"'{item.Id}' references the unknown process area '{unknown}'."
                });
            }

            var title = FeishuRecordMapper.ReadText(item.Record.Fields, item.Binding.TitleField);
            var declaration = new TraceDeclaration
            {
                Id = item.Id,
                Kind = item.Binding.Kind,
                Title = string.IsNullOrWhiteSpace(title) ? item.Id : title.Trim(),
                Processes = processes,
                Attributes = ReadAttributes(
                    item.Record.Fields,
                    item.Binding.AttributeFields,
                    item.Id,
                    item.Source,
                    diagnostics),
                Links = links,
                Source = item.Source,
                Revision = FeishuRecordMapper.CreateRevision(item.Record.Fields)
            };
            declarations.Add(declaration);
            cache?.Store(item.Binding, item.Record, declaration);
        }

        var versionParts = fetch.Tables
            .SelectMany(table => table.Records.Select(record =>
                $"{table.Binding.TableId}:{record.RecordId}:{FeishuRecordMapper.CreateRevision(record.Fields)}"))
            .OrderBy(value => value, StringComparer.Ordinal);
        var scanRevision = $"feishu:{Hash(string.Join('\n', versionParts))}";

        return new FeishuImportResult
        {
            Scan = new TraceScanResult
            {
                RootPath = $"feishu://{config.AppId}",
                Revision = scanRevision,
                Declarations = declarations,
                Diagnostics = diagnostics
            },
            RecordIds = recordIds,
            TableCount = tableCount
        };
    }

    private async Task<List<FeishuRecord>> FetchAllAsync(
        string accessToken,
        FeishuTableBinding binding,
        CancellationToken cancellationToken)
    {
        var records = new List<FeishuRecord>();
        string? pageToken = null;
        while (true)
        {
            var page = await _client
                .ListRecordsAsync(accessToken, binding.AppToken, binding.TableId, pageToken, cancellationToken: cancellationToken)
                .ConfigureAwait(false);
            records.AddRange(page.Records);
            if (!page.HasMore || string.IsNullOrWhiteSpace(page.PageToken))
            {
                break;
            }

            pageToken = page.PageToken;
        }

        return records;
    }

    private static TraceSourceLocation SourceFor(FeishuTableBinding binding) =>
        new($"feishu://{binding.AppToken}/{binding.TableId}", 1);

    /// <summary>
    /// Maps only the attributes the binding declares. Values follow the same rules as the
    /// Markdown scanner: an unsupported value is kept and reported as a warning, so the
    /// imported item behaves exactly like a hand-written one.
    /// </summary>
    private static IReadOnlyList<TraceAttribute> ReadAttributes(
        System.Text.Json.JsonElement fields,
        IReadOnlyDictionary<string, string> mapping,
        string id,
        TraceSourceLocation source,
        List<TraceDiagnostic> diagnostics)
    {
        if (mapping.Count == 0)
        {
            return [];
        }

        var attributes = new List<TraceAttribute>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var pair in mapping)
        {
            var name = TraceAttributeNames.Normalize(pair.Key);
            if (name.Length == 0 || !seen.Add(name))
            {
                continue;
            }

            var text = FeishuRecordMapper.ReadText(fields, pair.Value);
            var value = text?.Trim();
            if (string.IsNullOrEmpty(value))
            {
                continue;
            }

            if (name == TraceAttributeNames.Environment &&
                value.Length > TraceAttributeNames.EnvironmentMaxLength)
            {
                value = value[..TraceAttributeNames.EnvironmentMaxLength];
                diagnostics.Add(new TraceDiagnostic
                {
                    Code = TraceDiagnosticCode.InvalidAttributeValue,
                    Severity = TraceDiagnosticSeverity.Warning,
                    NodeId = id,
                    Source = source,
                    Message = $"Node '{id}' attribute 'environment' was trimmed to " +
                              $"{TraceAttributeNames.EnvironmentMaxLength} characters."
                });
            }

            if (!TraceAttributeNames.IsKnownValue(name, value))
            {
                diagnostics.Add(new TraceDiagnostic
                {
                    Code = TraceDiagnosticCode.InvalidAttributeValue,
                    Severity = TraceDiagnosticSeverity.Warning,
                    NodeId = id,
                    Source = source,
                    Message = $"Node '{id}' uses the unsupported {name} value '{value}' from field '{pair.Value}'."
                });
            }

            attributes.Add(new TraceAttribute { Name = name, Value = value });
        }

        return attributes;
    }

    private static string Hash(string value) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    private sealed record PendingRecord(
        FeishuTableBinding Binding,
        FeishuRecord Record,
        string Id,
        TraceSourceLocation Source);
}
