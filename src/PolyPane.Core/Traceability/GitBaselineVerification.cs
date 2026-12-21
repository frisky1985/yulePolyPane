using System.Diagnostics;
using System.Formats.Tar;
using System.Text.RegularExpressions;

namespace PolyPane.Core.Traceability;

/// <summary>
/// Minimal Git access used by baseline verification. Implementations must not modify
/// the repository; verification only reads objects and exports them to a temp folder.
/// </summary>
public interface IGitRevisionSource
{
    Task<string?> ResolveCommitAsync(
        string repositoryRoot,
        string revision,
        CancellationToken cancellationToken = default);

    Task ExportAsync(
        string repositoryRoot,
        string commit,
        string destinationDirectory,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Uses the <c>git</c> executable: <c>rev-parse</c> for resolution and
/// <c>archive --format=tar</c> for a read-only snapshot of the commit.
/// </summary>
public sealed class GitCliRevisionSource : IGitRevisionSource
{
    public async Task<string?> ResolveCommitAsync(
        string repositoryRoot,
        string revision,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(repositoryRoot);
        ArgumentException.ThrowIfNullOrWhiteSpace(revision);
        var result = await RunAsync(
            repositoryRoot,
            ["rev-parse", "--verify", $"{revision}^{{commit}}"],
            cancellationToken).ConfigureAwait(false);
        return result.ExitCode == 0 ? result.Output.Trim() : null;
    }

    public async Task ExportAsync(
        string repositoryRoot,
        string commit,
        string destinationDirectory,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(repositoryRoot);
        ArgumentException.ThrowIfNullOrWhiteSpace(commit);
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationDirectory);

        var archivePath = Path.Combine(Path.GetTempPath(), $"polypane-git-{Guid.NewGuid():N}.tar");
        try
        {
            var result = await RunAsync(
                repositoryRoot,
                ["archive", "--format=tar", "-o", archivePath, commit],
                cancellationToken).ConfigureAwait(false);
            if (result.ExitCode != 0)
            {
                throw new InvalidOperationException(
                    $"git archive failed: {result.Error.Trim()}");
            }

            Directory.CreateDirectory(destinationDirectory);
            TarFile.ExtractToDirectory(archivePath, destinationDirectory, overwriteFiles: true);
        }
        finally
        {
            try
            {
                if (File.Exists(archivePath))
                {
                    File.Delete(archivePath);
                }
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }

    private static async Task<GitProcessResult> RunAsync(
        string repositoryRoot,
        IReadOnlyList<string> arguments,
        CancellationToken cancellationToken)
    {
        var startInfo = new ProcessStartInfo("git")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        startInfo.ArgumentList.Add("-C");
        startInfo.ArgumentList.Add(Path.GetFullPath(repositoryRoot));
        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        Process process;
        try
        {
            process = Process.Start(startInfo)
                      ?? throw new InvalidOperationException("The 'git' executable could not be started.");
        }
        catch (System.ComponentModel.Win32Exception exception)
        {
            throw new InvalidOperationException("The 'git' executable could not be started.", exception);
        }

        using (process)
        {
            var outputTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
            var errorTask = process.StandardError.ReadToEndAsync(cancellationToken);
            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
            return new GitProcessResult(
                process.ExitCode,
                await outputTask.ConfigureAwait(false),
                await errorTask.ConfigureAwait(false));
        }
    }

    private sealed record GitProcessResult(int ExitCode, string Output, string Error);
}

public sealed record TraceGitVerification(
    bool IsVerified,
    string Revision,
    string? Commit,
    IReadOnlyList<string> Problems,
    IReadOnlyList<string> Differences,
    bool AssessmentDrift,
    string Summary);

/// <summary>
/// Rebuilds a frozen baseline from a Git commit and compares source-level digests.
/// Working tree contents are never trusted: only the exported commit is scanned.
/// </summary>
public static partial class TraceBaselineVerifier
{
    private const int MaxDifferences = 20;

    public static bool IsGitRevision(string? revision) =>
        !string.IsNullOrWhiteSpace(revision) && GitRevisionRegex().IsMatch(revision.Trim());

    public static async Task<TraceGitVerification> VerifyAsync(
        string projectRoot,
        TraceBaseline baseline,
        string? revision = null,
        IGitRevisionSource? source = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(baseline);
        ArgumentException.ThrowIfNullOrWhiteSpace(projectRoot);
        source ??= new GitCliRevisionSource();

        if (!TraceBaselineHasher.Verify(baseline))
        {
            return Failed(revision ?? baseline.SourceRevision, null,
                ["Baseline failed its own digest or content hash check."]);
        }

        var target = string.IsNullOrWhiteSpace(revision) ? baseline.SourceRevision : revision.Trim();
        if (string.IsNullOrWhiteSpace(target))
        {
            return Failed(target, null, ["Baseline does not record a source revision."]);
        }

        if (revision is null && !IsGitRevision(baseline.SourceRevision))
        {
            return Failed(target, null,
                [$"Baseline source revision '{baseline.SourceRevision}' is not a Git commit SHA."]);
        }

        string? commit;
        try
        {
            commit = await source
                .ResolveCommitAsync(projectRoot, target, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is InvalidOperationException or IOException)
        {
            return Failed(target, null, [$"Git revision could not be resolved: {exception.Message}"]);
        }

        if (string.IsNullOrWhiteSpace(commit))
        {
            return Failed(target, null, [$"Git revision '{target}' could not be resolved."]);
        }

        commit = commit.Trim().ToLowerInvariant();
        if (!IsGitRevision(commit))
        {
            return Failed(target, commit, [$"Git returned an unexpected revision '{commit}'."]);
        }

        if (!string.IsNullOrWhiteSpace(baseline.SourceRevision) &&
            !string.Equals(baseline.SourceRevision.Trim(), commit, StringComparison.OrdinalIgnoreCase))
        {
            return Failed(target, commit,
                [$"Baseline was frozen at '{baseline.SourceRevision}', but '{target}' resolves to '{commit}'."]);
        }

        var destination = Path.Combine(Path.GetTempPath(), $"polypane-verify-{Guid.NewGuid():N}");
        try
        {
            try
            {
                await source.ExportAsync(projectRoot, commit, destination, cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is InvalidOperationException or IOException or UnauthorizedAccessException)
            {
                return Failed(target, commit, [$"Git export failed: {exception.Message}"]);
            }

            var scan = await new MarkdownTraceScanner(_ => commit)
                .ScanAsync(destination, cancellationToken)
                .ConfigureAwait(false);
            var graph = TraceGraphBuilder.Build(scan);
            var documentScan = await new SupDocumentScanner(_ => commit)
                .ScanAsync(destination, cancellationToken)
                .ConfigureAwait(false);
            var report = TraceAssurance.Assess(graph);

            var expected = TraceBaselineHasher.ComputeSourceDigest(
                baseline.Nodes,
                baseline.Relations,
                baseline.Documents,
                baseline.SourceRevision);
            var actual = TraceBaselineHasher.ComputeSourceDigest(
                graph.Nodes,
                graph.Relations,
                documentScan.Documents,
                commit);
            var drift = AssessmentsDiffer(baseline.Processes, report.Processes);
            if (string.Equals(expected, actual, StringComparison.OrdinalIgnoreCase))
            {
                var summary =
                    $"Verified {graph.Nodes.Count} item(s), {graph.Relations.Count} link(s), {documentScan.Documents.Count} document(s) against {Short(commit)}.";
                if (drift)
                {
                    summary += " Assessments differ from the frozen results (rule set changed).";
                }

                return new TraceGitVerification(true, target, commit, [], [], drift, summary);
            }

            var differences = DescribeDifferences(baseline, graph, documentScan.Documents);
            var trimmed = differences.Count > MaxDifferences
                ? differences.Take(MaxDifferences).ToList()
                : differences;
            if (differences.Count > MaxDifferences)
            {
                trimmed.Add($"...and {differences.Count - MaxDifferences} more difference(s).");
            }

            var failureSummary = $"Verification failed: {differences.Count} difference(s) against {Short(commit)}.";
            return new TraceGitVerification(false, target, commit, [], trimmed, drift, failureSummary);
        }
        finally
        {
            TryDeleteDirectory(destination);
        }
    }

    private static TraceGitVerification Failed(
        string? revision,
        string? commit,
        IReadOnlyList<string> problems) => new(
        false,
        revision ?? string.Empty,
        commit,
        problems,
        [],
        false,
        problems.Count > 0 ? problems[0] : "Verification failed.");

    private static bool AssessmentsDiffer(
        IReadOnlyList<TraceProcessAssessment> before,
        IReadOnlyList<TraceProcessAssessment> after)
    {
        static string Signature(TraceProcessAssessment process) =>
            $"{process.Process}|{process.Status}|{process.NodeCount}|{process.GapCount}|{process.SuspectCount}|{process.ErrorCount}";

        return !before
            .Select(Signature)
            .OrderBy(value => value, StringComparer.Ordinal)
            .SequenceEqual(
                after.Select(Signature).OrderBy(value => value, StringComparer.Ordinal),
                StringComparer.Ordinal);
    }

    private static List<string> DescribeDifferences(
        TraceBaseline baseline,
        TraceGraph graph,
        IReadOnlyList<SupDocument> documents)
    {
        var differences = new List<string>();
        var beforeNodes = baseline.Nodes
            .ToDictionary(node => TraceIdentity.CreateKey(node.Id), StringComparer.Ordinal);
        var afterNodes = graph.Nodes
            .ToDictionary(node => TraceIdentity.CreateKey(node.Id), StringComparer.Ordinal);

        foreach (var node in baseline.Nodes)
        {
            if (!afterNodes.TryGetValue(TraceIdentity.CreateKey(node.Id), out var current))
            {
                differences.Add($"Removed from Git: {node.Id}");
                continue;
            }

            if (!string.Equals(node.Revision, current.Revision, StringComparison.Ordinal) ||
                node.Kind != current.Kind ||
                !string.Equals(node.Title, current.Title, StringComparison.Ordinal))
            {
                differences.Add($"Changed in Git: {node.Id}");
            }
        }

        foreach (var node in graph.Nodes)
        {
            if (!beforeNodes.ContainsKey(TraceIdentity.CreateKey(node.Id)))
            {
                differences.Add($"Added in Git: {node.Id}");
            }
        }

        var beforeRelations = baseline.Relations
            .Select(RelationKey)
            .ToHashSet(StringComparer.Ordinal);
        var afterRelations = graph.Relations
            .Select(RelationKey)
            .ToHashSet(StringComparer.Ordinal);
        foreach (var relation in baseline.Relations)
        {
            if (!afterRelations.Contains(RelationKey(relation)))
            {
                differences.Add($"Removed link: {relation.Describe()}");
            }
        }

        foreach (var relation in graph.Relations)
        {
            if (!beforeRelations.Contains(RelationKey(relation)))
            {
                differences.Add($"Added link: {relation.Describe()}");
            }
        }

        var beforeDocuments = baseline.Documents
            .ToDictionary(document => TraceIdentity.CreateKey(document.Id), StringComparer.Ordinal);
        var afterDocuments = documents
            .ToDictionary(document => TraceIdentity.CreateKey(document.Id), StringComparer.Ordinal);
        foreach (var document in baseline.Documents)
        {
            if (!afterDocuments.TryGetValue(TraceIdentity.CreateKey(document.Id), out var current))
            {
                differences.Add($"Removed document: {document.Id}");
                continue;
            }

            if (!string.Equals(document.Revision, current.Revision, StringComparison.Ordinal) ||
                document.Status != current.Status ||
                !string.Equals(document.Version, current.Version, StringComparison.Ordinal))
            {
                differences.Add($"Changed document: {document.Id}");
            }
        }

        foreach (var document in documents)
        {
            if (!beforeDocuments.ContainsKey(TraceIdentity.CreateKey(document.Id)))
            {
                differences.Add($"Added document: {document.Id}");
            }
        }

        return differences;
    }

    private static string RelationKey(TraceRelation relation) =>
        $"{TraceIdentity.CreateKey(relation.From)}|{relation.Kind}|{TraceIdentity.CreateKey(relation.To)}";

    private static string Short(string revision) =>
        revision.Length > 10 ? revision[..10] : revision;

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    [GeneratedRegex("^[0-9a-fA-F]{40,64}$")]
    private static partial Regex GitRevisionRegex();
}
