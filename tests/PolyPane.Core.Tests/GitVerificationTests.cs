using PolyPane.Core.Traceability;
using Xunit;

namespace PolyPane.Core.Tests;

public sealed class GitVerificationTests
{
    private const string Commit = "0123456789abcdef0123456789abcdef01234567";

    [Fact]
    public async Task Verification_reproduces_a_baseline_from_the_commit_snapshot()
    {
        using var temp = new TempDirectory();
        var repository = temp.CreateDirectory("repo");
        var snapshot = temp.CreateDirectory("snapshot");
        WriteSources(repository);
        CopyTree(repository, snapshot);

        var baseline = await FreezeAsync(repository);
        var source = new FakeRevisionSource(Commit, snapshot);

        var result = await TraceBaselineVerifier.VerifyAsync(repository, baseline, null, source);

        Assert.True(result.IsVerified);
        Assert.Empty(result.Problems);
        Assert.Empty(result.Differences);
        Assert.False(result.AssessmentDrift);
        Assert.Equal(Commit, result.Commit);
        Assert.Contains("Verified", result.Summary);
        Assert.Contains("1 document(s)", result.Summary);
    }

    [Fact]
    public async Task Verification_ignores_uncommitted_working_tree_changes()
    {
        using var temp = new TempDirectory();
        var repository = temp.CreateDirectory("repo");
        var snapshot = temp.CreateDirectory("snapshot");
        WriteSources(repository);
        CopyTree(repository, snapshot);
        var baseline = await FreezeAsync(repository);

        File.WriteAllText(
            Path.Combine(repository, "sys.md"),
            """
            # System Requirements

            ```polypane
            {"id":"SYS-001","kind":"SystemRequirement","title":"Edited locally","links":[{"type":"verified_by","target":"SYSTEST-001"}]}
            ```

            ```polypane
            {"id":"SYSTEST-001","kind":"SystemQualificationTest"}
            ```
            """);

        var result = await TraceBaselineVerifier.VerifyAsync(
            repository,
            baseline,
            null,
            new FakeRevisionSource(Commit, snapshot));

        Assert.True(result.IsVerified);
        Assert.Empty(result.Differences);
    }

    [Fact]
    public async Task Verification_reports_differences_when_the_commit_content_changed()
    {
        using var temp = new TempDirectory();
        var repository = temp.CreateDirectory("repo");
        var snapshot = temp.CreateDirectory("snapshot");
        WriteSources(repository);
        CopyTree(repository, snapshot);
        var baseline = await FreezeAsync(repository);

        File.WriteAllText(
            Path.Combine(repository, "sys.md"),
            """
            # System Requirements

            ```polypane
            {"id":"SYS-001","kind":"SystemRequirement","title":"Changed in commit","links":[{"type":"verified_by","target":"SYSTEST-001"}]}
            ```

            ```polypane
            {"id":"SYSTEST-001","kind":"SystemQualificationTest"}
            ```
            """);
        File.Delete(Path.Combine(repository, "docs", "srs.md"));

        var result = await TraceBaselineVerifier.VerifyAsync(
            repository,
            baseline,
            null,
            new FakeRevisionSource(Commit, repository));

        Assert.False(result.IsVerified);
        Assert.Contains(result.Differences, difference => difference.Contains("Changed in Git: SYS-001"));
        Assert.Contains(result.Differences, difference => difference.Contains("Removed document: SRS-001"));
        Assert.Contains("difference(s)", result.Summary);
    }

    [Fact]
    public async Task Verification_refuses_a_baseline_without_a_git_revision()
    {
        using var temp = new TempDirectory();
        var repository = temp.CreateDirectory("repo");
        WriteSources(repository);
        var scan = await new MarkdownTraceScanner().ScanAsync(repository);
        var graph = TraceGraphBuilder.Build(scan);
        var baseline = TraceBaselineFactory.Create(graph, "rev-1", null, DateTimeOffset.UnixEpoch);

        var result = await TraceBaselineVerifier.VerifyAsync(
            repository,
            baseline,
            null,
            new FakeRevisionSource(Commit, repository));

        Assert.False(result.IsVerified);
        Assert.Contains(result.Problems, problem => problem.Contains("not a Git commit SHA"));
    }

