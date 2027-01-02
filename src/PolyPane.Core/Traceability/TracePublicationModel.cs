using PolyPane.Core.Team;

namespace PolyPane.Core.Traceability;

internal abstract record TracePublicationElement;

internal sealed record TracePublicationHeading(string Text, int Level) : TracePublicationElement;

internal sealed record TracePublicationParagraph(string Text) : TracePublicationElement;

internal sealed record TracePublicationTable(
    IReadOnlyList<string> Headers,
    IReadOnlyList<IReadOnlyList<string>> Rows,
    IReadOnlyList<float> Weights,
    string? Title = null,
    bool Matrix = false) : TracePublicationElement;

internal sealed record TracePublicationMarkdown(
    IReadOnlyList<TraceMarkdownBlock> Blocks) : TracePublicationElement;

internal sealed record TracePublicationSection(
    string Title,
    string Note,
    bool Landscape,
    IReadOnlyList<TracePublicationElement> Elements);

internal sealed record TracePublicationDocument
{
    public required string ProjectName { get; init; }
    public required string CoverTitle { get; init; }
    public required string DocumentNumber { get; init; }
    public required string Version { get; init; }
    public required string PublicationDate { get; init; }
    public required string ApprovalSummary { get; init; }
    public required string BaselineId { get; init; }
    public required string SourceRevision { get; init; }
    public TracePublicationImage? Logo { get; init; }
    public required IReadOnlyList<(string Label, string Value)> Metadata { get; init; }
    public required IReadOnlyList<TracePublicationSection> Sections { get; init; }
}

