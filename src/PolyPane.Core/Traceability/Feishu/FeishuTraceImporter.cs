using System.Security.Cryptography;
using System.Text;

namespace PolyPane.Core.Traceability;

public sealed record FeishuImportResult
{
    public required TraceScanResult Scan { get; init; }
    public required IReadOnlyDictionary<string, string> RecordIds { get; init; }
    public int TableCount { get; init; }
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
            throw new InvalidOperationException($"No Feishu app secret is stored for '{config.AppId}'.");
        }

        var accessToken = await _client
            .GetTenantAccessTokenAsync(config.AppId, secret, cancellationToken)
            .ConfigureAwait(false);

        var diagnostics = new List<TraceDiagnostic>();
        var fetched = new List<(FeishuTableBinding Binding, List<FeishuRecord> Records)>();
        foreach (var binding in config.Tables)
        {
            try
            {
                var records = await FetchAllAsync(accessToken, binding, cancellationToken).ConfigureAwait(false);
                fetched.Add((binding, records));
            }
            catch (FeishuApiException exception)
            {
                diagnostics.Add(new TraceDiagnostic
                {
                    Code = TraceDiagnosticCode.UnreadableFile,
                    Severity = TraceDiagnosticSeverity.Error,
                    Message = $"Feishu table '{binding.TableId}' could not be read: {exception.Message}"
                });
            }
        }

        var recordIds = new Dictionary<string, string>(StringComparer.Ordinal);
        var firstByKey = new Dictionary<string, TraceSourceLocation>(StringComparer.Ordinal);
        var pending = new List<PendingRecord>();
        foreach (var (binding, records) in fetched)
        {
            var source = SourceFor(binding);
            foreach (var record in records)
            {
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

        var declarations = new List<TraceDeclaration>();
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
            declarations.Add(new TraceDeclaration
            {
                Id = item.Id,
                Kind = item.Binding.Kind,
                Title = string.IsNullOrWhiteSpace(title) ? item.Id : title.Trim(),
                Processes = processes,
                Links = links,
                Source = item.Source,
                Revision = FeishuRecordMapper.CreateRevision(item.Record.Fields)
            });
        }

        var versionParts = fetched
            .SelectMany(pair => pair.Records.Select(record =>
                $"{pair.Binding.TableId}:{record.RecordId}:{FeishuRecordMapper.CreateRevision(record.Fields)}"))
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
            TableCount = fetched.Count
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

    private static string Hash(string value) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    private sealed record PendingRecord(
        FeishuTableBinding Binding,
        FeishuRecord Record,
        string Id,
        TraceSourceLocation Source);
}