    [Fact]
    public async Task Verification_rejects_a_tampered_baseline_before_touching_git()
    {
        using var temp = new TempDirectory();
        var repository = temp.CreateDirectory("repo");
        WriteSources(repository);
        var baseline = await FreezeAsync(repository);
        var tampered = baseline with
        {
            Documents = [baseline.Documents[0] with { Status = SupDocumentStatus.Released }]
        };

        var result = await TraceBaselineVerifier.VerifyAsync(
            repository,
            tampered,
            null,
            new FakeRevisionSource(Commit, repository));

        Assert.False(result.IsVerified);
        Assert.Contains(result.Problems, problem => problem.Contains("did not match its own digest") ||
                                                   problem.Contains("failed its own digest"));
    }

    [Fact]
    public async Task Verification_reports_a_missing_document()
    {
        using var temp = new TempDirectory();
        var repository = temp.CreateDirectory("repo");
        var snapshot = temp.CreateDirectory("snapshot");
        WriteSources(repository);
        CopyTree(repository, snapshot);
        File.Delete(Path.Combine(snapshot, "docs", "srs.md"));
        var baseline = await FreezeAsync(repository);

        var result = await TraceBaselineVerifier.VerifyAsync(
            repository,
            baseline,
            null,
            new FakeRevisionSource(Commit, snapshot));

        Assert.False(result.IsVerified);
        Assert.Contains(result.Differences, difference => difference.Contains("Removed document: SRS-001"));
    }

    [Theory]
    [InlineData(Commit, true)]
    [InlineData("0123456789ABCDEF0123456789ABCDEF01234567", true)]
    [InlineData("rev-1", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void Git_revision_detection_accepts_only_hex_sha(string? revision, bool expected)
    {
        Assert.Equal(expected, TraceBaselineVerifier.IsGitRevision(revision));
    }

    private static async Task<TraceBaseline> FreezeAsync(string repository)
    {
        var scan = await new MarkdownTraceScanner(_ => Commit).ScanAsync(repository);
        var graph = TraceGraphBuilder.Build(scan);
        var documents = await new SupDocumentScanner(_ => Commit).ScanAsync(repository);
        return TraceBaselineFactory.Create(graph, Commit, null, DateTimeOffset.UnixEpoch, documents.Documents);
    }

    private static void WriteSources(string repository)
    {
        File.WriteAllText(
            Path.Combine(repository, "sys.md"),
            """
            # System Requirements

            ```polypane
            {"id":"SYS-001","kind":"SystemRequirement","title":"System requirement","links":[{"type":"verified_by","target":"SYSTEST-001"}]}
            ```

            ```polypane
            {"id":"SYSTEST-001","kind":"SystemQualificationTest","title":"System qualification"}
            ```
            """);
        Directory.CreateDirectory(Path.Combine(repository, "docs"));
        File.WriteAllText(
            Path.Combine(repository, "docs", "srs.md"),
            """
            # Software Requirements Specification

            ```polypane-doc
            {"id":"SRS-001","title":"Software Requirements Specification","version":"1.0","status":"Approved","owner":"qa","links":["SYS-001"]}
            ```
            """);
    }

    private static void CopyTree(string source, string destination)
    {
        Directory.CreateDirectory(destination);
        foreach (var file in Directory.GetFiles(source))
        {
            File.Copy(file, Path.Combine(destination, Path.GetFileName(file)), overwrite: true);
        }

        foreach (var directory in Directory.GetDirectories(source))
        {
            CopyTree(directory, Path.Combine(destination, Path.GetFileName(directory)));
        }
    }

    private sealed class FakeRevisionSource(string commit, string sourceDirectory) : IGitRevisionSource
    {
        public Task<string?> ResolveCommitAsync(
            string repositoryRoot,
            string revision,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<string?>(commit);

        public Task ExportAsync(
            string repositoryRoot,
            string commit,
            string destinationDirectory,
            CancellationToken cancellationToken = default)
        {
            CopyTree(sourceDirectory, destinationDirectory);
            return Task.CompletedTask;
        }
    }
}