internal static class TracePublicationModel
{
    public static TracePublicationDocument Build(
        TraceReviewPackage package,
        OrganizationTemplate? template = null)
    {
        ArgumentNullException.ThrowIfNull(package);
        template ??= OrganizationTemplateCatalog.Find(package.Baseline.ExecutionContext?.TemplateId);
        var publication = template?.Publication ?? new TemplatePublication();
        var coverTitle = string.IsNullOrWhiteSpace(publication.CoverTitle)
            ? $"{package.ProjectName} · Trace review"
            : publication.CoverTitle.Trim();
        var documentNumber = string.IsNullOrWhiteSpace(publication.DocumentNumberPrefix)
            ? package.Baseline.BaselineId
            : $"{publication.DocumentNumberPrefix.Trim()}-{package.Baseline.BaselineId}";
        var version = string.IsNullOrWhiteSpace(publication.Version) ? "1.0" : publication.Version.Trim();
        var publicationDate = package.ExportedAt.ToUniversalTime().ToString("yyyy-MM-dd");
        var metadata = TraceReviewContent.Metadata(package).ToList();
        metadata.InsertRange(1,
        [
            ("Document number", documentNumber),
            ("Document version", version),
            ("Publication date", publicationDate)
        ]);

        var sections = new List<TracePublicationSection>
        {
            Section(
                "Review metadata",
                "Generated from a frozen baseline. Markdown remains the only source of truth.",
                false,
                Table(
                    ["Field", "Value"],
                    metadata.Select(item => (IReadOnlyList<string>)[item.Label, item.Value]).ToList(),
                    [1, 5])),
            Section(
                "Process assurance",
                string.Empty,
                true,
                Table(
                    ["Process", "Status", "Items", "Gaps", "Suspect", "Errors"],
                    TraceReviewContent.ProcessRows(package),
                    [2, 2, 1, 1, 1, 1])),
            Section(
                "Process evidence",
                $"{TraceReviewContent.ProcessEvidenceSummary(package).Text}. Catalog {TraceReviewContent.EvidenceCatalogVersion(package)}. " +
                "Evidence coverage is not a compliance certification; a missing record is never inferred from tool behaviour.",
                true,
                Table(
                    TraceReviewContent.ProcessEvidenceHeaders(),
                    TraceReviewContent.ProcessEvidenceRows(package),
                    [2, 4, 2, 1, 1, 2, 3, 2, 3, 4])),
            Section(
                "Evidence gaps",
                "Slots whose record is missing or has not been verified. No severity, score or pass rate is assigned.",
                true,
                Table(
                    TraceReviewContent.ProcessEvidenceHeaders(),
                    TraceReviewContent.ProcessEvidenceGapRows(package),
                    [2, 4, 2, 1, 1, 2, 3, 2, 3, 4])),
            Section(
                "Observed verification",
                "Imported execution records are compared with declared item results. Conflicts are reported and never overwritten.",
                true,
                new TracePublicationParagraph(TraceReviewContent.VerificationSummary(package)),
                Table(
                    TraceReviewContent.VerificationHeaders(),
                    TraceReviewContent.VerificationRows(package),
                    [3, 2, 2, 2, 3, 4],
                    "Declared and latest observed"))
        };

        var coverage = TraceReviewContent.Coverage(package);
        sections.Add(Section(
            "Test coverage",
            "Requirements counted by the result their verification tests recorded. This page lists facts only; no score, ranking or gate is applied.",
            true,
            new TracePublicationParagraph(TraceReviewContent.CoverageSummary(coverage)),
            Table(
                ["Requirement", "State", "Verification tests"],
                TraceReviewContent.CoverageRows(package),
                [3, 2, 6],
                "Requirements")));
        sections.Add(Section(
            "Requirement confirmation records",
            $"{ReqGenExport.Summary(package.Confirmations)}. Records are read from .polypane/trace/reqgen " +
            "at export time; the frozen baseline stays the source of the requirement text. A requirement " +
            "without a record is listed as such and is never treated as confirmed.",
            true,
            new TracePublicationParagraph(ReqGenExport.Summary(package.Confirmations)),
            Table(
                ReqGenExport.Headers,
                ReqGenExport.Cells(package.Confirmations),
                [3, 1, 2, 3, 2, 3, 3, 3, 1, 1, 4],
                "Requirements and their confirmation")));
        sections.Add(Section(
            "Managed documents",
            string.Empty,
            true,
            Table(
                ["ID", "Kind", "Title", "Version", "Status", "Owner", "Approved by", "Links"],
                TraceReviewContent.DocumentRows(package),
                [2, 1, 3, 1, 2, 2, 2, 3])));
        sections.Add(Section(
            "Trace items",
            string.Empty,
            true,
            Table(
                ["ID", "Kind", "Title", "Process", "Owner", "Status", "Verification", "Revision", "Outgoing links"],
                TraceReviewContent.ItemRows(package),
                [2, 3, 3, 2, 2, 2, 2, 2, 4])));
        sections.Add(Section(
            "Trace links",
            string.Empty,
            true,
            Table(
                ["From", "Relation", "To", "Status", "Provenance"],
                TraceReviewContent.LinkRows(package),
                [3, 2, 3, 2, 2])));
        sections.Add(Section(
            "Coverage scope",
            TraceReviewEvidence.ScopeStatement(),
            true,
            Table(
                TraceReviewEvidence.ScopeHeaders(),
                TraceReviewEvidence.ScopeRows(package),
                [2, 2, 1, 1, 1])));
        sections.Add(Section(
            "Trace gaps",
            "One row per process-rule gap with the owner and expected relation. No severity or score is assigned.",
            true,
            Table(
                TraceReviewEvidence.GapHeaders(),
                TraceReviewEvidence.GapRows(package),
                [2, 3, 3, 2, 2, 2, 2, 5])));
        sections.Add(Section(
            "Link evidence",
            "Every link cites its declaration and both endpoints' file:line locations in the frozen Markdown.",
            true,
            Table(
                TraceReviewEvidence.EvidenceHeaders(),
                TraceReviewEvidence.EvidenceRows(package),
                [2, 2, 2, 2, 2, 3, 3, 3])));
        sections.Add(Section(
            "Trace chains",
            string.Empty,
            true,
            Table(
                ["Requirement", "Design", "Code", "Verification tests", "Breaks"],
                TraceReviewContent.ChainRows(package),
                [3, 5, 4, 5, 5])));
        sections.Add(Section(
            "Traceability matrix",
            "Rows are items and columns are the engineering processes. Cells record facts and gaps; no score is computed.",
            true,
            Table(
                TraceReviewContent.MatrixHeaders(),
                TraceReviewContent.MatrixRows(package),
                MatrixWeights(),
                matrix: true)));

        if (package.Reviews.Count > 0)
        {
            var reviewElements = new List<TracePublicationElement>();
            foreach (var review in package.Reviews)
            {
                reviewElements.Add(new TracePublicationHeading(review.Title, 3));
                reviewElements.Add(Table(
                    ["Field", "Value"],
                    TraceReviewContent.ReviewMetadata(review)
                        .Select(item => (IReadOnlyList<string>)[item.Label, item.Value])
                        .ToList(),
                    [1, 5]));
                reviewElements.Add(Table(
                    ["Time", "Author", "Item", "Kind", "Text"],
                    TraceReviewContent.ReviewCommentRows(review),
                    [2, 2, 2, 2, 5],
                    "Comments"));
            }

            sections.Add(Section(
                "Reviews",
                "Closed review sessions anchored to this baseline. Conclusions are records, not signatures.",
                true,
                [.. reviewElements]));
        }

        if (package.SourceDocuments.Count > 0)
        {
            var sourceElements = new List<TracePublicationElement>();
            foreach (var source in package.SourceDocuments)
            {
                sourceElements.Add(new TracePublicationHeading(source.Title, 3));
                sourceElements.Add(new TracePublicationParagraph(
                    $"{source.RelativePath} · items: {string.Join(", ", source.ItemIds)}"));
                sourceElements.Add(new TracePublicationMarkdown(
                    TraceMarkdownPublication.Parse(source.Markdown, source.RelativePath, package.ProjectRoot)));
            }

            sections.Add(Section(
                "Source documents",
                "Formal narrative rendered from the frozen Markdown. Managed JSON declarations are presented only in structured tables.",
                false,
                [.. sourceElements]));
        }

        sections.Add(Section(
            "Declaration sources",
            "Frozen item, document and link declarations with their Markdown file:line locations.",
            true,
            Table(
                ["Declaration", "Kind", "Source", "Revision"],
                DeclarationSourceRows(package),
                [4, 2, 3, 3])));

        return new TracePublicationDocument
        {
            ProjectName = package.ProjectName,
            CoverTitle = coverTitle,
            DocumentNumber = documentNumber,
            Version = version,
            PublicationDate = publicationDate,
            ApprovalSummary = package.ApprovalSummary,
            BaselineId = package.Baseline.BaselineId,
            SourceRevision = package.Baseline.SourceRevision,
            Logo = string.IsNullOrWhiteSpace(publication.LogoPath)
                ? null
                : TraceMarkdownPublication.LoadImage(
                    publication.LogoPath,
                    "Organization logo",
                    string.Empty,
                    package.ProjectRoot),
            Metadata = metadata,
            Sections = sections
        };
    }

