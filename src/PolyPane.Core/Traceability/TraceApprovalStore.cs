using System.Text;
using System.Text.Json;

namespace PolyPane.Core.Traceability;

/// <summary>
/// Project-local approval records and the public keys that can verify them. Nothing here is a
/// server: the files live beside the Markdown so they travel with the repository.
/// </summary>
public sealed class TraceApprovalStore
{
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = false
    };

    private static readonly UTF8Encoding Utf8 = new(false);

    public TraceApprovalStore(string projectRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectRoot);
        ProjectRoot = Path.GetFullPath(projectRoot);
        DirectoryPath = Path.Combine(ProjectRoot, ".polypane", "trace", "approvals");
        TrustDirectory = Path.Combine(ProjectRoot, ".polypane", "trace", "trust", "keys");
        KeyDirectory = Path.Combine(ProjectRoot, ".polypane", "trace", "keys");
    }

    public string ProjectRoot { get; }

    /// <summary>One JSONL file per document, appended in signing order.</summary>
    public string DirectoryPath { get; }

    /// <summary>Public keys, meant to be committed.</summary>
    public string TrustDirectory { get; }

    /// <summary>The private key directory. It must never be committed.</summary>
    public string KeyDirectory { get; }

    public string LocalKeyPath => Path.Combine(KeyDirectory, "local.pem");

    public bool HasLocalKey => File.Exists(LocalKeyPath);

    public TraceSigningKey? TryLoadLocalKey()
    {
        if (!HasLocalKey)
        {
            return null;
        }

        return TraceSigningKey.Load(File.ReadAllText(LocalKeyPath));
    }

    /// <summary>
    /// Creates the key pair, writes the private key and registers the public one. The project's
    /// <c>.gitignore</c> is updated first when it exists: a committed private key would make every
    /// signature in the repository reproducible by anyone who cloned it.
    /// </summary>
    public TraceSigningKey CreateLocalKey(string name)
    {
        TraceKeyHygiene.EnsureIgnored(ProjectRoot);
        var key = TraceSigningKey.Create();
        Directory.CreateDirectory(KeyDirectory);
        File.WriteAllText(LocalKeyPath, key.ExportPrivatePem());
        SaveTrustedKey(key.KeyId, key.ExportPublicPem(), name);
        return key;
    }

    public void SaveTrustedKey(string keyId, string publicPem, string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(keyId);
        Directory.CreateDirectory(TrustDirectory);
        File.WriteAllText(Path.Combine(TrustDirectory, $"{keyId}.pem"), publicPem);
        File.WriteAllText(
            Path.Combine(TrustDirectory, $"{keyId}.json"),
            JsonSerializer.Serialize(
                new { name, addedAt = DateTimeOffset.UtcNow.ToString("O") },
                SerializerOptions));
    }

    public IReadOnlyDictionary<string, string> LoadTrustedKeys()
    {
        var keys = new Dictionary<string, string>(StringComparer.Ordinal);
        if (!Directory.Exists(TrustDirectory))
        {
            return keys;
        }

        foreach (var path in Directory.EnumerateFiles(TrustDirectory, "*.pem"))
        {
            keys[Path.GetFileNameWithoutExtension(path)] = File.ReadAllText(path);
        }

        return keys;
    }

    public string? TrustedKeyName(string keyId)
    {
        var path = Path.Combine(TrustDirectory, $"{keyId}.json");
        if (!File.Exists(path))
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(File.ReadAllText(path));
            return document.RootElement.TryGetProperty("name", out var name) ? name.GetString() : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public async Task AppendAsync(TraceApprovalRecord record, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(record);
        var claim = TraceApprovalClaims.TryParse(record.Payload)
                    ?? throw new ArgumentException("The approval payload cannot be read.", nameof(record));

        // Two windows approving the same document would otherwise interleave lines in one JSONL file,
        // and the audit entry that follows would collide on the chain head. Same lock, same reason.
        TraceGitAttributes.EnsureMergeGuard(ProjectRoot);
        await TraceProjectLock.RunAsync(
            ProjectRoot,
            claim.Actor,
            $"approve {claim.DocumentId}",
            async () =>
            {
                Directory.CreateDirectory(DirectoryPath);
                var line = JsonSerializer.Serialize(record, SerializerOptions) + "\n";
                await using var stream = new FileStream(
                    Path.Combine(DirectoryPath, $"{TraceIdentity.Normalize(claim.DocumentId)}.jsonl"),
                    FileMode.Append,
                    FileAccess.Write,
                    FileShare.Read,
                    bufferSize: 4096,
                    useAsync: true);
                await stream.WriteAsync(Utf8.GetBytes(line), cancellationToken).ConfigureAwait(false);
                return true;
            },
            cancellationToken: cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The most recent record wins; older ones stay as history.</summary>
    public TraceApprovalRecord? ReadLatest(string documentId)
    {
        TraceApprovalRecord? latest = null;
        foreach (var record in ReadAll(documentId))
        {
            latest = record;
        }

        return latest;
    }

    public IReadOnlyList<TraceApprovalRecord> ReadAll(string documentId)
    {
        var path = Path.Combine(DirectoryPath, $"{TraceIdentity.Normalize(documentId)}.jsonl");
        return File.Exists(path) ? Parse(File.ReadAllLines(path)) : [];
    }

    /// <summary>The most recent record wins; older ones stay as history.</summary>
    public async Task<TraceApprovalRecord?> ReadLatestAsync(
        string documentId,
        CancellationToken cancellationToken = default)
    {
        TraceApprovalRecord? latest = null;
        foreach (var record in await ReadAllAsync(documentId, cancellationToken).ConfigureAwait(false))
        {
            latest = record;
        }

        return latest;
    }

    public async Task<IReadOnlyList<TraceApprovalRecord>> ReadAllAsync(
        string documentId,
        CancellationToken cancellationToken = default)
    {
        var path = Path.Combine(DirectoryPath, $"{TraceIdentity.Normalize(documentId)}.jsonl");
        if (!File.Exists(path))
        {
            return [];
        }

        return Parse(await File.ReadAllLinesAsync(path, cancellationToken).ConfigureAwait(false));
    }

    private static IReadOnlyList<TraceApprovalRecord> Parse(IEnumerable<string> lines)
    {
        var records = new List<TraceApprovalRecord>();
        foreach (var line in lines)
        {
            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            try
            {
                if (JsonSerializer.Deserialize<TraceApprovalRecord>(line, SerializerOptions) is { } record)
                {
                    records.Add(record);
                }
            }
            catch (JsonException)
            {
                // A corrupted line must not hide the rest of the history.
            }
        }

        return records;
    }
}