    private static TracePublicationSection Section(
        string title,
        string note,
        bool landscape,
        params TracePublicationElement[] elements) => new(title, note, landscape, elements);

    private static TracePublicationTable Table(
        IReadOnlyList<string> headers,
        IReadOnlyList<IReadOnlyList<string>> rows,
        IReadOnlyList<float> weights,
        string? title = null,
        bool matrix = false) => new(headers, rows, weights, title, matrix);

    private static IReadOnlyList<float> MatrixWeights()
    {
        var weights = new List<float> { 2, 2, 3 };
        weights.AddRange(Enumerable.Repeat(1F, TraceProcessValues.All.Count));
        weights.Add(2);
        weights.Add(1);
        return weights;
    }

    private static IReadOnlyList<IReadOnlyList<string>> DeclarationSourceRows(TraceReviewPackage package)
    {
        var rows = new List<IReadOnlyList<string>>();
        var nodes = package.Baseline.Nodes.ToDictionary(node => TraceIdentity.CreateKey(node.Id), StringComparer.Ordinal);
        rows.AddRange(package.Baseline.Nodes
            .OrderBy(node => node.Id, StringComparer.Ordinal)
            .Select(node => (IReadOnlyList<string>)
            [
                node.Id,
                "Item",
                Source(package, node.Source),
                node.Revision
            ]));
        rows.AddRange(package.Baseline.Documents
            .OrderBy(document => document.Id, StringComparer.Ordinal)
            .Select(document => (IReadOnlyList<string>)
            [
                document.Id,
                "Document",
                Source(package, document.Source),
                document.Revision
            ]));
        rows.AddRange(package.Baseline.Relations
            .OrderBy(relation => relation.From, StringComparer.Ordinal)
            .ThenBy(relation => relation.To, StringComparer.Ordinal)
            .Select(relation => (IReadOnlyList<string>)
            [
                relation.Describe(),
                "Link",
                nodes.TryGetValue(TraceIdentity.CreateKey(relation.From), out var from)
                    ? Source(package, from.Source)
                    : "(not in baseline)",
                nodes.TryGetValue(TraceIdentity.CreateKey(relation.To), out var to)
                    ? $"{from?.Revision ?? "?"} → {to.Revision}"
                    : $"{from?.Revision ?? "?"} → ?"
            ]));
        return rows;
    }

    private static string Source(TraceReviewPackage package, TraceSourceLocation location)
    {
        var path = location.FilePath;
        if (Path.IsPathRooted(path) && package.ProjectRoot.Length > 0)
        {
            var relative = Path.GetRelativePath(package.ProjectRoot, path);
            path = relative.StartsWith("..", StringComparison.Ordinal)
                ? Path.GetFileName(path)
                : relative;
        }
        else if (Path.IsPathRooted(path))
        {
            path = Path.GetFileName(path);
        }

        return $"{path.Replace(Path.DirectorySeparatorChar, '/')}:{location.Line}";
    }
}
