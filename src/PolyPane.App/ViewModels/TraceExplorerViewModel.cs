using System.Collections.ObjectModel;
using System.Security.Cryptography;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DocumentFormat.OpenXml.Packaging;
using PolyPane.App.Services;
using PolyPane.Core.Team;
using PolyPane.Core.Traceability;
using PolyPane.Core.Traceability.Relay;

namespace PolyPane.App.ViewModels;

/// <summary>How the DOCUMENT panel presents the selected file.</summary>
public enum DocumentViewMode
{
    Rendered,
    Module,
    Source,
    Rich
}

public sealed partial class TraceExplorerViewModel : ObservableObject
{
    private const string AllProcesses = "All processes";

    private readonly Func<string> _getActivePath;
    private readonly Func<string, Task> _openSource;
    private readonly Action<string> _reportStatus;
    private readonly Func<Task<string?>> _pickFolder;
    private readonly Func<string, Task<string?>> _pickImportFile;
    private readonly Func<string, Task<string?>> _pickImage;
    private readonly Func<string, Task<string?>> _pickExcelTemplate;
    private readonly Func<string, string, string, Task<bool>> _confirm;
    private readonly Func<string, string, Task<RequirementSessionOutcome?>> _requirementSession;
    private readonly Func<string, string, ReqGenSlots, string, Task<ReqGenConfirmResult?>> _requirementReconfirm;
    private readonly GitSession? _git;
    private readonly Func<string, CancellationToken, Task<IAiAssistant?>> _aiAssistantFactory;
    private readonly Func<AiSettingsDraft, Task<AiSettingsDraft?>> _configureAi;
    private readonly Func<string, IAiKeyStore> _aiKeyStoreFactory;
    private IAiAssistant? _aiAssistant;
    private AiProjectConfig? _aiConfig;
    private readonly AiConversation _aiConversation = new();
    private CancellationTokenSource? _aiCancellation;
    private AiProposal? _pendingAiProposal;
    private string _pendingAiProposalPath = string.Empty;
    private string _pendingAiProposalHash = string.Empty;
    private string _pendingAiProseHash = string.Empty;
    private string _pendingAiDocumentId = string.Empty;
    private string _aiContextRoot = string.Empty;
    private readonly Dictionary<string, TraceNodeViewModel> _nodesById = new(StringComparer.Ordinal);
    private readonly Dictionary<string, TraceDocumentRowViewModel> _documentRowsById = new(StringComparer.Ordinal);
    private TraceGraph _graph = TraceGraph.Empty;
    private IReadOnlyList<TraceTableRow> _tableSource = [];
    private TraceAssuranceReport _assurance = TraceAssurance.Assess(TraceGraph.Empty);
    private TraceBaseline? _baseline;
    private IReadOnlyList<TraceEvidenceCatalogEntry> _evidenceEntries = [];
    private IReadOnlyList<SupDocument> _documents = [];
    private string _scannedRoot = string.Empty;
    private string _lastSavedRevision = string.Empty;
    private string _lastScanRevision = string.Empty;
    private CancellationTokenSource? _scanCancellation;
    private CancellationTokenSource? _documentCancellation;
    private IReadOnlyList<TraceLinkDecision> _decisions = [];
    private TraceLinkDecisionStore? _decisionStore;
    private TraceNodeViewModel? _selectedNode;
    private TraceDocumentRowViewModel? _selectedDocumentRow;
    private TraceImportResult? _importResult;
    private string _importRoot = string.Empty;
    private string _importSourcePath = string.Empty;
    private IReadOnlyList<TraceChainRowViewModel> _chainRowsAll = [];
    private IReadOnlyList<ProcessEvidenceRowViewModel> _allProcessEvidenceRows = [];
    private IReadOnlyList<string> _evidenceAreas = [AllEvidenceAreas];

    private const string AllEvidenceAreas = "All areas";
    private const string AllEvidenceStates = "All states";
    private const string DocumentsGroupName = "Documents";

    [ObservableProperty]
    private string _projectPath = "No folder selected";

    [ObservableProperty]
    private string _summaryText = "Scan a folder to build the trace graph.";

    [ObservableProperty]
    private string _revisionText = string.Empty;

    [ObservableProperty]
    private string _statusText = string.Empty;

    [ObservableProperty]
    private bool _isScanning;

    [ObservableProperty]
    private bool _isEmpty = true;

    [ObservableProperty]
    private string _emptyMessage = "Scan a folder to find polypane trace blocks.";

    [ObservableProperty]
    private string _emptyTitle = "Open a project folder";

    [ObservableProperty]
    private string _nextStepText = string.Empty;

    [ObservableProperty]
    private bool _hasNextStep;

    [ObservableProperty]
    private bool _isGlossaryExpanded;

    [ObservableProperty]
    private bool _isAssessExpanded = true;

    [ObservableProperty]
    private bool _isDeliverExpanded;

    [ObservableProperty]
    private bool _isConnectExpanded;

    [ObservableProperty]
    private bool _isActivityExpanded;

    public string ConnectStatusText =>
        !string.IsNullOrWhiteSpace(FeishuStatusText) ? FeishuStatusText :
        !string.IsNullOrWhiteSpace(GitLabStatusText) ? GitLabStatusText :
        !string.IsNullOrWhiteSpace(TeamStatusText) ? TeamStatusText :
        "No connector status yet.";

    public string DeliverStatusText => $"{BaselineTitle} · {ExportTitle}";

    public IReadOnlyList<TraceGlossaryEntry> GlossaryEntries => TraceGlossary.Entries;

    public ObservableCollection<WelcomeStepViewModel> WelcomeSteps { get; } = [];

    [ObservableProperty]
    private string _selectionTitle = "No item selected";

    [ObservableProperty]
    private string _selectionKind = string.Empty;

    [ObservableProperty]
    private string _selectionDetails = string.Empty;

    [ObservableProperty]
    private string _selectionState = string.Empty;

    [ObservableProperty]
    private bool _hasSelection;

    [ObservableProperty]
    private string _upstreamHeader = "Upstream (0)";

    [ObservableProperty]
    private bool _hasUpstream;

    [ObservableProperty]
    private string _downstreamHeader = "Downstream (0)";

    [ObservableProperty]
    private bool _hasDownstream;

    [ObservableProperty]
    private string _diagnosticsHeader = "Diagnostics (0)";

    [ObservableProperty]
    private bool _hasDiagnostics;

    [ObservableProperty]
    private string _gapsHeader = "Gaps (0)";

    [ObservableProperty]
    private bool _hasGaps;

    [ObservableProperty]
    private bool _hasChain;

    [ObservableProperty]
    private string _chainHeader = "Chain (0)";

    [ObservableProperty]
    private string _chainSummary = "Select a requirement to see its design, code and test chain.";

    [ObservableProperty]
    private bool _hasChainBreaks;

    [ObservableProperty]
    private bool _chainOnlyBreaks;

    [ObservableProperty]
    private string _assuranceSummary = "No assessment yet.";

    [ObservableProperty]
    private bool _hasAssessments;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DeliverStatusText))]
    private string _baselineTitle = "No frozen baseline";

    [ObservableProperty]
    private string _baselineDetails = "Freeze the current graph to compare later changes.";

    [ObservableProperty]
    private string _baselineStatusText = string.Empty;

    [ObservableProperty]
    private bool _exportHtml = true;

    [ObservableProperty]
    private bool _exportDocx = true;

    [ObservableProperty]
    private bool _exportXlsx = true;

    [ObservableProperty]
    private bool _exportPdf = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DeliverStatusText))]
    private string _exportTitle = "No review package exported";

    [ObservableProperty]
    private string _exportStatusText = "Select formats, then export the frozen baseline.";

    [ObservableProperty]
    private string _exportPathText = string.Empty;

    [ObservableProperty]
    private bool _hasExport;

    [ObservableProperty]
    private string _templateExportTitle = "No template export yet";

    [ObservableProperty]
    private string _templateExportStatus = "Pick an .xlsx template to fill with the current graph.";

    [ObservableProperty]
    private string _templateExportPath = string.Empty;

    [ObservableProperty]
    private bool _hasTemplateExport;

    [ObservableProperty]
    private string _impactHeader = "Impact (0)";

    [ObservableProperty]
    private string _impactSummary = string.Empty;

    [ObservableProperty]
    private bool _hasImpacts;

    [ObservableProperty]
    private string _impactExportText = string.Empty;

    [ObservableProperty]
    private string _impactPathText = string.Empty;

    [ObservableProperty]
    private bool _hasImpactExport;

    private TraceGraph? _impactGraph;
    private TraceGraph? _impactSourceGraph;

    private IReadOnlyList<TraceBaseline> _baselineOptions = [];
    private TraceBaselineDiff? _baselineDiff;
    private bool _auditUnavailable;
    private TraceRuleConfiguration _ruleConfiguration = TraceRuleConfiguration.Default;
    private TraceGraph? _ruleSourceGraph;

    [ObservableProperty]
    private bool _isBaselineDiffVisible;

    [ObservableProperty]
    private string _baselineDiffHeader = "Baseline diff (0)";

    [ObservableProperty]
    private string _baselineDiffSummary = string.Empty;

    [ObservableProperty]
    private TraceBaselineOptionViewModel? _selectedDiffLeft;

    [ObservableProperty]
    private TraceBaselineOptionViewModel? _selectedDiffRight;

    [ObservableProperty]
    private string _diffExportText = string.Empty;

    [ObservableProperty]
    private string _diffPathText = string.Empty;

    [ObservableProperty]
    private bool _hasDiffExport;

    [ObservableProperty]
    private string _auditStatusText = "No activity recorded yet.";

    [ObservableProperty]
    private string _auditTrendText = string.Empty;

    [ObservableProperty]
    private bool _hasAuditEntries;

    [ObservableProperty]
    private string _ruleSummary = "Rules not loaded";

    [ObservableProperty]
    private string _ruleStatusText = "Built-in ASPICE rule set.";

    [ObservableProperty]
    private string _reqifTitle = "No ReqIF export yet";

    [ObservableProperty]
    private string _reqifStatusText = "Freeze a baseline before exporting the ReqIF exchange file.";

    [ObservableProperty]
    private string _reqifPathText = string.Empty;

    [ObservableProperty]
    private bool _hasReqifExport;

    [ObservableProperty]
    private string _documentsHeader = "DOCUMENTS (0)";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsDocumentsView))]
    private bool _isKnowledgeView;

    [ObservableProperty]
    private string _knowledgeFilter = string.Empty;

    [ObservableProperty]
    private string _knowledgeSummary = "No knowledge pages.";

    [ObservableProperty]
    private string _knowledgeIndexText = string.Empty;

    [ObservableProperty]
    private bool _hasKnowledgePages;

    public bool IsDocumentsView => !IsKnowledgeView;

    [ObservableProperty]
    private string _documentSummary = "No managed documents.";

    [ObservableProperty]
    private string _documentStatusText = string.Empty;

    [ObservableProperty]
    private bool _hasDocuments;

    private SupDocumentViewModel? _selectedDocument;

    [ObservableProperty]
    private bool _hasSelectedDocument;

    [ObservableProperty]
    private string _documentLifecycleStatus = string.Empty;

    [ObservableProperty]
    private string _documentLifecycleMessage = string.Empty;

    [ObservableProperty]
    private bool _hasDocumentLifecycleMessage;

    [ObservableProperty]
    private string _lifecycleActor = string.Empty;

    [ObservableProperty]
    private string _lifecycleApprovalId = string.Empty;

    [ObservableProperty]
    private string _lifecycleApprovedAt = string.Empty;

    [ObservableProperty]
    private string _documentDiffSummary = string.Empty;

    [ObservableProperty]
    private string _documentDiffText = string.Empty;

    [ObservableProperty]
    private bool _hasDocumentDiff;

    [ObservableProperty]
    private EvidenceTemplateOption? _selectedEvidenceTemplate;

    [ObservableProperty]
    private string _evidenceDraftId = string.Empty;

    public string DocumentLifecycleNotice => SupDocumentLifecycle.LocalApprovalNotice;

    public ObservableCollection<EvidenceTemplateOption> EvidenceTemplateOptions { get; } = [];

    public SupDocumentViewModel? SelectedDocument
    {
        get => _selectedDocument;
        private set
        {
            if (SetProperty(ref _selectedDocument, value))
            {
                HasSelectedDocument = value is not null;
                RefreshSelectedDocument();
                SyncDocumentRowSelection();
            }
        }
    }

    [ObservableProperty]
    private string _configurationText = string.Empty;

    /// <summary>Result of checking the newest approval signature against the bytes on disk.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSignatureStatus))]
    private string _signatureStatusText = string.Empty;

    public bool HasSignatureStatus => !string.IsNullOrWhiteSpace(SignatureStatusText);

    /// <summary>
    /// Requirement confirmation is the one fact a reviewer cannot infer from the item itself: a
    /// requirement can be complete, linked and still be unconfirmed, or confirmed in a way nobody can
    /// prove. Shown only for requirement kinds, recomputed on every selection.
    /// </summary>
    [ObservableProperty]
    private bool _hasRequirementConfirmation;

    [ObservableProperty]
    private string _requirementConfirmationStatus = string.Empty;

    [ObservableProperty]
    private string _requirementConfirmationDetail = string.Empty;

    /// <summary>
    /// Lines added or removed since the confirmed version, rendered from the stored snapshot. Empty
    /// when the text still matches or when the record predates snapshots.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasRequirementConfirmationDiff))]
    private string _requirementConfirmationDiff = string.Empty;

    public bool HasRequirementConfirmationDiff => RequirementConfirmationDiff.Length > 0;

    [ObservableProperty]
    private string _evidenceTitle = "No evidence package built";

    [ObservableProperty]
    private string _evidenceStatusText = string.Empty;

    [ObservableProperty]
    private string _referencesHeader = "References (0)";

    [ObservableProperty]
    private bool _hasReferences;

    [ObservableProperty]
    private string _documentTitle = string.Empty;

    [ObservableProperty]
    private string _documentReadStatus = string.Empty;

    [ObservableProperty]
    private bool _hasDocument;

    [ObservableProperty]
    private int _documentFocusLine = 1;

    [ObservableProperty]
    private string _documentMarkdown = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsRenderedDocument))]
    [NotifyPropertyChangedFor(nameof(IsModuleDocument))]
    [NotifyPropertyChangedFor(nameof(IsSourceDocument))]
    [NotifyPropertyChangedFor(nameof(IsRichDocument))]
    [NotifyPropertyChangedFor(nameof(ShowSourceList))]
    private DocumentViewMode _documentMode = DocumentViewMode.Rendered;

    [ObservableProperty]
    private string _documentSourceText = string.Empty;

    [ObservableProperty]
    private bool _isDocumentEditing;

    [ObservableProperty]
    private bool _isDocumentDirty;

    [ObservableProperty]
    private string _documentEditStatus = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDocumentBlockStatus))]
    private string _documentBlockStatus = string.Empty;

    [ObservableProperty]
    private bool _documentBlockStatusIsError;

    [ObservableProperty]
    private string _documentModuleSummary = "No objects in this document.";

    public bool IsRenderedDocument => DocumentMode == DocumentViewMode.Rendered;

    public bool IsModuleDocument => DocumentMode == DocumentViewMode.Module;

    public bool IsSourceDocument => DocumentMode == DocumentViewMode.Source;

    public bool IsRichDocument => DocumentMode == DocumentViewMode.Rich;

    /// <summary>Rich mode only appears where the platform ships an embedded WebView.</summary>
    public bool CanUseRichDocument => WebViewSupport.IsAvailable;

    public bool HasDocumentBlockStatus => DocumentBlockStatus.Length > 0;

    /// <summary>The read-only source list is replaced by the editor while editing.</summary>
    public bool ShowSourceList => IsSourceDocument && !IsDocumentEditing;

    public bool CanEditDocument => HasDocument;

    public bool CanSaveDocument => IsDocumentEditing && IsDocumentDirty && _documentPath.Length > 0;

    /// <summary>Folder of the displayed document, used to resolve relative image paths.</summary>
    public string DocumentDirectory =>
        _documentPath.Length == 0 ? string.Empty : Path.GetDirectoryName(_documentPath) ?? string.Empty;

    private string _documentOriginalText = string.Empty;
    private string _documentFingerprint = string.Empty;
    private string _documentNewline = TraceMarkdownDraft.LineFeed;
    private string _documentPath = string.Empty;
    private bool _documentHasBom;

    private AssuranceViewMode _assuranceView = AssuranceViewMode.VModel;
    private double _splitRatio = 0.38;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ConnectStatusText))]
    private string _teamStatusText = "Team server not configured.";

    [ObservableProperty]
    private string _teamSummaryText = "Set POLYPANE_TEAM_SERVER to push a read-only snapshot.";

    [ObservableProperty]
    private string _teamResultText = string.Empty;

    [ObservableProperty]
    private bool _hasTeam;

    [ObservableProperty]
    private bool _isTeamPushing;

    [ObservableProperty]
    private string _teamPushLabel = "Push snapshot";

    private DateTimeOffset? _lastTeamPushAt;
    private string _lastTeamPushRevision = string.Empty;
    private int _lastTeamPushNodes;
    private TeamRole _teamRole = TeamRole.Admin;
    private IReadOnlyList<ApprovalRequest> _approvals = [];

    public bool HasTeamResult => TeamResultText.Length > 0;

    partial void OnTeamResultTextChanged(string value) => OnPropertyChanged(nameof(HasTeamResult));

    [ObservableProperty]
    private string _teamRoleText = "Role: admin (POLYPANE_TEAM_ROLE)";

    [ObservableProperty]
    private string _approvalSummaryText = "Refresh to read the approval requests of this project.";

    [ObservableProperty]
    private bool _hasApprovals;

    [ObservableProperty]
    private bool _isApprovalBusy;

    [ObservableProperty]
    private string _approvalResultText = string.Empty;

    public bool HasApprovalResult => ApprovalResultText.Length > 0;

    partial void OnApprovalResultTextChanged(string value) => OnPropertyChanged(nameof(HasApprovalResult));

    public ObservableCollection<TraceApprovalRowViewModel> ApprovalRows { get; } = [];

    public TraceExplorerViewModel(
        Func<string> getActivePath,
        Func<string, Task> openSource,
        Action<string> reportStatus,
        Func<Task<string?>>? pickFolder = null,
        Func<string, Task<string?>>? pickImportFile = null,
        Func<string, Task<string?>>? pickExcelTemplate = null,
        Func<string, CancellationToken, Task<IAiAssistant?>>? aiAssistantFactory = null,
        Func<AiSettingsDraft, Task<AiSettingsDraft?>>? configureAi = null,
        Func<string, IAiKeyStore>? aiKeyStoreFactory = null,
        Func<string, Task<string?>>? pickImage = null,
        Func<string, string, string, Task<bool>>? confirm = null,
        GitSession? git = null,
        Func<string, string, Task<RequirementSessionOutcome?>>? requirementSession = null,
        Func<string, string, ReqGenSlots, string, Task<ReqGenConfirmResult?>>? requirementReconfirm = null)
    {
        _getActivePath = getActivePath;
        _openSource = openSource;
        _reportStatus = reportStatus;
        _git = git;
        if (_git is not null)
        {
            _git.StatusChanged += OnGitStatusChanged;
        }
        _pickFolder = pickFolder ?? (() => Task.FromResult<string?>(null));
        _pickImportFile = pickImportFile ?? (_ => Task.FromResult<string?>(null));
        _pickExcelTemplate = pickExcelTemplate ?? (_ => Task.FromResult<string?>(null));
        _pickImage = pickImage ?? (_ => Task.FromResult<string?>(null));
        _confirm = confirm ?? ((_, _, _) => Task.FromResult(true));
        _requirementSession = requirementSession ?? ((_, _) => Task.FromResult<RequirementSessionOutcome?>(null));
        _requirementReconfirm = requirementReconfirm ??
                                ((_, _, _, _) => Task.FromResult<ReqGenConfirmResult?>(null));
        _configureAi = configureAi ?? (_ => Task.FromResult<AiSettingsDraft?>(null));
        _aiKeyStoreFactory = aiKeyStoreFactory ?? AiKeyStores.CreateForProject;
        _aiAssistantFactory = aiAssistantFactory ??
                              (async (root, cancellationToken) =>
                                  await AiAssistant.CreateForProjectAsync(root, cancellationToken));
        WelcomeSteps.Add(new WelcomeStepViewModel(
            "1",
            "Open a project folder",
            "PolyPane only reads Markdown. Pick any folder and every polypane block inside becomes a trace item.",
            SelectProjectFolderCommand));
        WelcomeSteps.Add(new WelcomeStepViewModel(
            "2",
            "Try the sample project",
            "Writes polypane-demo with a full SYS.1 to SWE.6 chain and scans it.",
            CreateDemoCommand));
        WelcomeSteps.Add(new WelcomeStepViewModel(
            "3",
            "Bring your own table",
            "Import an Excel or Word template, review the mapping, then write it into Markdown.",
            ImportCommand));
        VModel = new VModelViewModel(
            SelectProcess,
            SelectNodeById,
            () => SelectedNode?.Id,
            SelectDocumentById,
            ExportGraphAsync);
        Coverage.EditLink = EditCoverageLinkAsync;
        Coverage.UndoEdit = UndoCoverageEditAsync;
        Coverage.UndoEditEntry = UndoCoverageEntryAsync;
        Coverage.EditLinks = EditCoverageLinksAsync;
        Coverage.UndoEditEntries = UndoCoverageEntriesAsync;

        TableKinds.Add(new TraceTableKindOption(null, "All kinds"));
        foreach (var kind in Enum.GetValues<TraceNodeKind>())
        {
            TableKinds.Add(new TraceTableKindOption(kind, TraceNodeViewModel.FormatKind(kind)));
        }

        SelectedTableKind = TableKinds[0];

        foreach (var template in OrganizationEvidenceTemplateCatalog.All)
        {
            EvidenceTemplateOptions.Add(new EvidenceTemplateOption(
                template.Id,
                $"{template.Title} · {template.Process}",
                template.Process,
                template.EvidenceType,
                template.FileName));
        }

        SelectedEvidenceTemplate = EvidenceTemplateOptions.FirstOrDefault();

        TableProcesses.Add(AllProcesses);
        foreach (var process in TraceProcessValues.All)
        {
            TableProcesses.Add(process);
            TemplateProcesses.Add(process);
        }

        foreach (var kind in Enum.GetValues<TraceNodeKind>())
        {
            if (TraceProcessRules.DefaultProcessFor(kind) is not null)
            {
                TemplateKinds.Add(new TraceTableKindOption(kind, TraceNodeViewModel.FormatKind(kind)));
            }
        }

        SelectedTemplateKind = TemplateKinds.First(option => option.Kind == TraceNodeKind.SystemRequirement);
        RebuildRuleRows();
        SelectedCommentKind = CommentKindOptions[0];
        SelectedOutcome = ReviewOutcomeOptions[0];
        RefreshTeamState();
    }

    public VModelViewModel VModel { get; }

    /// <summary>Prototype of the requirement-by-test matrix and its focused chain.</summary>
    public TraceTestCoverageViewModel Coverage { get; } = new();

    /// <summary>
    /// A pinned project root keeps the Process view on one folder while Files
    /// keeps navigating elsewhere. Empty means "follow the active folder".
    /// </summary>
    [ObservableProperty]
    private string _pinnedPath = string.Empty;

    public bool IsPinned => PinnedPath.Length > 0;

    public string ProjectName
    {
        get
        {
            var root = PinnedPath.Length > 0 ? PinnedPath : _scannedRoot;
            if (root.Length == 0)
            {
                return "No folder selected";
            }

            var name = Path.GetFileName(Path.TrimEndingDirectorySeparator(root));
            return name.Length > 0 ? name : root;
        }
    }

    /// <summary>
    /// The folder a manual scan or a switch to the Process view should use.
    /// </summary>
    public string ScanTarget => IsPinned ? PinnedPath : _getActivePath();

    /// <summary>
    /// The selected Process Assurance view. Grid keeps the original four-column
    /// assessment grid; the other modes are rendered by <see cref="Views.VModelView"/>.
    /// </summary>
    public AssuranceViewMode AssuranceView
    {
        get => _assuranceView;
        set
        {
            if (!SetProperty(ref _assuranceView, value))
            {
                return;
            }

            VModel.SetMode(value);
            OnPropertyChanged(nameof(ShowAssessmentViews));
            OnPropertyChanged(nameof(ShowAssessmentGrid));
            OnPropertyChanged(nameof(IsVModelSelected));
            OnPropertyChanged(nameof(IsMatrixSelected));
            OnPropertyChanged(nameof(IsDrillSelected));
            OnPropertyChanged(nameof(IsLinkSelected));
            OnPropertyChanged(nameof(IsGridSelected));
            OnPropertyChanged(nameof(IsTraceMatrixSelected));
            OnPropertyChanged(nameof(IsCoverageSelected));
            OnPropertyChanged(nameof(IsEvidenceSelected));
            OnPropertyChanged(nameof(IsGraphSelected));
            OnPropertyChanged(nameof(IsGalaxySelected));
        }
    }

    public bool ShowAssessmentViews => AssuranceView is not (AssuranceViewMode.Grid or AssuranceViewMode.Coverage or AssuranceViewMode.Evidence);

    private const double MinSplitRatio = 0.29;
    private const double MaxSplitRatio = 0.76;

    /// <summary>
    /// Share of the window width given to the left column (assessment and item list).
    /// The view writes it back after a splitter drag and applies it on load, so a
    /// widened item list survives a restart.
    /// </summary>
    public double SplitRatio
    {
        get => _splitRatio;
        set
        {
            var normalized = double.IsFinite(value)
                ? Math.Clamp(value, MinSplitRatio, MaxSplitRatio)
                : 0.38;
            SetProperty(ref _splitRatio, normalized);
        }
    }

    public bool ShowAssessmentGrid => AssuranceView == AssuranceViewMode.Grid;

    public bool IsVModelSelected => AssuranceView == AssuranceViewMode.VModel;

    public bool IsMatrixSelected => AssuranceView == AssuranceViewMode.Matrix;

    public bool IsDrillSelected => AssuranceView == AssuranceViewMode.Drill;

    public bool IsLinkSelected => AssuranceView == AssuranceViewMode.Link;

    public bool IsGridSelected => AssuranceView == AssuranceViewMode.Grid;

    public bool IsTraceMatrixSelected => AssuranceView == AssuranceViewMode.TraceMatrix;

    public bool IsCoverageSelected => AssuranceView == AssuranceViewMode.Coverage;

    public bool IsEvidenceSelected => AssuranceView == AssuranceViewMode.Evidence;

    public bool IsGraphSelected => AssuranceView == AssuranceViewMode.Graph;

    public bool IsGalaxySelected => AssuranceView == AssuranceViewMode.Galaxy;

    /// <summary>Available state filters for the Evidence mode.</summary>
    public IReadOnlyList<string> EvidenceStates { get; } =
        [AllEvidenceStates, "Available", "Needs review", "Missing", "Not applicable"];

    public IReadOnlyList<string> EvidenceAreas
    {
        get => _evidenceAreas;
        private set => SetProperty(ref _evidenceAreas, value);
    }

    [ObservableProperty]
    private string _selectedEvidenceState = AllEvidenceStates;

    [ObservableProperty]
    private string _selectedEvidenceArea = AllEvidenceAreas;

    [ObservableProperty]
    private string _evidenceSummaryText = "Scan a project to evaluate process evidence.";

    [ObservableProperty]
    private string _evidenceFirstGapText = string.Empty;

    [ObservableProperty]
    private bool _hasEvidenceFirstGap;

    [ObservableProperty]
    private bool _hasFilteredProcessEvidence;

    /// <summary>Filtered rows rendered by the Evidence mode.</summary>
    public ObservableCollection<ProcessEvidenceRowViewModel> ProcessEvidence { get; } = [];

    partial void OnSelectedEvidenceStateChanged(string value) => RefreshProcessEvidenceRows();

    partial void OnSelectedEvidenceAreaChanged(string value) => RefreshProcessEvidenceRows();

    partial void OnPinnedPathChanged(string value)
    {
        OnPropertyChanged(nameof(IsPinned));
        OnPropertyChanged(nameof(ScanTarget));
        OnPropertyChanged(nameof(ProjectName));
    }

    [RelayCommand]
    private async Task SelectProjectFolderAsync()
    {
        var picked = await _pickFolder();
        if (string.IsNullOrWhiteSpace(picked))
        {
            return;
        }

        PinnedPath = Path.GetFullPath(picked);
        await ScanAsync(PinnedPath);
    }

    [RelayCommand]
    private async Task FollowActiveFolderAsync()
    {
        PinnedPath = string.Empty;
        await ScanAsync(_getActivePath());
    }

    /// <summary>
    /// Records a reviewer decision for one link. Accepting pins the reviewed upstream
    /// revision, so a later edit to that item makes the link suspect again.
    /// </summary>
    private async Task DecideLinkAsync(TraceLinkViewModel? link, TraceLinkDecisionKind kind)
    {
        if (link is null || _decisionStore is null)
        {
            return;
        }

        var relation = link.Path.Relations[^1];
        var confirmed = kind == TraceLinkDecisionKind.Accepted &&
                        _graph.TryGetNode(relation.From, out var upstream)
            ? upstream.Revision
            : string.Empty;
        var decision = new TraceLinkDecision
        {
            From = relation.From,
            To = relation.To,
            Kind = relation.Kind,
            Decision = kind,
            ConfirmedRevision = confirmed,
            DecidedAt = DateTimeOffset.UtcNow
        };

        var key = TraceLinkDecision.CreateKey(decision.From, decision.To, decision.Kind);
        var decisions = _decisions
            .Where(existing => !string.Equals(
                TraceLinkDecision.CreateKey(existing.From, existing.To, existing.Kind), key, StringComparison.Ordinal))
            .Append(decision)
            .ToList();

        try
        {
            await _decisionStore.SaveAsync(decisions);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            StatusText = $"Link decision could not be saved: {exception.Message}";
            _reportStatus(StatusText);
            return;
        }

        _decisions = decisions;
        ApplyGraph(TraceLinkDecisions.Apply(_graph, _decisions));
        StatusText = kind == TraceLinkDecisionKind.Accepted
            ? $"Accepted {relation.Describe()} at revision {TraceNodeViewModel.ShortRevision(confirmed)}."
            : $"Retracted {relation.Describe()}.";
        _reportStatus(StatusText);
    }

    private void DecideLink(TraceLinkViewModel link, TraceLinkDecisionKind kind) =>
        _ = DecideLinkAsync(link, kind);

    /// <summary>Appends a <c>Related:</c> line for the selected item into its own document.</summary>
    [RelayCommand]
    private async Task AddLinkAsync()
    {
        if (_selectedNode is null || SelectedLinkTarget is null)
        {
            return;
        }

        var owner = _selectedNode;
        var target = SelectedLinkTarget;
        await EditDocumentAsync(
            owner.Node.Source.FilePath,
            text => TraceInlineReferenceEditor.Add(text, owner.Node.Source.Line, target.Id),
            $"Linked {owner.Id} to {target.Id}.");
    }

    private void RemoveReference(TraceReferenceViewModel reference) =>
        _ = RemoveReferenceAsync(reference);

    private async Task RemoveReferenceAsync(TraceReferenceViewModel reference)
    {
        var inline = reference.Reference;
        await EditDocumentAsync(
            inline.Source.FilePath,
            text => TraceInlineReferenceEditor.Remove(text, inline),
            $"Removed [[{inline.TargetId}]] from {Path.GetFileName(inline.Source.FilePath)}.");
    }

    /// <summary>
    /// Rewrites one Markdown document and rescans, so the graph, the rendered view and
    /// the line numbers all agree afterwards.
    /// </summary>
    private async Task EditDocumentAsync(
        string path,
        Func<string, string> transform,
        string message,
        string unchangedMessage = "That link is already recorded in the document.")
    {
        try
        {
            var original = await ReadTextAsync(path);
            var updated = transform(original.Text);
            if (string.Equals(updated, original.Text, StringComparison.Ordinal))
            {
                StatusText = unchangedMessage;
                return;
            }

            await File.WriteAllTextAsync(path, updated, new System.Text.UTF8Encoding(original.HasBom));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
                                             or InvalidOperationException)
        {
            StatusText = $"Document could not be written: {exception.Message}";
            _reportStatus(StatusText);
            return;
        }

        await ScanAsync(_scannedRoot);
        _reportStatus(message);
    }

    /// <summary>
    /// Returns the text, whether it carried a BOM, and the hash of the bytes it was decoded from. The
    /// hash is what lets a later write prove nobody changed the file in between.
    /// </summary>
    private static async Task<(string Text, bool HasBom, string Hash)> ReadTextAsync(string path)
    {
        var bytes = await File.ReadAllBytesAsync(path);
        var hasBom = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF;
        var offset = hasBom ? 3 : 0;
        return (
            new System.Text.UTF8Encoding(false).GetString(bytes, offset, bytes.Length - offset),
            hasBom,
            TraceWriteGuard.HashBytes(bytes));
    }

    [RelayCommand]
    private void SetAssuranceView(string? mode)
    {
        if (Enum.TryParse<AssuranceViewMode>(mode, ignoreCase: true, out var parsed))
        {
            AssuranceView = parsed;
        }
    }

    public string ItemsHeader => $"ITEMS ({TableRows.Count})";

    public string TableIdHeader => TableHeader("ID", TraceTableColumn.Id);

    public string TableKindHeader => TableHeader("KIND", TraceTableColumn.Kind);

    public string TableTitleHeader => TableHeader("TITLE", TraceTableColumn.Title);

    public string TableProcessHeader => TableHeader("PROCESS", TraceTableColumn.Process);

    public string TableOwnerHeader => TableHeader("OWNER", TraceTableColumn.Owner);

    public string TableStatusHeader => TableHeader("STATUS", TraceTableColumn.Status);

    public string TableResultHeader => TableHeader("RESULT", TraceTableColumn.Result);

    public string TableVerificationHeader => TableHeader("VERIFICATION", TraceTableColumn.Verification);

    [RelayCommand]
    private void SortTable(string? column)
    {
        if (!Enum.TryParse<TraceTableColumn>(column, ignoreCase: true, out var parsed))
        {
            return;
        }

        if (TableColumn == parsed)
        {
            TableDescending = !TableDescending;
            return;
        }

        TableColumn = parsed;
        TableDescending = false;
    }

    partial void OnTableSearchChanged(string value) => RefreshTable();

    partial void OnSelectedTableKindChanged(TraceTableKindOption? value) => RefreshTable();

    partial void OnSelectedTableProcessChanged(string value) => RefreshTable();

    partial void OnTableColumnChanged(TraceTableColumn value)
    {
        NotifyTableHeaders();
        RefreshTable();
    }

    partial void OnTableDescendingChanged(bool value)
    {
        NotifyTableHeaders();
        RefreshTable();
    }

    private string TableHeader(string label, TraceTableColumn column) =>
        TableColumn == column ? $"{label} {(TableDescending ? "▾" : "▴")}" : label;

    private void NotifyTableHeaders()
    {
        OnPropertyChanged(nameof(TableIdHeader));
        OnPropertyChanged(nameof(TableKindHeader));
        OnPropertyChanged(nameof(TableTitleHeader));
        OnPropertyChanged(nameof(TableProcessHeader));
        OnPropertyChanged(nameof(TableOwnerHeader));
        OnPropertyChanged(nameof(TableStatusHeader));
        OnPropertyChanged(nameof(TableResultHeader));
        OnPropertyChanged(nameof(TableVerificationHeader));
    }

    /// <summary>Re-applies the table filters and sorting to the current graph.</summary>
    private void RefreshTable()
    {
        var selectedId = _selectedNode?.Id;
        var rows = TraceTable.Apply(_tableSource, new TraceTableQuery
        {
            Search = TableSearch,
            Kind = SelectedTableKind?.Kind,
            Process = SelectedTableProcess == AllProcesses ? null : SelectedTableProcess,
            Column = TableColumn,
            Descending = TableDescending
        });

        var key = TraceIdentity.CreateKey(selectedId);
        TraceTableSync.Apply(
            TableRows,
            rows,
            row => row.Key,
            row => new TraceTableRowViewModel(row, SelectTableRow)
            {
                IsSelected = selectedId is not null && TraceIdentity.IsSameId(row.Id, selectedId)
            },
            (row, source) => row.Update(source));

        SyncSelectedTableRow(key);

        TableSummary = _tableSource.Count == 0
            ? "No items."
            : $"{rows.Count} of {_tableSource.Count} items";
        OnPropertyChanged(nameof(ItemsHeader));
    }

    /// <summary>Points the virtualized list selection at the row of the selected item.</summary>
    private void SyncSelectedTableRow(string selectedKey)
    {
        _syncingTableSelection = true;
        try
        {
            SelectedTableRow = selectedKey.Length == 0
                ? null
                : TableRows.FirstOrDefault(row => string.Equals(row.Key, selectedKey, StringComparison.Ordinal));
        }
        finally
        {
            _syncingTableSelection = false;
        }
    }

    partial void OnSelectedTableRowChanged(TraceTableRowViewModel? value)
    {
        if (_syncingTableSelection || value is null)
        {
            return;
        }

        SelectTableRow(value);
    }

    private void SelectTableRow(TraceTableRowViewModel row)
    {
        if (_nodesById.TryGetValue(TraceIdentity.CreateKey(row.Id), out var node))
        {
            SelectNode(node);
        }
    }

    /// <summary>Counts requirements against the results their verification tests recorded.</summary>
    private void RefreshCoverage(TraceGraph graph)
    {
        _coverage = TraceTestCoverage.Build(graph);
        CoverageSummary = _coverage.Total == 0
            ? "No requirement items to cover."
            : $"{_coverage.Covered} covered · {_coverage.Failed} failed · {_coverage.Blocked} blocked · " +
              $"{_coverage.NotRun} not run · {_coverage.Uncovered} uncovered";
        RebuildCoverageRows();
    }

    partial void OnCoverageOnlyUncoveredChanged(bool value) => RebuildCoverageRows();

    private void RebuildCoverageRows()
    {
        CoverageRows.Clear();
        foreach (var entry in _coverage.Entries)
        {
            if (CoverageOnlyUncovered && entry.State != TraceCoverageState.Uncovered)
            {
                continue;
            }

            CoverageRows.Add(new TraceCoverageRowViewModel(entry, LocateCoverage, _verificationLedger));
        }
    }

    private void LocateCoverage(TraceCoverageRowViewModel row)
    {
        if (_nodesById.TryGetValue(TraceIdentity.CreateKey(row.RequirementId), out var node))
        {
            SelectNode(node);
        }
    }

    private void RefreshVerificationRuns()
    {
        if (_scannedRoot.Length == 0)
        {
            _verificationRuns = [];
            _verificationLedger = TraceVerificationLedger.Empty;
            VerificationSummary = "No verification runs imported.";
            VerificationRows.Clear();
            return;
        }

        var catalog = TraceVerificationRunStore.Load(_scannedRoot);
        _verificationRuns = catalog.Runs;
        _verificationLedger = TraceVerificationLedger.Build(catalog.Runs, _scannedRoot);
        var anomalies = _verificationLedger.AnomalyCount;
        VerificationSummary = catalog.Runs.Count == 0
            ? catalog.Problems.Count == 0
                ? "No verification runs imported."
                : string.Join(" ", catalog.Problems)
            : $"{catalog.Runs.Count} observed run(s) · {_verificationLedger.LatestByTest.Count} test(s) have a latest result" +
              (anomalies > 0 ? $" · {anomalies} attachment or field anomaly(ies)" : string.Empty);
        if (catalog.Problems.Count > 0 && catalog.Runs.Count > 0)
        {
            VerificationSummary += " " + string.Join(" ", catalog.Problems);
        }

        VerificationRows.Clear();
        foreach (var row in TraceVerificationComparison.Rows(_graph, _verificationLedger))
        {
            VerificationRows.Add(new TraceObservedRowViewModel(row));
        }
    }

    [RelayCommand]
    private async Task PreviewVerificationImportAsync()
    {
        if (_scannedRoot.Length == 0)
        {
            VerificationStatusText = "Open a project folder before importing verification runs.";
            return;
        }

        var path = VerificationImportPath.Trim();
        if (path.Length == 0 || !File.Exists(path))
        {
            VerificationStatusText = "Enter the path to a local JSON file that exists.";
            return;
        }

        string json;
        try
        {
            json = await File.ReadAllTextAsync(path);
        }
        catch (IOException exception)
        {
            VerificationStatusText = $"Could not read the import: {exception.Message}";
            return;
        }

        var preview = TraceVerificationRunImport.Preview(json, _verificationRuns);
        _verificationImport = preview;
        HasVerificationImport = preview.Changes.Count > 0;
        var parts = new List<string>
        {
            $"{preview.Added} added",
            $"{preview.Updated} updated",
            $"{preview.Unchanged} unchanged",
            $"{preview.Conflicts} conflict(s)"
        };
        if (preview.Problems.Count > 0)
        {
            parts.Add(string.Join(" ", preview.Problems));
        }

        parts.Add(preview.HasChanges
            ? "Confirm to write the added rows; conflicts stay untouched."
            : "Nothing will be written.");
        VerificationStatusText = string.Join(" · ", parts);
    }

    [RelayCommand]
    private async Task ApplyVerificationImportAsync()
    {
        if (_scannedRoot.Length == 0 || _verificationImport is not { } preview || !preview.HasChanges)
        {
            return;
        }

        var runs = TraceVerificationRunImport.Apply(preview, _verificationRuns);
        try
        {
            await TraceVerificationRunStore.SaveAsync(_scannedRoot, runs);
        }
        catch (IOException exception)
        {
            VerificationStatusText = $"Could not save verification runs: {exception.Message}";
            return;
        }

        RefreshVerificationRuns();
        _verificationImport = null;
        HasVerificationImport = false;
        VerificationStatusText =
            $"Imported {preview.Added} new run(s) and {preview.Updated} update(s). " +
            "Declared results on trace items were not changed.";
        _reportStatus(VerificationStatusText);
        await TryAuditAsync(
            TraceAuditActions.VerificationImport,
            $"verification-runs-{DateTimeOffset.Now:yyyyMMdd-HHmmss}",
            $"{preview.Added} added · {preview.Updated} updated · {preview.Conflicts} conflict(s)");
        await RefreshAuditAsync();
    }

    [RelayCommand]
    private async Task ExportCoverageAsync()
    {
        if (_scannedRoot.Length == 0)
        {
            CoverageStatusText = "Scan a folder before exporting coverage.";
            return;
        }

        try
        {
            var directory = Path.Combine(_scannedRoot, "exports");
            Directory.CreateDirectory(directory);
            var path = Path.Combine(
                directory,
                $"{TraceCoverageExport.FileNamePrefix}{DateTimeOffset.Now:yyyyMMdd-HHmmss}.csv");
            await File.WriteAllTextAsync(
                path,
                TraceCoverageExport.RenderCsv(_coverage),
                new System.Text.UTF8Encoding(false));
            CoveragePathText = path;
            HasCoverageExport = true;
            CoverageStatusText = $"Exported {_coverage.Total} requirement row(s).";
            await TryAuditAsync(
                TraceAuditActions.CoverageExport,
                directory,
                $"{_baseline?.BaselineId ?? "no baseline"} · {_coverage.Covered} covered · " +
                $"{_coverage.Failed} failed · {_coverage.Blocked} blocked · {_coverage.NotRun} not run · " +
                $"{_coverage.Uncovered} uncovered");
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            CoverageStatusText = $"Coverage could not be exported: {exception.Message}";
        }
    }

    /// <summary>
    /// Writes the graph as it is currently drawn. It mirrors the Coverage export:
    /// a timestamped CSV under exports/ plus one audit entry, nothing else.
    /// </summary>
    private async Task<string> ExportGraphAsync(TraceKnowledgeMap map)
    {
        if (_scannedRoot.Length == 0)
        {
            return "Scan a folder before exporting the graph.";
        }

        try
        {
            var directory = Path.Combine(_scannedRoot, "exports");
            Directory.CreateDirectory(directory);
            var path = Path.Combine(
                directory,
                $"{TraceKnowledgeExport.FileNamePrefix}{DateTimeOffset.Now:yyyyMMdd-HHmmss}.csv");
            await File.WriteAllTextAsync(
                path,
                TraceKnowledgeExport.RenderCsv(map),
                new System.Text.UTF8Encoding(false));
            await TryAuditAsync(
                TraceAuditActions.GraphExport,
                directory,
                $"{_baseline?.BaselineId ?? "no baseline"} · {map.ItemCount} item(s) · " +
                $"{map.DocumentCount} document(s) · {map.GapCount} gap(s)");
            return $"Exported {map.Nodes.Count} node(s) to {Path.GetFileName(path)}.";
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return $"Graph could not be exported: {exception.Message}";
        }
    }

    partial void OnAuthoringModeChanged(string value)
    {
        OnPropertyChanged(nameof(IsAuthoring));
        OnPropertyChanged(nameof(IsItemTemplate));
        OnPropertyChanged(nameof(IsDocumentTemplate));
        OnPropertyChanged(nameof(AuthoringTitle));
        TemplateStatusText = string.Empty;
        OnPropertyChanged(nameof(CanCreateFromTemplate));
        UpdateTemplatePath();
    }

    partial void OnTemplateIdChanged(string value)
    {
        UpdateTemplatePath();
        OnPropertyChanged(nameof(IsTemplateIdDuplicate));
        OnPropertyChanged(nameof(TemplateIdWarning));
        OnPropertyChanged(nameof(CanCreateFromTemplate));
    }

    partial void OnSelectedTemplateProcessChanged(string value) => UpdateTemplatePath();

    partial void OnSelectedTemplateKindChanged(TraceTableKindOption? value)
    {
        if (value?.Kind is { } kind && TraceProcessRules.DefaultProcessFor(kind) is { } process)
        {
            SelectedTemplateProcess = process;
        }

        UpdateTemplatePath();
    }

    private void UpdateTemplatePath()
    {
        if (!IsAuthoring || TemplateId.Trim().Length == 0)
        {
            TemplatePath = string.Empty;
            return;
        }

        try
        {
            TemplatePath = IsItemTemplate && SelectedTemplateKind?.Kind is { } kind
                ? TraceMarkdownTemplates.DefaultItemPath(new TraceItemTemplateRequest
                {
                    Id = TemplateId,
                    Kind = kind,
                    Title = TemplateTitle,
                    Process = SelectedTemplateProcess
                })
                : IsDocumentTemplate
                    ? TraceMarkdownTemplates.DefaultDocumentPath(new TraceDocumentTemplateRequest
                    {
                        Id = TemplateId,
                        Title = TemplateTitle,
                        Process = _authoringProcess
                    })
                    : string.Empty;
        }
        catch (ArgumentException)
        {
            TemplatePath = string.Empty;
        }
    }

    [RelayCommand]
    private void ShowItemTemplate()
    {
        var opening = AuthoringMode != "Item";
        AuthoringMode = opening ? "Item" : string.Empty;
        if (!opening)
        {
            return;
        }

        IsDeliverExpanded = true;
        _authoringProcess = CurrentAuthoringProcess();
        ApplyItemPrefill(_authoringProcess);
    }

    [RelayCommand]
    private void ShowDocumentTemplate()
    {
        var opening = AuthoringMode != "Document";
        AuthoringMode = opening ? "Document" : string.Empty;
        if (!opening)
        {
            return;
        }

        IsDeliverExpanded = true;
        _authoringProcess = CurrentAuthoringProcess();
        TemplateId = TraceIdSequence.NextDocumentId(
            _authoringProcess,
            _documents.Select(document => document.Id));
    }

    /// <summary>
    /// Fills the two fields a person cannot know offhand — the identifier and the file it lands
    /// in — from the selected module. The title stays empty: a generated title is noise, and the
    /// module already tells the reader where the item belongs.
    /// </summary>
    private void ApplyItemPrefill(string process)
    {
        if (process.Length > 0)
        {
            if (KindForProcess(process) is { } kind &&
                TemplateKinds.FirstOrDefault(option => option.Kind == kind) is { } option)
            {
                SelectedTemplateKind = option;
            }

            if (TemplateProcesses.Contains(process))
            {
                SelectedTemplateProcess = process;
            }
        }

        if (SelectedTemplateKind?.Kind is not { } selectedKind)
        {
            return;
        }

        var projectIds = _graph.Nodes.Select(node => node.Id).ToArray();
        var moduleIds = process.Length == 0
            ? projectIds
            : _graph.Nodes
                .Where(node => TraceProcessRules.EffectiveProcesses(node).Contains(process, StringComparer.Ordinal))
                .Select(node => node.Id)
                .ToArray();
        TemplateId = TraceIdSequence.NextItemId(selectedKind, moduleIds, projectIds);
    }

    /// <summary>The module the authoring card is filing into: the selection first, then the table filter.</summary>
    private string CurrentAuthoringProcess()
    {
        if (SelectedNode is { } node &&
            TraceProcessRules.EffectiveProcesses(node.Node).FirstOrDefault() is { } fromSelection)
        {
            return fromSelection;
        }

        return SelectedTableProcess == AllProcesses ? string.Empty : SelectedTableProcess;
    }

    /// <summary>Learns the kind from what the module already holds, then from the process rule.</summary>
    private TraceNodeKind? KindForProcess(string process)
    {
        var known = _graph.Nodes
            .Where(node => TraceProcessRules.EffectiveProcesses(node).Contains(process, StringComparer.Ordinal))
            .Select(node => (TraceNodeKind?)node.Kind)
            .FirstOrDefault();
        if (known is { } kind)
        {
            return kind;
        }

        return TraceProcessRules.All
            .FirstOrDefault(rule => rule.Process == process &&
                TraceProcessRules.DefaultProcessFor(rule.Kind) == process)
            ?.Kind;
    }

    [RelayCommand]
    private void CancelAuthoring() => AuthoringMode = string.Empty;

    [RelayCommand]
    private async Task AiDraftAsync()
    {
        if (!IsAuthoring || IsAiBusy)
        {
            return;
        }

        var root = _scannedRoot.Length > 0 ? _scannedRoot : _getActivePath();
        if (string.IsNullOrWhiteSpace(root))
        {
            TemplateStatusText = "Open a project folder before requesting an AI draft.";
            return;
        }

        if (!await EnsureAiConfiguredAsync(root) || _aiAssistant is not { } assistant)
        {
            return;
        }

        IsAiBusy = true;
        TemplateStatusText = string.Empty;
        AiStatusText = "Requesting an AI draft. No file written.";
        try
        {
            var result = await assistant.DraftAsync(new AiDraftRequest
            {
                Id = TemplateId.Trim(),
                Title = TemplateTitle.Trim(),
                ItemKind = IsItemTemplate ? SelectedTemplateKind?.Kind.ToString() ?? string.Empty : "ManagedDocument",
                Process = IsItemTemplate ? SelectedTemplateProcess : string.Empty,
                Owner = TemplateOwner.Trim(),
                Verification = SelectedTemplateVerification == "(not set)" ? string.Empty : SelectedTemplateVerification,
                ExistingBody = TemplateBody,
                Relations = DraftRelations(),
                EvidenceRequirements = DraftEvidenceRequirements()
            });
            if (!ReferenceEquals(_aiAssistant, assistant))
            {
                return;
            }

            TemplateBody = result.Markdown;
            AiStatusText =
                $"AI draft ready · {result.Model} · hash {ShortHash(result.ContentHash)} · No file written. " +
                "Review the text, then select Create Markdown.";
            await TryAuditAsync(
                TraceAuditActions.AiDraft,
                string.IsNullOrWhiteSpace(TemplateId) ? "authoring" : TemplateId.Trim(),
                $"{result.Model} · sha256:{result.ContentHash}");
            await RefreshAuditAsync();
        }
        catch (Exception exception) when (exception is AiApiException or HttpRequestException
                                             or InvalidOperationException or IOException
                                             or UnauthorizedAccessException or TaskCanceledException)
        {
            TemplateStatusText = $"AI draft failed: {exception.Message}";
            AiStatusText = "No file written.";
        }
        finally
        {
            IsAiBusy = false;
        }
    }

    [RelayCommand]
    private async Task AiReviewAsync()
    {
        if (SelectedDocument is not { } selected || IsAiBusy)
        {
            return;
        }

        if (_scannedRoot.Length == 0)
        {
            AiStatusText = "Open a project folder before requesting an AI review. No changes were written.";
            return;
        }

        if (!await EnsureAiConfiguredAsync(_scannedRoot) || _aiAssistant is not { } assistant)
        {
            return;
        }

        IsAiBusy = true;
        ClearAiReview();
        AiStatusText = "Requesting an AI review. No changes were written.";
        try
        {
            var document = selected.Document;
            var source = await ReadTextAsync(document.Source.FilePath);
            var relativePath = Path.GetRelativePath(_scannedRoot, document.Source.FilePath).Replace('\\', '/');
            var linkedIds = document.Links.ToHashSet(StringComparer.OrdinalIgnoreCase);
            var traceContext = _graph.Relations
                .Where(relation => linkedIds.Contains(relation.From) || linkedIds.Contains(relation.To))
                .Select(relation => relation.Describe())
                .Distinct(StringComparer.Ordinal)
                .Take(40)
                .ToArray();
            var result = await assistant.ReviewAsync(new AiReviewRequest
            {
                DocumentId = document.Id,
                Title = document.Title,
                RelativePath = relativePath,
                Markdown = source.Text,
                Status = document.Status.ToString(),
                Version = document.Version,
                Links = document.Links,
                TraceContext = traceContext
            });
            if (!ReferenceEquals(_aiAssistant, assistant))
            {
                return;
            }

            AiReviewSummary =
                $"{result.Findings.Count} AI finding(s) · {result.Model} · advisory only; " +
                "not rule diagnostics or an approval.";
            AiReviewText = result.Findings.Count == 0
                ? "No findings returned. This is not evidence of approval."
                : string.Join("\n\n", result.Findings.Select((finding, index) =>
                    $"{index + 1}. [{finding.Severity}] {finding.Location}\n" +
                    $"{finding.Message}\nSuggestion: {finding.Suggestion}"));
            HasAiReview = true;
            AiStatusText = "AI review complete. No changes were written.";
            await TryAuditAsync(
                TraceAuditActions.AiReview,
                document.Id,
                $"{result.Model} · sha256:{result.ContentHash} · {result.Findings.Count} finding(s)");
            await RefreshAuditAsync();
        }
        catch (Exception exception) when (exception is AiApiException or HttpRequestException
                                             or InvalidOperationException or IOException
                                             or UnauthorizedAccessException or TaskCanceledException)
        {
            AiStatusText = $"AI review failed: {exception.Message} No changes were written.";
        }
        finally
        {
            IsAiBusy = false;
        }
    }

    [RelayCommand]
    private void ShowAiPanel()
    {
        IsAiPanelOpen = true;
        AddCurrentAiContext();
        AiStatusText = HasAi
            ? "The model sees only the context labels above. Nothing is written without Apply."
            : $"AI is not available yet. {AiConfigError} Use Configure to add the endpoint and key.";
    }

    [RelayCommand]
    private async Task RecheckAiAsync()
    {
        if (ResolveAiRoot() is not { } root)
        {
            AiStatusText = "Open and scan a project folder first.";
            return;
        }

        IsAiBusy = true;
        try
        {
            await RefreshAiAsync(root, CancellationToken.None);
        }
        finally
        {
            IsAiBusy = false;
        }

        if (NeedsAiSetup)
        {
            AiStatusText = HasAi
                ? "No API key is stored yet. Finish the AI setup in the dialog."
                : $"AI is not available yet. {AiConfigError}";
            await ShowAiSettingsAsync(root);
            return;
        }

        AiStatusText = "AI is configured for this project. Ask a question or describe a change.";
    }

    [RelayCommand]
    private async Task ConfigureAiAsync()
    {
        if (ResolveAiRoot() is not { } root)
        {
            AiStatusText = "Open and scan a project folder first.";
            return;
        }

        await ShowAiSettingsAsync(root);
    }

    private string? ResolveAiRoot()
    {
        var root = _scannedRoot.Length > 0 ? _scannedRoot : _getActivePath();
        return string.IsNullOrWhiteSpace(root) ? null : root;
    }

    /// <summary>
    /// True when the endpoint or the key is missing. A loopback endpoint is exempt from the
    /// key because local model servers usually run without authentication.
    /// </summary>
    private bool NeedsAiSetup =>
        !HasAi || (!HasAiKey && (_aiConfig is null || !AiEndpoints.IsLoopback(_aiConfig)));

    private async Task ShowAiSettingsAsync(string root)
    {
        var current = _aiConfig ?? new AiProjectConfig();
        var draft = await _configureAi(new AiSettingsDraft
        {
            Provider = current.Provider,
            BaseUrl = current.BaseUrl,
            Model = current.Model,
            ApiKey = string.Empty,
            HasStoredKey = HasAiKey,
            KeyScope = await AiKeyStores.GetKeyScopeAsync(root, CancellationToken.None) ?? AiKeyScope.Project,
            StoredKeyReader = cancellationToken => _aiKeyStoreFactory(root).GetKeyAsync(cancellationToken)
        });
        if (draft is null)
        {
            return;
        }

        try
        {
            await AiProjectConfigStore.SaveAsync(root, new AiProjectConfig
            {
                Provider = draft.Provider,
                BaseUrl = draft.BaseUrl.Trim(),
                Model = draft.Model.Trim()
            });
            if (!string.IsNullOrWhiteSpace(draft.ApiKey))
            {
                try
                {
                    await SaveAiKeyAsync(root, draft);
                }
                catch (KeychainException exception)
                {
                    // The endpoint is saved, the credential is not. Saying so is the whole point:
                    // a keychain write must never look like it worked.
                    AiStatusText = $"The endpoint was saved, but the API key was not: {exception.Message}";
                    await RefreshAiAsync(root, CancellationToken.None);
                    return;
                }
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
                                             or InvalidOperationException or NotSupportedException)
        {
            AiStatusText = $"Saving the AI configuration failed: {exception.Message}";
            return;
        }

        await RefreshAiAsync(root, CancellationToken.None);
        AiStatusText = HasAi
            ? DescribeAiKeyLocation(draft.KeyScope)
            : $"AI configuration was saved to {AiSetupPath}, but it cannot be used yet. {AiConfigError}";
    }

    /// <summary>Writes the key to the slot the dialog asked for, without leaking it to disk when
    /// the user chose the session scope.</summary>
    private async Task SaveAiKeyAsync(string root, AiSettingsDraft draft)
    {
        if (draft.KeyScope == AiKeyScope.Session)
        {
            await new SessionAiKeyStore(root).SetKeyAsync(draft.ApiKey, AiKeyScope.Session, CancellationToken.None);
            return;
        }

        var store = _aiKeyStoreFactory(root);
        if (store is IAiKeyScopeStore scoped)
        {
            await scoped.SetKeyAsync(draft.ApiKey, draft.KeyScope, CancellationToken.None);
            return;
        }

        await store.SetKeyAsync(draft.ApiKey, CancellationToken.None);
    }

    private static string DescribeAiKeyLocation(AiKeyScope scope) => scope switch
    {
        AiKeyScope.Session =>
            "AI is configured for this project. The API key is kept in memory only and is forgotten when PolyPane closes.",
        AiKeyScope.Shared =>
            $"AI is configured for this project. The API key is kept in {AiKeyStores.DescribeProtection()} and shared by every project on this machine.",
        _ =>
            $"AI is configured for this project. The API key is kept in {AiKeyStores.DescribeProtection()}."
    };

    /// <summary>
    /// A quick entry never fails silently: when AI is not configured yet, the settings dialog
    /// opens first and the caller continues once an assistant is available.
    /// </summary>
    private async Task<bool> EnsureAiConfiguredAsync(string root)
    {
        // A stored endpoint without a key is a half-configured project: sending a prompt would
        // come back as a 401 from the service, so ask for the key first instead.
        if (_aiAssistant is not null && !NeedsAiKey)
        {
            return true;
        }

        if (NeedsAiKey)
        {
            AiStatusText = "No API key is stored yet. Finish the AI setup in the dialog.";
        }

        await ShowAiSettingsAsync(root);
        if (_aiAssistant is not null && !NeedsAiKey)
        {
            return true;
        }

        AiStatusText = HasAi
            ? "No API key is stored yet. Finish the AI setup in the dialog."
            : $"AI is not configured yet. {AiConfigError} Use Configure to add the endpoint and key.";
        return false;
    }

    /// <summary>
    /// An endpoint is configured but no key answers for it. A local model server is exempt,
    /// because it legitimately runs without credentials.
    /// </summary>
    private bool NeedsAiKey =>
        HasAi && !HasAiKey && _aiConfig is not null && !AiEndpoints.IsLoopback(_aiConfig);

    [RelayCommand]
    private void CloseAiPanel() => IsAiPanelOpen = false;

    /// <summary>
    /// Keeps an unpinned panel out of the way once the user works somewhere else. Pinned and
    /// busy panels are exempt: hiding mid-request would drop the answer out of sight.
    /// </summary>
    public void HideAiPanelOnBlur()
    {
        if (!IsAiPanelOpen || IsAiPinned || IsAiBusy)
        {
            return;
        }

        IsAiPanelOpen = false;
    }

    [RelayCommand]
    private void ShowAiAskMode() => IsAiProposeMode = false;

    [RelayCommand]
    private void ShowAiProposeMode() => IsAiProposeMode = true;

    [RelayCommand]
    private void ShowAiProposeChange()
    {
        if (!HasAi)
        {
            IsAiPanelOpen = true;
            AddCurrentAiContext();
            AiStatusText = $"AI is not available yet. {AiConfigError} Use Configure to add the endpoint and key.";
            return;
        }

        IsAiProposeMode = true;
        IsAiPanelOpen = true;
        AddCurrentAiContext();
        AiStatusText = "Describe the change. A proposal is written only after you Apply it.";
    }

    [RelayCommand]
    private void AddAiContext() => AddCurrentAiContext();

    [RelayCommand]
    private void RemoveAiContext(string? label)
    {
        if (string.IsNullOrWhiteSpace(label))
        {
            return;
        }

        var existing = AiContextLabels.FirstOrDefault(candidate =>
            string.Equals(candidate, label, StringComparison.OrdinalIgnoreCase));
        if (existing is not null)
        {
            AiContextLabels.Remove(existing);
        }
    }

    [RelayCommand]
    private void CancelAiRequest() => _aiCancellation?.Cancel();

    [RelayCommand]
    private void DiscardAiProposal()
    {
        ClearAiProposal();
        AiStatusText = "Proposal discarded. Nothing was written.";
    }

    [RelayCommand]
    private async Task SendAiPromptAsync()
    {
        // The chat entry point had no setup guard, so a project with an endpoint but no key
        // produced a raw 401 instead of asking for the key.
        if (ResolveAiRoot() is { } promptRoot && !await EnsureAiConfiguredAsync(promptRoot))
        {
            return;
        }

        if (!HasAi || IsAiBusy || _aiAssistant is not { } assistant)
        {
            return;
        }

        var prompt = AiPrompt.Trim();
        if (prompt.Length == 0)
        {
            AiStatusText = "Type a question or an instruction first.";
            return;
        }

        if (IsAiProposeMode)
        {
            await ProposeAiChangeAsync(assistant, prompt);
            return;
        }

        await AskAiAsync(assistant, prompt);
    }

    [RelayCommand]
    private async Task ApplyAiProposalAsync()
    {
        if (_pendingAiProposal is not { } proposal || IsAiBusy)
        {
            return;
        }

        var path = _pendingAiProposalPath;
        var documentId = _pendingAiDocumentId;
        var proposalHash = _pendingAiProposalHash;
        if (!IsWritableMarkdown(_scannedRoot, path))
        {
            AiStatusText = "This document can no longer be written. The proposal was not applied.";
            return;
        }

        IsAiBusy = true;
        try
        {
            var current = await ReadTextAsync(path);
            var updated = AiProposalText.Apply(current.Text, proposal, _pendingAiProseHash);
            var before = MarkdownTraceScanner.HashText(current.Text);
            var after = MarkdownTraceScanner.HashText(updated);
            if (!await WriteMarkdownAsync(path, updated, current.HasBom, current.Hash))
            {
                AiStatusText = "The file changed on disk while the proposal was applied; nothing was written.";
                _reportStatus(AiStatusText);
                return;
            }
            ClearAiProposal();
            AiStatusText =
                $"Applied {proposal.Edits.Count} edit(s) to {Path.GetFileName(path)}. " +
                "Declarations were not touched; the project was rescanned.";
            await ScanAsync(_scannedRoot);
            await TryAuditAsync(
                TraceAuditActions.AiApply,
                documentId,
                $"sha256:{before} -> sha256:{after} · {proposal.Edits.Count} edit(s) · proposal sha256:{proposalHash}");
            await RefreshAuditAsync();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
                                             or InvalidOperationException)
        {
            AiStatusText = $"Apply failed: {exception.Message}";
        }
        finally
        {
            IsAiBusy = false;
        }
    }

    private async Task AskAiAsync(IAiAssistant assistant, string prompt)
    {
        IsAiBusy = true;
        AiStatusText = string.Empty;
        var cancellation = new CancellationTokenSource();
        _aiCancellation = cancellation;
        try
        {
            var context = await BuildAiContextAsync(cancellation.Token);
            var history = _aiConversation.Build(prompt);
            AiMessages.Add(new AiChatMessageViewModel("You", prompt, isAssistant: false));
            AiPrompt = string.Empty;
            var result = await assistant.AskAsync(new AiChatRequest
            {
                Context = context,
                Question = prompt,
                History = history.Take(history.Count - 1).ToArray()
            }, cancellation.Token);
            if (!ReferenceEquals(_aiAssistant, assistant))
            {
                return;
            }

            _aiConversation.AddUser(prompt);
            _aiConversation.AddAssistant(result.Markdown);
            AiMessages.Add(new AiChatMessageViewModel(
                $"AI · {result.Model} · advisory",
                result.Markdown,
                isAssistant: true));
            AiModelLabel = result.Model;
            AiStatusText = "Advisory answer only. No file was written.";
            await TryAuditAsync(
                TraceAuditActions.AiChat,
                "ai",
                $"{result.Model} · ctx sha256:{context.ComputeHash()} · messages:{history.Count}");
            await RefreshAuditAsync();
        }
        catch (OperationCanceledException)
        {
            AiStatusText = "AI request cancelled. No file was written.";
        }
        catch (Exception exception) when (exception is AiApiException or HttpRequestException
                                             or InvalidOperationException or IOException
                                             or UnauthorizedAccessException or TaskCanceledException)
        {
            AiStatusText = $"AI request failed: {exception.Message} No file was written.";
        }
        finally
        {
            if (ReferenceEquals(_aiCancellation, cancellation))
            {
                _aiCancellation = null;
            }

            cancellation.Dispose();
            IsAiBusy = false;
        }
    }

    private async Task ProposeAiChangeAsync(IAiAssistant assistant, string prompt)
    {
        if (SelectedDocument is not { } selected)
        {
            AiStatusText = "Select a managed document before asking for a change.";
            return;
        }

        var path = selected.Document.Source.FilePath;
        if (!IsWritableMarkdown(_scannedRoot, path))
        {
            AiStatusText = "This document is outside the scanned project or is not Markdown.";
            return;
        }

        IsAiBusy = true;
        ClearAiProposal();
        AiStatusText = string.Empty;
        var cancellation = new CancellationTokenSource();
        _aiCancellation = cancellation;
        try
        {
            var source = await ReadTextAsync(path);
            var proseHash = AiProposalText.HashProse(source.Text);
            var relativePath = RelativeSourcePath(path);
            var context = await BuildAiContextAsync(cancellation.Token);
            var result = await assistant.ProposeAsync(new AiProposalRequest
            {
                Context = context,
                Instruction = prompt,
                DocumentId = selected.Document.Id,
                RelativePath = relativePath,
                Markdown = source.Text,
                ProseHash = proseHash
            }, cancellation.Token);
            if (!ReferenceEquals(_aiAssistant, assistant))
            {
                return;
            }

            _pendingAiProposal = result.Proposal;
            _pendingAiProposalPath = path;
            _pendingAiProposalHash = result.ContentHash;
            _pendingAiProseHash = proseHash;
            _pendingAiDocumentId = selected.Document.Id;
            AiProposalSummary = result.Proposal.Summary;
            AiProposalTarget =
                $"{relativePath} · {selected.Document.Id} · {result.Proposal.Edits.Count} edit(s)";
            AiProposalDiff = FormatAiProposal(result.Proposal);
            HasAiProposal = true;
            AiModelLabel = result.Model;
            AiPrompt = string.Empty;
            AiStatusText = "Proposal only. Review the diff, then Apply to write it.";
            await TryAuditAsync(
                TraceAuditActions.AiPropose,
                selected.Document.Id,
                $"{result.Model} · base sha256:{proseHash} · proposal sha256:{result.ContentHash} · " +
                $"{result.Proposal.Edits.Count} edit(s)");
            await RefreshAuditAsync();
        }
        catch (OperationCanceledException)
        {
            AiStatusText = "AI request cancelled. No file was written.";
        }
        catch (Exception exception) when (exception is AiApiException or HttpRequestException
                                             or InvalidOperationException or IOException
                                             or UnauthorizedAccessException or TaskCanceledException)
        {
            AiStatusText = $"Proposal rejected: {exception.Message} Nothing was written.";
        }
        finally
        {
            if (ReferenceEquals(_aiCancellation, cancellation))
            {
                _aiCancellation = null;
            }

            cancellation.Dispose();
            IsAiBusy = false;
        }
    }

    private static string FormatAiProposal(AiProposal proposal) =>
        string.Join("\n\n", proposal.Edits.Select((edit, index) =>
            $"edit #{index + 1}\n- {edit.Find}\n+ {edit.Replace}"));

    private void AddCurrentAiContext()
    {
        if (SelectedDocument is { } document)
        {
            AddAiContextLabel($"@{document.Document.Id}");
        }

        if (SelectedNode is { } node)
        {
            AddAiContextLabel($"@{node.Node.Id}");
        }
    }

    private void AddAiContextLabel(string label)
    {
        if (!AiContextLabels.Any(candidate => string.Equals(candidate, label, StringComparison.OrdinalIgnoreCase)))
        {
            AiContextLabels.Add(label);
        }
    }

    private async Task<AiContextSnapshot> BuildAiContextAsync(CancellationToken cancellationToken)
    {
        var labels = AiContextLabels.ToArray();
        var documents = new List<AiContextDocument>();
        var items = new List<AiContextItem>();
        var diagnostics = new List<string>();
        foreach (var label in labels)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var id = label.TrimStart('@');
            var document = Documents.FirstOrDefault(candidate =>
                TraceIdentity.IsSameId(candidate.Document.Id, id));
            if (document is not null)
            {
                var path = document.Document.Source.FilePath;
                var source = await ReadTextAsync(path);
                documents.Add(new AiContextDocument
                {
                    Id = document.Document.Id,
                    RelativePath = RelativeSourcePath(path),
                    Markdown = source.Text,
                    Status = document.Document.Status.ToString(),
                    Version = document.Document.Version
                });
                continue;
            }

            var node = _nodesById.Values.FirstOrDefault(candidate =>
                TraceIdentity.IsSameId(candidate.Node.Id, id));
            if (node is null)
            {
                continue;
            }

            items.Add(new AiContextItem
            {
                Id = node.Node.Id,
                Kind = node.Node.Kind.ToString(),
                Title = node.Node.Title,
                Process = node.Node.ProcessSummary,
                Source = $"{RelativeSourcePath(node.Node.Source.FilePath)}:{node.Node.Source.Line}",
                Relations = RelationsFor(id)
            });
            foreach (var diagnostic in _graph.Diagnostics
                         .Where(entry => entry.NodeId is not null && TraceIdentity.IsSameId(entry.NodeId, id))
                         .Take(5))
            {
                diagnostics.Add($"{diagnostic.Severity} · {diagnostic.Message}");
            }
        }

        return new AiContextSnapshot
        {
            Labels = labels,
            Documents = documents,
            Items = items,
            Diagnostics = diagnostics
        };
    }

    private IReadOnlyList<string> RelationsFor(string id)
    {
        return _graph.Relations
            .Where(relation => TraceIdentity.IsSameId(relation.From, id) || TraceIdentity.IsSameId(relation.To, id))
            .Select(relation => relation.Describe())
            .Distinct(StringComparer.Ordinal)
            .Take(20)
            .ToArray();
    }

    private string RelativeSourcePath(string path) =>
        _scannedRoot.Length == 0 ? path : Path.GetRelativePath(_scannedRoot, path).Replace('\\', '/');

    private void ClearAiProposal()
    {
        _pendingAiProposal = null;
        _pendingAiProposalPath = string.Empty;
        _pendingAiProposalHash = string.Empty;
        _pendingAiProseHash = string.Empty;
        _pendingAiDocumentId = string.Empty;
        AiProposalSummary = string.Empty;
        AiProposalTarget = string.Empty;
        AiProposalDiff = string.Empty;
        HasAiProposal = false;
    }

    private IReadOnlyList<string> DraftRelations()
    {
        var id = TemplateId.Trim();
        if (id.Length == 0)
        {
            return [];
        }

        return _graph.Relations
            .Where(relation => TraceIdentity.IsSameId(relation.From, id) || TraceIdentity.IsSameId(relation.To, id))
            .Select(relation => relation.Describe())
            .Take(40)
            .ToArray();
    }

    private IReadOnlyList<string> DraftEvidenceRequirements()
    {
        if (!IsItemTemplate)
        {
            return [];
        }

        return Aspice31EvidenceCatalog.Processes
            .Where(process => string.Equals(process.Process, SelectedTemplateProcess, StringComparison.OrdinalIgnoreCase))
            .SelectMany(process => process.Slots)
            .Select(slot => $"{slot.SlotId} · {slot.Title} · {slot.EvidenceType}")
            .ToArray();
    }

    private async Task RefreshAiAsync(string root, CancellationToken cancellationToken)
    {
        if (_aiAssistant is IDisposable disposable)
        {
            disposable.Dispose();
        }

        _aiAssistant = null;
        _aiConfig = null;
        HasAi = false;
        HasAiKey = false;
        AiStatusText = string.Empty;
        AiConfigError = string.Empty;
        AiStorageWarning = string.Empty;
        ClearAiReview();
        if (!string.Equals(_aiContextRoot, root, StringComparison.Ordinal))
        {
            _aiContextRoot = root;
            _aiConversation.Clear();
            AiMessages.Clear();
            AiContextLabels.Clear();
            ClearAiProposal();
            IsAiPanelOpen = false;
        }

        OnPropertyChanged(nameof(AiSetupPath));
        try
        {
            _aiConfig = await AiProjectConfigStore.LoadAsync(root, cancellationToken);
            var keyStore = _aiKeyStoreFactory(root);
            HasAiKey = await keyStore.GetKeyAsync(cancellationToken) is not null;

            // Read after the key: the store records a failed keychain upgrade during the read.
            AiStorageWarning = AiKeyStores.GetStorageWarning(keyStore) ?? string.Empty;
            _aiAssistant = await _aiAssistantFactory(root, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            HasAi = _aiAssistant is not null;
            if (!HasAi)
            {
                AiConfigError = $"No AI configuration found at {AiSetupPath}.";
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
                                             or InvalidOperationException or System.Text.Json.JsonException)
        {
            AiConfigError = $"AI configuration is invalid: {exception.Message}";
            AiStatusText = AiConfigError;
        }
    }

    private void ClearAiReview()
    {
        AiReviewSummary = string.Empty;
        AiReviewText = string.Empty;
        HasAiReview = false;
    }

    [RelayCommand]
    private async Task CreateFromTemplateAsync()
    {
        var root = _scannedRoot.Length > 0 ? _scannedRoot : _getActivePath();
        if (string.IsNullOrWhiteSpace(root))
        {
            TemplateStatusText = "Open a project folder before creating a template.";
            return;
        }

        try
        {
            if (IsTemplateIdDuplicate)
            {
                TemplateStatusText = $"{TemplateIdWarning} Pick another identifier.";
                return;
            }

            var writer = new TraceTemplateWriter(root);
            TraceTemplateWriteResult result;
            string createdId;
            if (IsItemTemplate && SelectedTemplateKind?.Kind is { } kind)
            {
                createdId = TraceIdentity.Normalize(TemplateId);
                var itemRequest = new TraceItemTemplateRequest
                {
                    Id = TemplateId,
                    Kind = kind,
                    Title = TemplateTitle,
                    Process = SelectedTemplateProcess,
                    Owner = TemplateOwner,
                    Verification = SelectedTemplateVerification == "(not set)" ? string.Empty : SelectedTemplateVerification,
                    Body = TemplateBody
                };
                itemRequest = itemRequest with
                {
                    RelativePath = TraceMarkdownTemplates.KeepFolder(
                        TraceMarkdownTemplates.DefaultItemPath(itemRequest),
                        TemplatePath)
                };
                result = await writer.CreateItemAsync(itemRequest);
            }
            else if (IsDocumentTemplate)
            {
                createdId = TraceIdentity.Normalize(TemplateId);
                var documentRequest = new TraceDocumentTemplateRequest
                {
                    Id = TemplateId,
                    Title = TemplateTitle,
                    Version = TemplateVersion,
                    Owner = TemplateOwner,
                    Body = TemplateBody,
                    Process = _authoringProcess
                };
                documentRequest = documentRequest with
                {
                    RelativePath = TraceMarkdownTemplates.KeepFolder(
                        TraceMarkdownTemplates.DefaultDocumentPath(documentRequest),
                        TemplatePath)
                };
                result = await writer.CreateDocumentAsync(documentRequest);
            }
            else
            {
                return;
            }

            await ScanAsync(root);
            if (IsItemTemplate)
            {
                SelectNodeById(createdId);
            }
            else
            {
                // Opens the new document and highlights its row in the Processes tree, so the
                // person who just pressed Create can see where the file landed.
                SelectDocumentById(createdId);
            }

            StatusText = $"Created {createdId} in {Path.GetRelativePath(root, result.Path)} and rescanned the project.";
            TemplateStatusText = string.Empty;
            AuthoringMode = string.Empty;
            _reportStatus(StatusText);
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException
                                             or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            TemplateStatusText = exception.Message;
            _reportStatus($"Template creation failed: {exception.Message}");
        }
    }

    [RelayCommand]
    private async Task ImportAsync()
    {
        var root = _scannedRoot.Length > 0 ? _scannedRoot : _getActivePath();
        if (string.IsNullOrWhiteSpace(root))
        {
            ImportStatusText = "Open a folder before importing a document.";
            _reportStatus(ImportStatusText);
            return;
        }

        var picked = await _pickImportFile(root);
        if (string.IsNullOrWhiteSpace(picked))
        {
            return;
        }

        _importSourcePath = picked;
        LoadImport(picked, root);
    }

    private void LoadImport(string picked, string root)
    {
        try
        {
            var extension = Path.GetExtension(picked);
            TraceImportResult result;
            if (string.Equals(extension, ".docx", StringComparison.OrdinalIgnoreCase))
            {
                ImportTitle = "IMPORT WORD";
                IsExcelImport = false;
                result = TraceWordImporter.ConvertFile(picked);
            }
            else if (string.Equals(extension, ".xlsx", StringComparison.OrdinalIgnoreCase))
            {
                ImportTitle = "IMPORT EXCEL";
                IsExcelImport = true;
                result = TraceExcelImporter.ConvertFile(
                    picked,
                    new TraceExcelImportOptions { InferLinks = InferImportLinks });
            }
            else
            {
                ImportStatusText = $"'{extension}' files cannot be imported; select a .docx or .xlsx file.";
                _reportStatus(ImportStatusText);
                return;
            }

            _importResult = result;
            _importRoot = root;
            ImportSourceName = Path.GetFileName(picked);
            ImportTargetPath = TraceImportPaths.SuggestedPath(picked);
            var diff = _graph.IsEmpty
                ? TraceImportDiff.Empty
                : TraceImportDiffer.Compare(result, _graph);
            ImportSummary = _graph.IsEmpty
                ? $"{Count(result.ItemCount, "item")} · {Count(result.Checklist.Count, "review note")} · the source file is only read"
                : $"{Count(result.ItemCount, "item")} · {Count(result.Checklist.Count, "review note")} · {diff.Summary}";
            CanApplyImportChanges = !diff.IsEmpty;
            ImportPreview = result.Markdown;
            ImportStatusText = string.Empty;
            ImportItems.Clear();
            foreach (var item in result.Items)
            {
                ImportItems.Add(new TraceImportItemViewModel(item));
            }

            ImportChecklist.Clear();
            foreach (var entry in result.Checklist)
            {
                ImportChecklist.Add(new TraceImportChecklistEntryViewModel(entry));
            }

            foreach (var change in diff.Changes.Take(20))
            {
                ImportChecklist.Add(new TraceImportChecklistEntryViewModel(new TraceImportChecklistEntry
                {
                    Code = change.Code switch
                    {
                        TraceImportChangeCode.Added => TraceImportChecklistCode.DiffAdded,
                        TraceImportChangeCode.Changed => TraceImportChecklistCode.DiffChanged,
                        TraceImportChangeCode.Missing => TraceImportChecklistCode.DiffMissing,
                        TraceImportChangeCode.LinkAdded => TraceImportChecklistCode.DiffLinkAdded,
                        _ => TraceImportChecklistCode.DiffLinkRemoved
                    },
                    Identifier = change.Identifier,
                    Location = change.Identifier,
                    Message = change.Detail
                }));
            }

            HasImportItems = ImportItems.Count > 0;
            HasImportChecklist = ImportChecklist.Count > 0;
            ImportItemsHeader = $"ITEMS ({ImportItems.Count})";
            ImportChecklistHeader = $"REVIEW NOTES ({ImportChecklist.Count})";
            IsImporting = true;
            _reportStatus($"Loaded {ImportSourceName} for review. Nothing has been written yet.");
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException
                                             or IOException or UnauthorizedAccessException or NotSupportedException
                                             or OpenXmlPackageException or FileFormatException)
        {
            ImportStatusText = $"Import failed: {exception.Message}";
            _reportStatus(ImportStatusText);
        }
    }

    partial void OnInferImportLinksChanged(bool value)
    {
        if (IsImporting && IsExcelImport && _importSourcePath.Length > 0)
        {
            LoadImport(_importSourcePath, _importRoot.Length > 0 ? _importRoot : _scannedRoot);
        }
    }

    [RelayCommand]
    private void CancelImport()
    {
        IsImporting = false;
        IsExcelImport = false;
        _importSourcePath = string.Empty;
        _importResult = null;
        _importRoot = string.Empty;
        CanApplyImportChanges = false;
        ImportItems.Clear();
        ImportChecklist.Clear();
        ImportPreview = string.Empty;
        ImportStatusText = string.Empty;
        HasImportItems = false;
        HasImportChecklist = false;
        ImportItemsHeader = "ITEMS (0)";
        ImportChecklistHeader = "REVIEW NOTES (0)";
        ImportTitle = "IMPORT WORD";
    }

    [RelayCommand]
    private async Task WriteImportAsync()
    {
        if (_importResult is null)
        {
            return;
        }

        var root = _importRoot.Length > 0 ? _importRoot : _scannedRoot;
        if (root.Length == 0)
        {
            ImportStatusText = "Open a folder before writing the import.";
            return;
        }

        try
        {
            var writer = new TraceTemplateWriter(root);
            var written = await writer.AppendImportAsync(ImportTargetPath, _importResult);
            var relative = Path.GetRelativePath(root, written.Path);
            var checklist = Path.GetRelativePath(root, written.ChecklistPath);
            var items = Count(written.ItemCount, "item");
            var firstId = _importResult.Items.Count > 0 ? _importResult.Items[0].Id : null;
            CancelImport();
            await ScanAsync(root);
            if (firstId is not null)
            {
                SelectNodeById(firstId);
            }

            StatusText = $"Imported {items} into {relative} and rescanned the project; review notes saved to {checklist}.";
            _reportStatus(StatusText);
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException
                                             or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            ImportStatusText = exception.Message;
            _reportStatus($"Import failed: {exception.Message}");
        }
    }

    private static string Count(int count, string noun) => count == 1 ? $"1 {noun}" : $"{count} {noun}s";

    [RelayCommand]
    private async Task ApplyImportAsync()
    {
        if (_importResult is null || _scannedRoot.Length == 0)
        {
            return;
        }

        var target = ImportTargetPath.Length > 0
            ? ImportTargetPath
            : TraceImportPaths.SuggestedPath(_importResult.SourceFileName);
        try
        {
            var plan = TraceImportPatcher.Plan(_importResult, _graph, _scannedRoot, target);
            if (plan.IsEmpty)
            {
                ImportStatusText = "Nothing to apply: the file matches the graph.";
                return;
            }

            var result = await TraceImportPatcher.ApplyAsync(plan);
            var summary = result.Summary;
            if (result.Skipped.Count > 0)
            {
                summary += " · " + string.Join("; ", result.Skipped.Take(3));
            }

            var source = _importResult.SourceFileName;
            CancelImport();
            await ScanAsync(_scannedRoot);
            await TryAuditAsync(TraceAuditActions.TraceImportApply, source, result.Summary);
            await RefreshAuditAsync();
            StatusText = $"Applied import to {Count(result.Files.Count, "file")}: {summary}";
            _reportStatus(StatusText);
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException
                                             or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            ImportStatusText = exception.Message;
            _reportStatus($"Apply failed: {exception.Message}");
        }
    }

    [RelayCommand]
    private async Task SaveAttributesAsync()
    {
        if (_selectedNode is null)
        {
            return;
        }

        var node = _selectedNode;
        if (!File.Exists(node.SourcePath))
        {
            StatusText = $"Attributes of {node.Id} are not stored in a local Markdown file.";
            _reportStatus(StatusText);
            return;
        }

        var values = new Dictionary<string, string?>
        {
            [TraceAttributeNames.Owner] = AttributeOwner,
            [TraceAttributeNames.Status] = AttributeStatus,
            [TraceAttributeNames.Verification] = AttributeVerification
        };
        await EditDocumentAsync(
            node.SourcePath,
            text => TraceAttributeEditor.SetValues(text, node.Id, values),
            $"Saved attributes for {node.Id}.",
            "Attributes are unchanged.");
    }

    public ObservableCollection<ProcessGroupViewModel> Groups { get; } = [];

    /// <summary>
    /// Groups the user left open. Kept here rather than on the group view models because groups are
    /// rebuilt on every scan, and the panel should look the same afterwards.
    /// </summary>
    private readonly HashSet<string> _expandedGroups = new(StringComparer.Ordinal);

    /// <summary>Open group names, sorted so the persisted settings stay byte-stable.</summary>
    public IReadOnlyList<string> ExpandedGroups =>
        [.. _expandedGroups.OrderBy(name => name, StringComparer.Ordinal)];

    public void ApplyExpandedGroups(IEnumerable<string> names)
    {
        _expandedGroups.Clear();
        foreach (var name in names)
        {
            if (!string.IsNullOrWhiteSpace(name))
            {
                _expandedGroups.Add(name.Trim());
            }
        }

        foreach (var group in Groups)
        {
            group.IsExpanded = _expandedGroups.Contains(group.Name);
        }
    }

    private void AddGroup(ProcessGroupViewModel group)
    {
        group.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName != nameof(ProcessGroupViewModel.IsExpanded))
            {
                return;
            }

            if (group.IsExpanded)
            {
                _expandedGroups.Add(group.Name);
            }
            else
            {
                _expandedGroups.Remove(group.Name);
            }
        };
        Groups.Add(group);
    }

    public ObservableCollection<TraceLinkViewModel> Upstream { get; } = [];
    public ObservableCollection<TraceLinkViewModel> Downstream { get; } = [];
    public ObservableCollection<TraceDiagnosticViewModel> SelectionGaps { get; } = [];
    public ObservableCollection<TraceChainRowViewModel> ChainRows { get; } = [];
    public ObservableCollection<TraceChainBreakRowViewModel> ChainBreaks { get; } = [];
    public ObservableCollection<TraceDiagnosticViewModel> Diagnostics { get; } = [];
    public ObservableCollection<ProcessAssessmentViewModel> Assessments { get; } = [];
    public ObservableCollection<TraceImpactItemViewModel> Impacts { get; } = [];
    public ObservableCollection<TraceDiffRowViewModel> DiffRows { get; } = [];
    public ObservableCollection<TraceBaselineOptionViewModel> BaselineDiffChoices { get; } = [];
    public ObservableCollection<TraceAuditRowViewModel> AuditEntries { get; } = [];
    public ObservableCollection<SupDocumentViewModel> Documents { get; } = [];
    public ObservableCollection<KnowledgeGroupViewModel> KnowledgeGroups { get; } = [];
    public ObservableCollection<TraceReferenceViewModel> References { get; } = [];
    public ObservableCollection<DocumentLineViewModel> DocumentLines { get; } = [];
    public ObservableCollection<DocumentModuleRowViewModel> DocumentModuleRows { get; } = [];
    public ObservableCollection<TraceNodeViewModel> LinkTargets { get; } = [];
    public ObservableCollection<TraceTableRowViewModel> TableRows { get; } = [];
    public ObservableCollection<TraceCoverageRowViewModel> CoverageRows { get; } = [];
    public ObservableCollection<TraceFeishuDiffRowViewModel> FeishuRows { get; } = [];
    public ObservableCollection<TraceFeishuDocRowViewModel> FeishuDocumentRows { get; } = [];
    public ObservableCollection<TraceGitLabDiffRowViewModel> GitLabRows { get; } = [];
    public ObservableCollection<TraceRuleRowViewModel> RuleRows { get; } = [];
    public ObservableCollection<TraceTableKindOption> TableKinds { get; } = [];
    public ObservableCollection<string> TableProcesses { get; } = [];
    public ObservableCollection<string> StatusOptions { get; } = [.. TraceAttributeNames.StatusValues];
    public ObservableCollection<string> VerificationOptions { get; } = [.. TraceAttributeNames.VerificationValues];
    public ObservableCollection<TraceTableKindOption> TemplateKinds { get; } = [];
    public ObservableCollection<string> TemplateProcesses { get; } = [];
    public ObservableCollection<string> TemplateVerificationOptions { get; } = ["(not set)", .. TraceAttributeNames.VerificationValues];

    [ObservableProperty]
    private string _authoringMode = string.Empty;

    [ObservableProperty]
    private TraceTableRowViewModel? _selectedTableRow;

    private bool _syncingTableSelection;

    private TraceTestCoverage _coverage = TraceTestCoverage.Build(TraceGraph.Empty);

    [ObservableProperty]
    private string _coverageSummary = "No requirement items to cover.";

    [ObservableProperty]
    private bool _coverageOnlyUncovered;

    [ObservableProperty]
    private string _coverageStatusText = "Export the requirement list as CSV.";

    [ObservableProperty]
    private string _coveragePathText = string.Empty;

    [ObservableProperty]
    private bool _hasCoverageExport;

    private TraceVerificationLedger _verificationLedger = TraceVerificationLedger.Empty;

    private IReadOnlyList<TraceVerificationRun> _verificationRuns = [];

    private TraceVerificationImportPreview? _verificationImport;

    [ObservableProperty]
    private string _verificationSummary = "No verification runs imported.";

    [ObservableProperty]
    private string _verificationImportPath = string.Empty;

    [ObservableProperty]
    private string _verificationStatusText = "Import a local JSON file to compare observed results; nothing is written before you confirm.";

    [ObservableProperty]
    private bool _hasVerificationImport;

    public ObservableCollection<TraceObservedRowViewModel> VerificationRows { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ConnectStatusText))]
    private string _feishuStatusText = "Open a folder to enable Feishu sync.";

    [ObservableProperty]
    private string _feishuSummaryText = string.Empty;

    [ObservableProperty]
    private string _feishuReconciliationText = string.Empty;

    [ObservableProperty]
    private string _feishuSyncLabel = "Sync Feishu";

    [ObservableProperty]
    private bool _isFeishuSyncing;

    [ObservableProperty]
    private string _feishuReconciliationPath = string.Empty;

    [ObservableProperty]
    private bool _hasFeishuReconciliation;

    [ObservableProperty]
    private string _feishuDocsSummary = string.Empty;

    [ObservableProperty]
    private string _feishuDocsLabel = "Read docs";

    [ObservableProperty]
    private bool _isFeishuDocsReading;

    [ObservableProperty]
    private bool _hasFeishuDocuments;

    [ObservableProperty]
    private string _feishuDocPreview = string.Empty;

    [ObservableProperty]
    private bool _hasFeishuDocPreview;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ConnectStatusText))]
    private string _gitLabStatusText = "Open a folder to enable GitLab sync.";

    [ObservableProperty]
    private string _gitLabSummaryText = string.Empty;

    [ObservableProperty]
    private string _gitLabReconciliationText = string.Empty;

    [ObservableProperty]
    private string _gitLabSyncLabel = "Sync GitLab";

    [ObservableProperty]
    private bool _isGitLabSyncing;

    [ObservableProperty]
    private string _gitLabReconciliationPath = string.Empty;

    [ObservableProperty]
    private bool _hasGitLabReconciliation;

    public bool HasFeishuRows => FeishuRows.Count > 0;

    public bool HasFeishuDocRows => FeishuDocumentRows.Count > 0;

    public bool HasGitLabRows => GitLabRows.Count > 0;

    [ObservableProperty]
    private string _templateId = string.Empty;

    [ObservableProperty]
    private string _templateTitle = string.Empty;

    [ObservableProperty]
    private TraceTableKindOption? _selectedTemplateKind;

    [ObservableProperty]
    private string _selectedTemplateProcess = "SYS.2";

    [ObservableProperty]
    private string _selectedTemplateVerification = "(not set)";

    [ObservableProperty]
    private string _templateOwner = string.Empty;

    [ObservableProperty]
    private string _templateVersion = "0.1.0";

    [ObservableProperty]
    private string _templatePath = string.Empty;

    [ObservableProperty]
    private string _templateBody = string.Empty;

    [ObservableProperty]
    private string _templateStatusText = string.Empty;

    /// <summary>
    /// Module the open authoring card files into. Captured when the card opens so changing the
    /// selection later does not quietly move the file the user is already writing.
    /// </summary>
    private string _authoringProcess = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSendAi))]
    private bool _hasAi;

    /// <summary>True when an API key resolves from the environment or the encrypted store.</summary>
    [ObservableProperty]
    private bool _hasAiKey;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSendAi))]
    [NotifyPropertyChangedFor(nameof(AiPanelHint))]
    private bool _isAiBusy;

    [ObservableProperty]
    private string _aiConfigError = string.Empty;

    /// <summary>
    /// The prefilled identifier is only a suggestion: the project may already use it, or the user
    /// may type one that does. Creating is blocked while it collides, so the rejection happens
    /// before a write instead of as an error afterwards.
    /// </summary>
    public bool IsTemplateIdDuplicate
    {
        get
        {
            var id = TemplateId.Trim();
            return id.Length > 0 &&
                (_graph.Nodes.Any(node => TraceIdentity.IsSameId(node.Id, id)) ||
                    _documents.Any(document => TraceIdentity.IsSameId(document.Id, id)));
        }
    }

    public string TemplateIdWarning => IsTemplateIdDuplicate
        ? $"'{TemplateId.Trim()}' already exists in this project."
        : string.Empty;

    public bool CanCreateFromTemplate =>
        IsAuthoring && TemplateId.Trim().Length > 0 && !IsTemplateIdDuplicate;

    public bool CanSendAi => HasAi && !IsAiBusy;

    /// <summary>Both closing paths leave the tab, so the panel is always one click away.</summary>
    public bool IsAiEdgeTabVisible => !IsAiPanelOpen && HasAi;

    /// <summary>Explains what the pin button does right now.</summary>
    public string AiPanelHint => IsAiHidePending
        ? "Unfocused \u00b7 hiding the panel now"
        : IsAiPinned
            ? "Pinned \u00b7 stays open while you edit; \u00d7 or Esc still closes it"
            : IsAiBusy
                ? "Request in flight \u00b7 the panel stays open while it runs"
                : "Auto-hide on blur \u00b7 pin to keep this panel open";

    public string AiSetupPath => _scannedRoot.Length == 0
        ? ".polypane/trace/ai.json"
        : AiProjectConfigStore.GetConfigPath(_scannedRoot);

    /// <summary>Explains where the settings dialog keeps the key. Never contains the key itself.</summary>
    public string AiKeyHint =>
        $"API key: entered in Configure and kept in {AiKeyStores.DescribeProtection()}. POLYPANE_AI_KEY still works and takes precedence.";

    [ObservableProperty]
    private string _aiStatusText = string.Empty;

    /// <summary>Set when the key store could not finish its upgrade, e.g. a locked keychain.</summary>
    [ObservableProperty]
    private string _aiStorageWarning = string.Empty;

    public bool HasAiStorageWarning => AiStorageWarning.Length > 0;

    partial void OnAiStorageWarningChanged(string value) => OnPropertyChanged(nameof(HasAiStorageWarning));

    partial void OnIsAiPanelOpenChanged(bool value)
    {
        if (!value)
        {
            IsAiHidePending = false;
        }

        OnPropertyChanged(nameof(IsAiEdgeTabVisible));
    }

    partial void OnHasAiChanged(bool value) => OnPropertyChanged(nameof(IsAiEdgeTabVisible));

    partial void OnIsAiPinnedChanged(bool value) => OnPropertyChanged(nameof(AiPanelHint));

    [ObservableProperty]
    private string _aiReviewSummary = string.Empty;

    [ObservableProperty]
    private string _aiReviewText = string.Empty;

    [ObservableProperty]
    private bool _hasAiReview;

    [ObservableProperty]
    private bool _isAiPanelOpen;

    /// <summary>A pinned panel ignores focus loss; unpinned ones auto-hide after a short grace.</summary>
    [ObservableProperty]
    private bool _isAiPinned;

    /// <summary>True while the grace timer runs, so the footer can show why the panel is leaving.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AiPanelHint))]
    private bool _isAiHidePending;

    [ObservableProperty]
    private bool _isAiProposeMode;

    [ObservableProperty]
    private string _aiPrompt = string.Empty;

    [ObservableProperty]
    private string _aiModelLabel = "AI";

    [ObservableProperty]
    private bool _hasAiProposal;

    [ObservableProperty]
    private string _aiProposalSummary = string.Empty;

    [ObservableProperty]
    private string _aiProposalTarget = string.Empty;

    [ObservableProperty]
    private string _aiProposalDiff = string.Empty;

    public ObservableCollection<AiChatMessageViewModel> AiMessages { get; } = [];
    public ObservableCollection<string> AiContextLabels { get; } = [];

    public ObservableCollection<TraceImportItemViewModel> ImportItems { get; } = [];
    public ObservableCollection<TraceImportChecklistEntryViewModel> ImportChecklist { get; } = [];

    [ObservableProperty]
    private bool _isImporting;

    [ObservableProperty]
    private string _importTitle = "IMPORT WORD";

    [ObservableProperty]
    private string _importSourceName = string.Empty;

    [ObservableProperty]
    private string _importTargetPath = string.Empty;

    [ObservableProperty]
    private string _importSummary = string.Empty;

    [ObservableProperty]
    private string _importItemsHeader = "ITEMS (0)";

    [ObservableProperty]
    private string _importChecklistHeader = "REVIEW NOTES (0)";

    [ObservableProperty]
    private string _importPreview = string.Empty;

    [ObservableProperty]
    private string _importStatusText = string.Empty;

    [ObservableProperty]
    private bool _hasImportItems;

    [ObservableProperty]
    private bool _hasImportChecklist;

    [ObservableProperty]
    private bool _canApplyImportChanges;

    [ObservableProperty]
    private bool _isExcelImport;

    [ObservableProperty]
    private bool _inferImportLinks = true;

    public bool IsAuthoring => AuthoringMode.Length > 0;

    public bool IsItemTemplate => AuthoringMode == "Item";

    public bool IsDocumentTemplate => AuthoringMode == "Document";

    public string AuthoringTitle => IsItemTemplate ? "New trace item" : "New managed document";

    [ObservableProperty]
    private TraceNodeViewModel? _selectedLinkTarget;

    [ObservableProperty]
    private bool _hasLinkTargets;

    [ObservableProperty]
    private string _tableSearch = string.Empty;

    [ObservableProperty]
    private TraceTableKindOption? _selectedTableKind;

    [ObservableProperty]
    private string _selectedTableProcess = AllProcesses;

    [ObservableProperty]
    private TraceTableColumn _tableColumn = TraceTableColumn.Id;

    [ObservableProperty]
    private bool _tableDescending;

    [ObservableProperty]
    private string _tableSummary = "No items.";

    [ObservableProperty]
    private string _attributeOwner = string.Empty;

    [ObservableProperty]
    private string _attributeStatus = string.Empty;

    [ObservableProperty]
    private string _attributeVerification = string.Empty;

    [ObservableProperty]
    private string _selectionAttributes = "No attributes declared.";

    public bool HasNodes => !IsEmpty;

    public TraceNodeViewModel? SelectedNode => _selectedNode;

    public async Task ScanAsync(string rootPath)
    {
        if (string.IsNullOrWhiteSpace(rootPath))
        {
            _reportStatus("Open a folder before scanning for trace items.");
            return;
        }

        var cancellation = new CancellationTokenSource();
        var previousCancellation = Interlocked.Exchange(ref _scanCancellation, cancellation);
        if (previousCancellation is not null)
        {
            try
            {
                previousCancellation.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }

            previousCancellation.Dispose();
        }

        IsScanning = true;
        StatusText = "Scanning...";

        try
        {
            ProjectPath = rootPath;
            OnPropertyChanged(nameof(ProjectName));
            var scan = await new MarkdownTraceScanner().ScanAsync(
                rootPath,
                new TraceScanCacheStore(rootPath),
                cancellation.Token);
            cancellation.Token.ThrowIfCancellationRequested();

            var graph = TraceGraphBuilder.Build(scan);
            if (!_graph.IsEmpty && string.Equals(_scannedRoot, scan.RootPath, PathComparison))
            {
                graph = TraceReconciler.Reconcile(_graph, graph);
            }

            _decisionStore = new TraceLinkDecisionStore(scan.RootPath);
            _decisions = await _decisionStore.LoadAsync(cancellation.Token);
            graph = TraceLinkDecisions.Apply(graph, _decisions);

            _scannedRoot = scan.RootPath;
            OnPropertyChanged(nameof(ProjectName));

            // Before the rows are built: a row menu decides whether it has a Git block while it is
            // created, so the repository has to be known by then.
            await RefreshGitRepositoryAsync(scan.RootPath);
            await RefreshAiAsync(scan.RootPath, cancellation.Token);
            await LoadRuleConfigurationAsync(scan.RootPath, cancellation.Token);
            _ruleSourceGraph = graph;
            _evidenceEntries = await TraceEvidenceCatalog.LoadAsync(scan.RootPath, cancellation.Token);
            ApplyGraph(TraceRuleTailoring.Apply(graph, _ruleConfiguration));
            await RefreshReviewsAsync(cancellation.Token);
            await RefreshSavedViewsAsync(cancellation.Token);
            _lastScanRevision = scan.Revision;
            RevisionText = $"Revision {TraceNodeViewModel.ShortRevision(scan.Revision)}";
            await RefreshDocumentsAsync(scan.RootPath, cancellation.Token);
            RefreshTemplateState();
            await SaveSnapshotAsync(graph, scan.Revision, cancellation.Token);
            await LoadLatestBaselineAsync();
            RefreshNextStep();
            await RefreshFeishuCardAsync();
            await RefreshGitLabCardAsync();
            await RefreshCoverageUndoAsync();

            StatusText = graph.IsEmpty
                ? $"No polypane declarations found in {Path.GetFileName(scan.RootPath)}."
                : $"Scanned {scan.Declarations.Count} declaration(s) in {Path.GetFileName(scan.RootPath)}.";
            _reportStatus(graph.IsEmpty ? StatusText : $"Trace graph ready. {StatusText}");
        }
        catch (OperationCanceledException)
        {
            StatusText = "Scan cancelled.";
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            StatusText = $"Scan failed: {exception.Message}";
            _reportStatus($"Trace scan failed: {exception.Message}");
        }
        finally
        {
            if (ReferenceEquals(_scanCancellation, cancellation))
            {
                IsScanning = false;
                _scanCancellation = null;
            }

            cancellation.Dispose();
        }
    }

    [RelayCommand]
    private Task RescanAsync() => ScanAsync(ScanTarget);

    /// <summary>
    /// Task 3.5: opens the requirement session, then rescans and selects what was confirmed, so a
    /// newly written requirement is visible in the Processes tree the moment the panel closes
    /// (FR-4.5). Nothing is selected when nothing was confirmed.
    /// </summary>
    [RelayCommand]
    private async Task RequirementSessionAsync()
    {
        var root = _scannedRoot.Length > 0 ? _scannedRoot : _getActivePath();
        if (string.IsNullOrWhiteSpace(root))
        {
            _reportStatus("Open a project folder before starting a requirement session.");
            return;
        }

        RequirementSessionOutcome? outcome;
        try
        {
            outcome = await _requirementSession(root, CurrentTeamActor());
        }
        catch (Exception exception) when (exception is InvalidOperationException or IOException
                                             or UnauthorizedAccessException)
        {
            StatusText = $"Requirement session failed: {exception.Message}";
            _reportStatus(StatusText);
            return;
        }

        if (outcome is null || outcome.ConfirmedIds.Count == 0)
        {
            _reportStatus("Requirement session closed without a confirmed requirement.");
            return;
        }

        await ScanAsync(root);
        SelectNodeById(outcome.ConfirmedIds[^1]);
        StatusText = $"Confirmed {string.Join(", ", outcome.ConfirmedIds)} and rescanned the project.";
        _reportStatus(StatusText);
    }

    [RelayCommand]
    private async Task CreateDemoAsync()
    {
        var root = _scannedRoot.Length > 0 ? _scannedRoot : _getActivePath();
        if (string.IsNullOrWhiteSpace(root))
        {
            _reportStatus("Open a folder before creating the demo project.");
            return;
        }

        var directory = Path.Combine(root, DemoTraceProject.FolderName);
        try
        {
            Directory.CreateDirectory(directory);
            foreach (var file in DemoTraceProject.CreateFiles())
            {
                await File.WriteAllTextAsync(Path.Combine(directory, file.Key), file.Value);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            StatusText = $"Demo project could not be created: {exception.Message}";
            _reportStatus(StatusText);
            return;
        }

        await ScanAsync(directory);
        _reportStatus($"Demo project created in {directory}. {StatusText}");
    }

    [RelayCommand]
    private Task SyncFeishuAsync() => RunFeishuAsync(applyGraph: true);

    [RelayCommand]
    private Task ReconcileFeishuAsync() => RunFeishuAsync(applyGraph: false);

    [RelayCommand]
    private Task SyncGitLabAsync() => RunGitLabAsync(applyGraph: true);

    [RelayCommand]
    private Task ReconcileGitLabAsync() => RunGitLabAsync(applyGraph: false);

    /// <summary>
    /// One read of the bound GitLab project. Sync merges the issues and code units into the
    /// graph; reconcile only reports the differences, so the caller can check first.
    /// </summary>
    private async Task RunGitLabAsync(bool applyGraph)
    {
        var root = _scannedRoot.Length > 0 ? _scannedRoot : _getActivePath();
        if (string.IsNullOrWhiteSpace(root))
        {
            StatusText = "Open a folder before syncing GitLab.";
            _reportStatus(StatusText);
            return;
        }

        var configPath = GitLabProjectConfigStore.GetConfigPath(root);
        if (!File.Exists(configPath))
        {
            StatusText = $"No GitLab config at {configPath}.";
            _reportStatus(StatusText);
            return;
        }

        IsGitLabSyncing = true;
        IsScanning = true;
        GitLabSyncLabel = "Syncing…";
        StatusText = applyGraph ? "Syncing GitLab..." : "Reconciling GitLab...";
        try
        {
            var config = await GitLabProjectConfigStore.LoadAsync(configPath);
            using var client = GitLabApiClient.CreateDefault(config);
            var service = new GitLabSyncService(client, GitLabTokenStores.CreateForProject(root), root);
            var result = await service.SyncAsync(config, _graph.IsEmpty ? null : _graph);
            if (result.Outcome != GitLabSyncOutcome.Failed)
            {
                await RelayInbox.ClearAsync(root, RelaySource.GitLab);
            }

            var remote = TraceGraphBuilder.Build(result.Import.Scan);
            if (applyGraph)
            {
                var primary = _ruleSourceGraph ?? _graph;
                var merged = primary.IsEmpty ? remote : TraceGraphMerger.Merge(primary, remote);
                _ruleSourceGraph = merged;
                ApplyGraph(TraceRuleTailoring.Apply(merged, _ruleConfiguration));
            }

            StatusText = DescribeGitLabResult(result);
            GitLabSyncLabel = result.Outcome == GitLabSyncOutcome.Succeeded ? "Sync GitLab" : "Retry sync";
            _reportStatus(StatusText);
            await RefreshGitLabCardAsync();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
                                             or InvalidOperationException
                                             or System.Text.Json.JsonException or GitLabApiException)
        {
            StatusText = $"GitLab sync failed: {exception.Message}";
            GitLabSyncLabel = "Retry sync";
            _reportStatus(StatusText);
            await RefreshGitLabCardAsync();
        }
        finally
        {
            IsGitLabSyncing = false;
            IsScanning = false;
        }
    }

    /// <summary>
    /// One read of the bound tables. Sync also merges the remote items into the graph;
    /// reconcile only reports the differences, so the caller can check without applying.
    /// </summary>
    private async Task RunFeishuAsync(bool applyGraph)
    {
        var root = _scannedRoot.Length > 0 ? _scannedRoot : _getActivePath();
        if (string.IsNullOrWhiteSpace(root))
        {
            StatusText = "Open a folder before syncing Feishu.";
            _reportStatus(StatusText);
            return;
        }

        var configPath = FeishuProjectConfigStore.GetConfigPath(root);
        if (!File.Exists(configPath))
        {
            StatusText = $"No Feishu config at {configPath}.";
            _reportStatus(StatusText);
            return;
        }

        IsFeishuSyncing = true;
        IsScanning = true;
        FeishuSyncLabel = "Syncing…";
        StatusText = applyGraph ? "Syncing Feishu..." : "Reconciling Feishu...";
        try
        {
            var config = await FeishuProjectConfigStore.LoadAsync(configPath);
            using var client = FeishuApiClient.CreateDefault();
            var service = new FeishuSyncService(client, FeishuSecretStores.CreateForProject(root), root);
            var result = await service.SyncAsync(config, _graph.IsEmpty ? null : _graph);
            if (result.Outcome != FeishuSyncOutcome.Failed)
            {
                await RelayInbox.ClearAsync(root, RelaySource.Feishu);
            }

            var remote = TraceGraphBuilder.Build(result.Import.Scan);
            if (applyGraph)
            {
                var primary = _ruleSourceGraph ?? _graph;
                var merged = primary.IsEmpty ? remote : TraceGraphMerger.Merge(primary, remote);
                _ruleSourceGraph = merged;
                ApplyGraph(TraceRuleTailoring.Apply(merged, _ruleConfiguration));
            }

            StatusText = DescribeFeishuResult(result);
            FeishuSyncLabel = result.Outcome == FeishuSyncOutcome.Succeeded ? "Sync Feishu" : "Retry sync";
            _reportStatus(StatusText);
            await RefreshFeishuCardAsync();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
                                             or InvalidOperationException or PlatformNotSupportedException
                                             or System.Text.Json.JsonException or FeishuApiException)
        {
            StatusText = $"Feishu sync failed: {exception.Message}";
            FeishuSyncLabel = "Retry sync";
            _reportStatus(StatusText);
            await RefreshFeishuCardAsync();
        }
        finally
        {
            IsFeishuSyncing = false;
            IsScanning = false;
        }
    }

    [RelayCommand]
    private async Task ReadFeishuDocsAsync()
    {
        var root = _scannedRoot.Length > 0 ? _scannedRoot : _getActivePath();
        if (string.IsNullOrWhiteSpace(root))
        {
            StatusText = "Open a folder before reading Feishu documents.";
            _reportStatus(StatusText);
            return;
        }

        var configPath = FeishuProjectConfigStore.GetConfigPath(root);
        if (!File.Exists(configPath))
        {
            StatusText = $"No Feishu config at {configPath}.";
            _reportStatus(StatusText);
            return;
        }

        IsFeishuDocsReading = true;
        FeishuDocsLabel = "Reading…";
        try
        {
            var config = await FeishuProjectConfigStore.LoadAsync(configPath);
            if (config.Documents.Count == 0)
            {
                StatusText = "The Feishu config binds no cloud documents.";
                FeishuDocsLabel = "Read docs";
                _reportStatus(StatusText);
                return;
            }

            using var client = FeishuApiClient.CreateDefault();
            var service = new FeishuDocumentService(client, FeishuSecretStores.CreateForProject(root), root);
            var result = await service.ReadAsync(config);
            FeishuDocsLabel = result.Stats.Failed > 0 ? "Retry read" : "Read docs";
            StatusText = $"Feishu documents: {result.Stats.Documents} read · {result.Stats.Blocks} block(s) · " +
                         $"{result.Stats.Changed} changed";
            if (result.Stats.Failed > 0)
            {
                StatusText += $" · {result.Stats.Failed} failed";
            }

            if (result.Problems.Count > 0)
            {
                StatusText += $" · {result.Problems.Count} problem(s)";
            }

            _reportStatus(StatusText);
            await RefreshFeishuCardAsync();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
                                             or InvalidOperationException or PlatformNotSupportedException
                                             or System.Text.Json.JsonException or FeishuApiException)
        {
            StatusText = $"Feishu document read failed: {exception.Message}";
            FeishuDocsLabel = "Retry read";
            _reportStatus(StatusText);
            await RefreshFeishuCardAsync();
        }
        finally
        {
            IsFeishuDocsReading = false;
        }
    }

    private static string DescribeFeishuResult(FeishuSyncResult result)
    {
        var stats = result.Stats;
        var text = $"Feishu {result.Outcome.ToString().ToLowerInvariant()}: {stats.Tables} table(s) · " +
                   $"{stats.Records} record(s) · {stats.Unchanged} unchanged · {stats.Added} added · " +
                   $"{stats.Updated} updated";
        if (stats.FailedTables > 0)
        {
            text += $" · {stats.FailedTables} failed table(s)";
        }

        if (result.Import.Scan.Declarations.Count > 0)
        {
            text += $" · {result.Import.Scan.Declarations.Count} item(s)";
        }

        if (result.Problems.Count > 0)
        {
            text += $" · {result.Problems.Count} problem(s)";
        }

        return text;
    }

    /// <summary>
    /// Keeps the FEISHU card honest without a network call: it reports whether the config
    /// and the secret exist, when the snapshot was last touched, and the last saved
    /// reconciliation.
    /// </summary>
    /// <summary>Repository state for the Connect panel; null when this window was built without Git.</summary>
    public GitSession? GitRepository => _git;

    public bool HasGitSession => _git is not null;

    public string GitRepositoryText => _git switch
    {
        null => "Git is not available in this window.",
        { HasRepository: false } => "No repository found above this folder.",
        var session => session.RepositoryRoot
    };

    /// <summary>True while the open folder has no repository, so the card can offer to create one.</summary>
    public bool GitNeedsRepository => _git is { HasRepository: false };

    /// <summary>True when git itself answered with a refusal worth showing verbatim.</summary>
    public bool GitDiagnosticVisible => _git is { DiagnosticText.Length: > 0 };

    private void OnGitStatusChanged(object? sender, EventArgs e)
    {
        RebuildRowMenus();
        OnPropertyChanged(nameof(GitNeedsRepository));
        OnPropertyChanged(nameof(GitDiagnosticVisible));
        OnPropertyChanged(nameof(GitRepositoryText));
    }

    private async Task RefreshGitRepositoryAsync(string rootPath)
    {
        if (_git is null)
        {
            return;
        }

        try
        {
            await _git.RefreshAsync(rootPath).ConfigureAwait(true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            _reportStatus($"The Git repository could not be read: {exception.Message}");
        }

        OnPropertyChanged(nameof(GitRepositoryText));
    }

    [RelayCommand]
    private async Task RefreshGitRepositoryAsync()
    {
        var root = _scannedRoot.Length > 0 ? _scannedRoot : _getActivePath();
        if (string.IsNullOrWhiteSpace(root))
        {
            _reportStatus("Open a folder before refreshing the Git status.");
            return;
        }

        await RefreshGitRepositoryAsync(root);
        _reportStatus(_git?.StatusText ?? "Git is not available in this window.");
    }

    /// <summary>Binds an explicit repository root, which is what worktrees and monorepos need.</summary>
    [RelayCommand]
    private async Task ChooseGitRepositoryAsync()
    {
        if (_git is null)
        {
            return;
        }

        var folder = await _pickFolder().ConfigureAwait(true);
        if (string.IsNullOrWhiteSpace(folder))
        {
            return;
        }

        await _git.BindRepositoryAsync(folder).ConfigureAwait(true);
        OnPropertyChanged(nameof(GitRepositoryText));
    }

    /// <summary>
    /// Creates a repository in the open folder. A project that is not a repository yet otherwise shows
    /// no Git entry anywhere, which reads as a missing feature rather than an empty state.
    /// </summary>
    [RelayCommand]
    private async Task InitializeGitRepositoryAsync()
    {
        if (_git is null)
        {
            return;
        }

        await _git.InitializeRepositoryAsync().ConfigureAwait(true);
        OnPropertyChanged(nameof(GitNeedsRepository));
        OnPropertyChanged(nameof(GitDiagnosticVisible));
        OnPropertyChanged(nameof(GitRepositoryText));
        RebuildRowMenus();
    }

    /// <summary>Drops the explicit root so discovery decides again.</summary>
    [RelayCommand]
    private async Task ClearGitRepositoryAsync()
    {
        if (_git is null)
        {
            return;
        }

        await _git.BindRepositoryAsync(null).ConfigureAwait(true);
        OnPropertyChanged(nameof(GitRepositoryText));
    }

    /// <summary>Stores the pre-commit switch without touching the configured root.</summary>
    [RelayCommand]
    private async Task SaveGitCheckAsync()
    {
        if (_git is null)
        {
            return;
        }

        await _git.SaveCheckSettingAsync().ConfigureAwait(true);
    }

    [RelayCommand]
    private async Task OpenGitConfigAsync()
    {
        var path = _git?.ConfigPath;
        if (string.IsNullOrWhiteSpace(path))
        {
            _reportStatus("Open a project folder before opening the Git settings.");
            return;
        }

        await _openSource(path).ConfigureAwait(true);
    }

    /// <summary>Repository-wide commit, for the panel rather than for one row.</summary>
    [RelayCommand]
    private async Task CommitAllToGitAsync()
    {
        if (_git is null)
        {
            return;
        }

        await _git.CommitAsync([]).ConfigureAwait(true);
        OnPropertyChanged(nameof(GitRepositoryText));
    }

    /// <summary>
    /// The pre-commit gate: a commit must not land while the trace graph contradicts itself. Returns
    /// the reason to block, or null to let the commit proceed.
    /// </summary>
    public async Task<string?> CheckTraceGateAsync(CancellationToken cancellationToken)
    {
        if (_scannedRoot.Length == 0)
        {
            return null;
        }

        try
        {
            var report = await TraceGate.RunAsync(_scannedRoot, cancellationToken).ConfigureAwait(true);
            if (report.Pass)
            {
                return null;
            }

            var first = report.Findings.FirstOrDefault(finding => finding.IsError);
            return $"Commit blocked by the trace gate ({report.ErrorCount} error(s)): {first?.Message} " +
                   "Fix the graph, or turn the check off in the repository section to commit anyway.";
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return $"The trace gate could not run: {exception.Message}";
        }
    }

    private async Task RefreshFeishuCardAsync()
    {
        FeishuRows.Clear();
        OnPropertyChanged(nameof(HasFeishuRows));
        FeishuReconciliationPath = string.Empty;
        HasFeishuReconciliation = false;
        FeishuDocumentRows.Clear();
        OnPropertyChanged(nameof(HasFeishuDocRows));
        HasFeishuDocuments = false;
        FeishuDocsSummary = string.Empty;
        FeishuDocPreview = string.Empty;
        HasFeishuDocPreview = false;

        var root = _scannedRoot.Length > 0 ? _scannedRoot : _getActivePath();
        if (string.IsNullOrWhiteSpace(root))
        {
            FeishuStatusText = "Open a folder to enable Feishu sync.";
            FeishuSummaryText = string.Empty;
            FeishuReconciliationText = string.Empty;
            return;
        }

        var configPath = FeishuProjectConfigStore.GetConfigPath(root);
        if (!File.Exists(configPath))
        {
            FeishuStatusText = $"No Feishu config. Create {configPath} to bind Bitable tables.";
            FeishuSummaryText = string.Empty;
            FeishuReconciliationText = string.Empty;
            return;
        }

        FeishuProjectConfig config;
        try
        {
            config = await FeishuProjectConfigStore.LoadAsync(configPath);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
                                             or System.Text.Json.JsonException)
        {
            FeishuStatusText = $"The Feishu config could not be read: {exception.Message}";
            FeishuSummaryText = string.Empty;
            FeishuReconciliationText = string.Empty;
            return;
        }

        if (string.IsNullOrWhiteSpace(config.AppId) ||
            (config.Tables.Count == 0 && config.Documents.Count == 0))
        {
            FeishuStatusText = "The Feishu config has no app id, no table bindings and no documents.";
            FeishuSummaryText = string.Empty;
            FeishuReconciliationText = string.Empty;
            return;
        }

        try
        {
            var secret = await FeishuSecretStores.CreateForProject(root).GetSecretAsync(config.AppId);
            FeishuStatusText = string.IsNullOrWhiteSpace(secret)
                ? $"Configured for {config.Tables.Count} table(s) and {config.Documents.Count} document(s), " +
                  $"but no app secret. Set {EnvironmentFeishuSecretStore.VariableName} or write " +
                  $"{FileFeishuSecretStore.GetPath(root)} with mode 0600."
                : $"Configured · {config.Tables.Count} table(s) · {config.Documents.Count} document(s) · app {config.AppId}";
            if (!string.IsNullOrWhiteSpace(secret) && !OperatingSystem.IsWindows())
            {
                var file = new FileFeishuSecretStore(root);
                await file.GetSecretAsync(config.AppId);
                if (file.PermissionWarning is { Length: > 0 } warning)
                {
                    FeishuStatusText = $"{FeishuStatusText} · {warning}";
                }
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
                                             or PlatformNotSupportedException)
        {
            FeishuStatusText = $"Feishu secrets are not available: {exception.Message}";
        }

        var state = await FeishuSyncState.LoadAsync(FeishuSyncState.GetPath(root));
        if (state.Records.Count == 0)
        {
            FeishuSummaryText = "Never synced.";
        }
        else
        {
            var lastSeen = state.Records.Max(record => record.LastSeenAt);
            var stale = TraceSyncFreshness.IsStale(lastSeen, DateTimeOffset.UtcNow, TraceSyncFreshness.DefaultThreshold)
                ? "Stale · "
                : string.Empty;
            FeishuSummaryText = $"{stale}Last sync {lastSeen.ToLocalTime():yyyy-MM-dd HH:mm} · " +
                                $"{state.Records.Count} record(s) in the snapshot";
        }

        var pendingFeishu = await RelayInbox.CountAsync(root, RelaySource.Feishu);
        if (pendingFeishu > 0)
        {
            FeishuSummaryText += $" · {pendingFeishu} relay event(s)";
        }

        await RefreshFeishuDocsAsync(root, config);

        var reportPath = FeishuReconciliationStore.GetPath(root);
        var report = await FeishuReconciliationStore.LoadAsync(reportPath);
        if (report is null)
        {
            FeishuReconciliationText = "No reconciliation recorded yet.";
            return;
        }

        var reconciliation = report.Reconciliation;
        FeishuReconciliationText =
            $"Checked {report.GeneratedAt.ToLocalTime():yyyy-MM-dd HH:mm} · " +
            $"{reconciliation.MissingLocally.Count} remote only · " +
            $"{reconciliation.MissingRemotely.Count} local only · " +
            $"{reconciliation.Drifted.Count} drifted";
        FeishuReconciliationPath = reportPath;
        HasFeishuReconciliation = true;

        foreach (var entry in reconciliation.MissingLocally)
        {
            FeishuRows.Add(CreateFeishuRow(entry, "remote only"));
        }

        foreach (var entry in reconciliation.MissingRemotely)
        {
            FeishuRows.Add(CreateFeishuRow(entry, "local only"));
        }

        foreach (var entry in reconciliation.Drifted)
        {
            FeishuRows.Add(CreateFeishuRow(entry, "drifted"));
        }

        OnPropertyChanged(nameof(HasFeishuRows));
    }

    private TraceFeishuDiffRowViewModel CreateFeishuRow(FeishuReconciliationEntry entry, string difference) =>
        new(entry, difference, _nodesById.ContainsKey(TraceIdentity.CreateKey(entry.ItemId)), LocateFeishuItem);

    private void LocateFeishuItem(string id)
    {
        if (_nodesById.TryGetValue(TraceIdentity.CreateKey(id), out var node))
        {
            SelectNode(node);
        }
    }

    /// <summary>
    /// Writes one verified_by relation through the shared link editor, then rescans so the
    /// matrix, the chain and the suspect state all come from the same new graph.
    /// </summary>
    private async Task EditCoverageLinkAsync(
        TraceTestCoverageRowViewModel row,
        TraceRelationKind relation,
        string testId,
        bool remove)
    {
        var root = _scannedRoot.Length > 0 ? _scannedRoot : _getActivePath();
        if (string.IsNullOrWhiteSpace(root))
        {
            return;
        }

        if (!_nodesById.TryGetValue(TraceIdentity.CreateKey(row.Id), out var node))
        {
            StatusText = $"'{row.Id}' is no longer in the graph; rescan before editing it.";
            _reportStatus(StatusText);
            return;
        }

        if (!File.Exists(node.SourcePath))
        {
            StatusText = $"'{row.Id}' comes from {node.SourceText}, which is not a Markdown file this surface can edit.";
            _reportStatus(StatusText);
            return;
        }

        try
        {
            var result = remove
                ? await TraceLinkEditor.RemoveAsync(node.SourcePath, node.Node.Id, relation, testId)
                : await TraceLinkEditor.AddAsync(node.SourcePath, node.Node.Id, relation, testId);
            if (result.Changed)
            {
                await new TraceAuditLog(root).AppendAsync(
                    remove ? TraceAuditActions.TraceUnlink : TraceAuditActions.TraceLink,
                    Path.GetRelativePath(root, result.FilePath),
                    $"{result.NodeId} {result.Relation.ToDeclarationName()} {result.Target}",
                    DateTimeOffset.UtcNow);
                await TraceLinkEditHistory.AppendAsync(
                    TraceLinkEditHistory.GetPath(root),
                    TraceLinkEditSnapshot.From(result, DateTimeOffset.UtcNow));
                await ScanAsync(root);
                Coverage.SelectCellById(row.Id, testId);
            }

            StatusText = result.Message;
            _reportStatus(StatusText);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
                                             or InvalidOperationException or ArgumentException
                                             or System.Text.Json.JsonException)
        {
            StatusText = exception.Message;
            _reportStatus(StatusText);
        }
    }

    /// <summary>
    /// Writes one verified_by edit per selected requirement, then rescans once so the
    /// matrix reflects all of them at the same moment.
    /// </summary>
    private async Task EditCoverageLinksAsync(IReadOnlyList<string> rowIds, string testId, bool remove)
    {
        var root = _scannedRoot.Length > 0 ? _scannedRoot : _getActivePath();
        if (string.IsNullOrWhiteSpace(root))
        {
            return;
        }

        try
        {
            var changed = 0;
            var skipped = 0;
            foreach (var rowId in rowIds)
            {
                if (!_nodesById.TryGetValue(TraceIdentity.CreateKey(rowId), out var node) ||
                    !File.Exists(node.SourcePath))
                {
                    skipped++;
                    continue;
                }

                var result = remove
                    ? await TraceLinkEditor.RemoveAsync(node.SourcePath, node.Node.Id, TraceRelationKind.VerifiedBy, testId)
                    : await TraceLinkEditor.AddAsync(node.SourcePath, node.Node.Id, TraceRelationKind.VerifiedBy, testId);
                if (!result.Changed)
                {
                    continue;
                }

                changed++;
                await new TraceAuditLog(root).AppendAsync(
                    remove ? TraceAuditActions.TraceUnlink : TraceAuditActions.TraceLink,
                    Path.GetRelativePath(root, result.FilePath),
                    $"{result.NodeId} {result.Relation.ToDeclarationName()} {result.Target}",
                    DateTimeOffset.UtcNow);
                await TraceLinkEditHistory.AppendAsync(
                    TraceLinkEditHistory.GetPath(root),
                    TraceLinkEditSnapshot.From(result, DateTimeOffset.UtcNow));
            }

            if (changed > 0)
            {
                await ScanAsync(root);
            }

            StatusText = changed == 0
                ? "Nothing to change."
                : $"{(remove ? "Unlinked" : "Linked")} verified_by {testId} on {changed} item(s)" +
                  (skipped > 0 ? $"; {skipped} skipped" : string.Empty) + ".";
            _reportStatus(StatusText);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
                                             or InvalidOperationException or ArgumentException
                                             or System.Text.Json.JsonException)
        {
            StatusText = exception.Message;
            _reportStatus(StatusText);
        }
    }

    /// <summary>One click restores the file text captured before the newest link edit.</summary>
    private async Task UndoCoverageEditAsync()
    {
        var root = _scannedRoot.Length > 0 ? _scannedRoot : _getActivePath();
        if (string.IsNullOrWhiteSpace(root))
        {
            return;
        }

        try
        {
            var result = await TraceLinkEditHistory.UndoLastAsync(root);
            if (!result.Restored)
            {
                StatusText = result.Message;
                _reportStatus(StatusText);
                await RefreshCoverageUndoAsync();
                return;
            }

            if (result.Entry is { } entry)
            {
                await new TraceAuditLog(root).AppendAsync(
                    TraceAuditActions.TraceUndo,
                    Path.GetRelativePath(root, entry.FilePath),
                    $"{entry.NodeId} {entry.Relation} {entry.Target}",
                    DateTimeOffset.UtcNow);
            }

            await ScanAsync(root);
            StatusText = result.Message;
            _reportStatus(StatusText);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
                                             or InvalidOperationException or ArgumentException
                                             or System.Text.Json.JsonException)
        {
            StatusText = exception.Message;
            _reportStatus(StatusText);
        }
    }

    /// <summary>Restores one snapshot chosen from the history list.</summary>
    private async Task UndoCoverageEntryAsync(string entryId)
    {
        var root = _scannedRoot.Length > 0 ? _scannedRoot : _getActivePath();
        if (string.IsNullOrWhiteSpace(root))
        {
            return;
        }

        try
        {
            var result = await TraceLinkEditHistory.UndoAsync(root, entryId);
            if (result.Restored && result.Entry is { } entry)
            {
                await new TraceAuditLog(root).AppendAsync(
                    TraceAuditActions.TraceUndo,
                    Path.GetRelativePath(root, entry.FilePath),
                    $"{entry.NodeId} {entry.Relation} {entry.Target}",
                    DateTimeOffset.UtcNow);
                await ScanAsync(root);
            }
            else
            {
                await RefreshCoverageUndoAsync();
            }

            StatusText = result.Message;
            _reportStatus(StatusText);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
                                             or InvalidOperationException or ArgumentException
                                             or System.Text.Json.JsonException)
        {
            StatusText = exception.Message;
            _reportStatus(StatusText);
        }
    }

    /// <summary>Restores the snapshots ticked in the history list.</summary>
    private async Task UndoCoverageEntriesAsync(IReadOnlyList<string> entryIds)
    {
        var root = _scannedRoot.Length > 0 ? _scannedRoot : _getActivePath();
        if (string.IsNullOrWhiteSpace(root))
        {
            return;
        }

        try
        {
            var result = await TraceLinkEditHistory.UndoManyAsync(root, entryIds);
            if (result.Restored)
            {
                await new TraceAuditLog(root).AppendAsync(
                    TraceAuditActions.TraceUndo,
                    ".",
                    $"{entryIds.Count} snapshot(s)",
                    DateTimeOffset.UtcNow);
                await ScanAsync(root);
            }
            else
            {
                await RefreshCoverageUndoAsync();
            }

            StatusText = result.Message;
            _reportStatus(StatusText);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
                                             or InvalidOperationException or ArgumentException
                                             or System.Text.Json.JsonException)
        {
            StatusText = exception.Message;
            _reportStatus(StatusText);
        }
    }

    private async Task RefreshCoverageUndoAsync()
    {
        var root = _scannedRoot.Length > 0 ? _scannedRoot : _getActivePath();
        if (string.IsNullOrWhiteSpace(root))
        {
            Coverage.SetUndoState(false, string.Empty);
            Coverage.SetHistory([]);
            return;
        }

        var entries = await TraceLinkEditHistory.ListAsync(root);
        if (entries.Count == 0)
        {
            Coverage.SetUndoState(false, string.Empty);
            Coverage.SetHistory([]);
            return;
        }

        var last = entries[0];
        Coverage.SetUndoState(
            true,
            $"Restore {Path.GetFileName(last.FilePath)} to the text before '{last.NodeId} {last.Relation} {last.Target}'.");
        Coverage.SetHistory(entries);
    }

    private static string DescribeGitLabResult(GitLabSyncResult result)
    {
        var stats = result.Stats;
        var text = $"GitLab {result.Outcome.ToString().ToLowerInvariant()}: {stats.Issues} issue(s) · " +
                   $"{stats.Unchanged} unchanged · {stats.Added} added · {stats.Updated} updated · " +
                   $"{stats.MergeRequests} merged MR(s)";
        if (stats.FailedRequests > 0)
        {
            text += $" · {stats.FailedRequests} failed request(s)";
        }

        if (result.Import.Scan.Declarations.Count > 0)
        {
            text += $" · {result.Import.Scan.Declarations.Count} item(s)";
        }

        if (result.Problems.Count > 0)
        {
            text += $" · {result.Problems.Count} problem(s)";
        }

        return text;
    }

    /// <summary>
    /// Keeps the GITLAB card honest without a network call: config parsing, token presence
    /// and the last snapshot/reconciliation files. It never reads the remote project.
    /// </summary>
    private async Task RefreshGitLabCardAsync()
    {
        GitLabRows.Clear();
        OnPropertyChanged(nameof(HasGitLabRows));
        GitLabReconciliationPath = string.Empty;
        HasGitLabReconciliation = false;

        var root = _scannedRoot.Length > 0 ? _scannedRoot : _getActivePath();
        if (string.IsNullOrWhiteSpace(root))
        {
            GitLabStatusText = "Open a folder to enable GitLab sync.";
            GitLabSummaryText = string.Empty;
            GitLabReconciliationText = string.Empty;
            return;
        }

        var configPath = GitLabProjectConfigStore.GetConfigPath(root);
        if (!File.Exists(configPath))
        {
            GitLabStatusText = $"No GitLab config. Create {configPath} to bind a project.";
            GitLabSummaryText = string.Empty;
            GitLabReconciliationText = string.Empty;
            return;
        }

        GitLabProjectConfig config;
        try
        {
            config = await GitLabProjectConfigStore.LoadAsync(configPath);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
                                             or System.Text.Json.JsonException)
        {
            GitLabStatusText = $"The GitLab config could not be read: {exception.Message}";
            GitLabSummaryText = string.Empty;
            GitLabReconciliationText = string.Empty;
            return;
        }

        var validation = config.Validate();
        if (validation.Count > 0)
        {
            GitLabStatusText = $"The GitLab config is incomplete: {validation[0]}";
            GitLabSummaryText = string.Empty;
            GitLabReconciliationText = string.Empty;
            return;
        }

        try
        {
            var token = await GitLabTokenStores.CreateForProject(root).GetTokenAsync();
            GitLabStatusText = string.IsNullOrWhiteSpace(token)
                ? $"GitLab project '{config.Project}' but no token. Set {EnvironmentGitLabTokenStore.VariableName} " +
                  $"or write {FileGitLabTokenStore.GetPath(root)} with mode 0600."
                : $"GitLab project '{config.Project}' at {config.BaseUrl}.";
            if (string.IsNullOrWhiteSpace(token))
            {
                var file = new FileGitLabTokenStore(root);
                _ = await file.GetTokenAsync();
                if (file.PermissionWarning is { } warning)
                {
                    GitLabStatusText = $"{GitLabStatusText} · {warning}";
                }
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
                                             or InvalidOperationException)
        {
            GitLabStatusText = $"GitLab token is not available: {exception.Message}";
        }

        var state = await GitLabSyncState.LoadAsync(GitLabSyncState.GetPath(root));
        if (state.LastSyncAt is null)
        {
            GitLabSummaryText = "Never synced.";
        }
        else
        {
            var stale = TraceSyncFreshness.IsStale(
                    state.LastSyncAt,
                    DateTimeOffset.UtcNow,
                    TraceSyncFreshness.DefaultThreshold)
                ? "Stale · "
                : string.Empty;
            GitLabSummaryText = $"{stale}Last sync {state.LastSyncAt.Value.ToLocalTime():yyyy-MM-dd HH:mm} · " +
                                $"{state.Issues.Count(record => record.ItemId.Length > 0)} issue(s) · " +
                                $"{state.MergeRequests.Count(request => request.IsMerged)} merged MR(s)";
        }

        var pendingGitLab = await RelayInbox.CountAsync(root, RelaySource.GitLab);
        if (pendingGitLab > 0)
        {
            GitLabSummaryText += $" · {pendingGitLab} relay event(s)";
        }

        var reportPath = GitLabReconciliationStore.GetPath(root);
        var report = await GitLabReconciliationStore.LoadAsync(reportPath);
        if (report is null)
        {
            GitLabReconciliationText = "No reconciliation recorded yet.";
            return;
        }

        var reconciliation = report.Reconciliation;
        GitLabReconciliationText =
            $"Checked {report.GeneratedAt.ToLocalTime():yyyy-MM-dd HH:mm} · " +
            $"{reconciliation.MissingLocally.Count} remote only · " +
            $"{reconciliation.MissingRemotely.Count} local only · " +
            $"{reconciliation.Drifted.Count} drifted";
        GitLabReconciliationPath = reportPath;
        HasGitLabReconciliation = true;

        foreach (var entry in reconciliation.MissingLocally)
        {
            GitLabRows.Add(CreateGitLabRow(entry, "remote only"));
        }

        foreach (var entry in reconciliation.MissingRemotely)
        {
            GitLabRows.Add(CreateGitLabRow(entry, "local only"));
        }

        foreach (var entry in reconciliation.Drifted)
        {
            GitLabRows.Add(CreateGitLabRow(entry, "drifted"));
        }

        OnPropertyChanged(nameof(HasGitLabRows));
    }

    private TraceGitLabDiffRowViewModel CreateGitLabRow(GitLabReconciliationEntry entry, string difference) =>
        new(entry, difference, _nodesById.ContainsKey(TraceIdentity.CreateKey(entry.ItemId)), LocateGitLabItem);

    private void LocateGitLabItem(string id)
    {
        if (_nodesById.TryGetValue(TraceIdentity.CreateKey(id), out var node))
        {
            SelectNode(node);
        }
    }

    private async Task RefreshFeishuDocsAsync(string root, FeishuProjectConfig config)
    {
        HasFeishuDocuments = config.Documents.Count > 0;
        if (!HasFeishuDocuments)
        {
            return;
        }

        var cache = await FeishuDocumentCache.LoadAsync(FeishuDocumentCache.GetPath(root));
        foreach (var binding in config.Documents)
        {
            FeishuDocumentRows.Add(new TraceFeishuDocRowViewModel(
                binding,
                cache.Find(binding.Token),
                ShowFeishuDocument));
        }

        OnPropertyChanged(nameof(HasFeishuDocRows));
        var read = FeishuDocumentRows.Count(row => row.IsRead);
        if (read == 0)
        {
            FeishuDocsSummary = $"{config.Documents.Count} document(s) bound · not read yet";
            return;
        }

        var lastRead = FeishuDocumentRows
            .Where(row => row.IsRead)
            .Max(row => row.FetchedAt);
        FeishuDocsSummary =
            $"{read}/{config.Documents.Count} document(s) · " +
            $"{FeishuDocumentRows.Sum(row => row.BlockCount)} block(s) · " +
            $"read {lastRead.ToLocalTime():yyyy-MM-dd HH:mm}";
    }

    private void ShowFeishuDocument(TraceFeishuDocRowViewModel row)
    {
        FeishuDocPreview = row.Preview;
        HasFeishuDocPreview = row.HasPreview;
    }

    [RelayCommand]
    private async Task OpenSourceAsync()
    {
        if (_selectedNode is null)
        {
            return;
        }

        await _openSource(_selectedNode.Node.Source.FilePath);
    }

    /// <summary>
    /// Pins the audit chain into a file that is meant to be committed. The chain alone is only
    /// tamper-evident; once a head is committed, rebuilding the log stops matching it.
    /// </summary>
    private async Task<string> AnchorAuditAsync(string baselineId)
    {
        try
        {
            using var key = new TraceApprovalStore(_scannedRoot).TryLoadLocalKey();
            var record = await TraceAuditAnchors.CaptureAsync(
                _scannedRoot,
                key,
                baselineId,
                _baseline?.GraphDigest ?? string.Empty).ConfigureAwait(true);
            new TraceAnchorStore(_scannedRoot).Write(record);
            await TryAuditAsync(
                TraceAuditActions.AuditAnchor,
                baselineId,
                key is null ? "unsigned anchor" : $"signed by {key.KeyId[..Math.Min(8, key.KeyId.Length)]}");
            await RefreshAuditAsync();
            return key is null ? "Audit chain anchored (unsigned)." : "Audit chain anchored.";
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
                                             or CryptographicException or InvalidOperationException)
        {
            return $"Audit anchor could not be written: {exception.Message}";
        }
    }

    private bool CanFreezeBaseline() =>
        !_graph.IsEmpty && _scannedRoot.Length > 0 && _assurance.ErrorCount == 0 &&
        _documents.All(document => document.IsApproved);

    [RelayCommand(CanExecute = nameof(CanFreezeBaseline))]
    private async Task FreezeBaselineAsync()
    {
        if (_scannedRoot.Length == 0 || _graph.IsEmpty)
        {
            return;
        }

        var gate = await CheckApprovalAsync(ApprovalKind.BaselineFreeze);
        if (!gate.Allowed)
        {
            BaselineStatusText = $"Blocked: {gate.Reason}";
            _reportStatus(BaselineStatusText);
            return;
        }

        BaselineStatusText = "Freezing...";
        try
        {
            var policy = TraceEvidencePolicy.Load(_scannedRoot);
            if (!policy.IsValid)
            {
                BaselineStatusText =
                    $"Freeze blocked: evidence policy is invalid. {string.Join(" ", policy.Diagnostics.Select(item => item.Message))}";
                _reportStatus(BaselineStatusText);
                return;
            }

            var executionContext = TraceBaselineExecutionContext.Create(
                TraceBaselineExecutionContext.CurrentToolVersion,
                SelectedTemplate?.Id ?? string.Empty,
                Aspice31EvidenceCatalog.CatalogVersion,
                _ruleConfiguration.Serialize(),
                policy.RawJson);
            var verificationRuns = TraceVerificationRunStore.Load(_scannedRoot).Runs;
            var store = new TraceBaselineStore(_scannedRoot);
            var result = await store.FreezeAsync(
                _graph,
                _lastScanRevision,
                DateTimeOffset.Now,
                _documents,
                executionContext,
                cancellationToken: default,
                verificationRuns: verificationRuns);
            if (!result.Frozen)
            {
                BaselineStatusText = $"Freeze blocked by {result.Blockers.Count} blocker(s).";
                _reportStatus(BaselineStatusText);
                return;
            }

            _baseline = result.Baseline;
            UpdateBaselineSummary();
            UpdateConfigurationSummary();
            RefreshAssurance(_graph);
            BaselineStatusText = $"Frozen {_baseline!.BaselineId}.";
            _reportStatus($"Baseline frozen. {BaselineStatusText}");
            ShowImpactCommand.NotifyCanExecuteChanged();
            await TryAuditAsync(
                TraceAuditActions.BaselineFreeze,
                _baseline.BaselineId,
                $"{_baseline.NodeCount} item(s) · {_baseline.RelationCount} link(s)");
            await RefreshAuditAsync();
            await RefreshReviewsAsync();
            RefreshNextStep();
            BaselineStatusText = $"{BaselineStatusText} {await AnchorAuditAsync(_baseline.BaselineId)}";
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
                                             or InvalidOperationException or InvalidDataException)
        {
            BaselineStatusText = $"Freeze failed: {exception.Message}";
            _reportStatus(BaselineStatusText);
        }
    }

    [RelayCommand]
    private async Task ExportReviewAsync()
    {
        if (_baseline is null || _scannedRoot.Length == 0)
        {
            ExportStatusText = "Freeze a baseline before exporting review documents.";
            _reportStatus(ExportStatusText);
            return;
        }

        var formats = new List<TraceExportFormat>();
        if (ExportHtml)
        {
            formats.Add(TraceExportFormat.Html);
        }

        if (ExportDocx)
        {
            formats.Add(TraceExportFormat.Docx);
        }

        if (ExportXlsx)
        {
            formats.Add(TraceExportFormat.Xlsx);
        }

        if (ExportPdf)
        {
            formats.Add(TraceExportFormat.Pdf);
        }

        if (formats.Count == 0)
        {
            ExportStatusText = "Select at least one format.";
            return;
        }

        ExportTitle = "Exporting review package...";
        ExportStatusText = string.Join(", ", formats);
        HasExport = false;
        try
        {
            var result = await new TraceReviewExporter(_scannedRoot).ExportAsync(
                _baseline,
                formats,
                DateTimeOffset.Now);
            ExportTitle = $"{result.Files.Count} format(s) exported · {result.BaselineId}";
            ExportStatusText = string.Join(" · ", result.Files.Select(file => file.Name));
            ExportPathText = result.DirectoryPath;
            HasExport = true;
            _reportStatus($"Review package exported to {result.DirectoryPath}");
            await TryAuditAsync(
                TraceAuditActions.ReviewExport,
                result.BaselineId,
                string.Join(", ", result.Files.Select(file => file.Name)));
            await RefreshAuditAsync();
            RefreshNextStep();
        }
        catch (Exception exception)
        {
            ExportTitle = "Review export failed";
            ExportStatusText = exception.Message;
            ExportPathText = string.Empty;
            _reportStatus($"Review export failed: {exception.Message}");
        }
    }

    [RelayCommand]
    private async Task OpenExportAsync()
    {
        if (HasExport && Directory.Exists(ExportPathText))
        {
            await _openSource(ExportPathText);
        }
    }

    [RelayCommand]
    private async Task ExportTemplateAsync()
    {
        if (_scannedRoot.Length == 0 || _graph.IsEmpty)
        {
            TemplateExportTitle = "No graph to export";
            TemplateExportStatus = "Open a folder with polypane declarations first.";
            _reportStatus(TemplateExportStatus);
            return;
        }

        var template = await _pickExcelTemplate(_scannedRoot);
        if (string.IsNullOrWhiteSpace(template))
        {
            return;
        }

        if (!string.Equals(Path.GetExtension(template), ".xlsx", StringComparison.OrdinalIgnoreCase))
        {
            TemplateExportTitle = "Select an .xlsx template";
            TemplateExportStatus = $"'{Path.GetExtension(template)}' files cannot be filled; select an .xlsx file.";
            _reportStatus(TemplateExportStatus);
            return;
        }

        var target = Path.Combine(_scannedRoot, "exports", "trace-template.xlsx");
        try
        {
            var result = TraceExcelTemplateExporter.ExportFile(template, target, _graph);
            TemplateExportTitle = $"{result.NodeCount} node(s) · {result.LinkCount} link(s) · {result.SheetCount} sheet(s)";
            TemplateExportStatus = result.Notes.Count == 0
                ? $"Filled {Path.GetFileName(template)} · sha256 {result.Hash[..12]}"
                : string.Join(" ", result.Notes);
            TemplateExportPath = result.Path;
            HasTemplateExport = true;
            _reportStatus($"Template exported to {result.Path}");
            await TryAuditAsync(
                TraceAuditActions.ReviewExport,
                "template",
                Path.GetFileName(template));
            await RefreshAuditAsync();
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException
                                             or IOException or UnauthorizedAccessException
                                             or OpenXmlPackageException or FileFormatException)
        {
            TemplateExportTitle = "Template export failed";
            TemplateExportStatus = exception.Message;
            _reportStatus($"Template export failed: {exception.Message}");
        }
    }

    [RelayCommand]
    private async Task OpenTemplateExportAsync()
    {
        if (HasTemplateExport && File.Exists(TemplateExportPath))
        {
            await _openSource(Path.GetDirectoryName(TemplateExportPath)!);
        }
    }

    [RelayCommand]
    private async Task ExportReqifAsync()
    {
        if (_baseline is null || _scannedRoot.Length == 0)
        {
            ReqifTitle = "No ReqIF export yet";
            ReqifStatusText = "Freeze a baseline before exporting the ReqIF exchange file.";
            _reportStatus(ReqifStatusText);
            return;
        }

        var gate = await CheckApprovalAsync(ApprovalKind.ReqifExport);
        if (!gate.Allowed)
        {
            ReqifTitle = "ReqIF export blocked";
            ReqifStatusText = gate.Reason;
            _reportStatus($"ReqIF export blocked: {gate.Reason}");
            return;
        }

        ReqifTitle = "Exporting ReqIF...";
        ReqifStatusText = "Writing trace.reqif, the ID mapping and the manifest.";
        HasReqifExport = false;
        try
        {
            var result = await new TraceReqifExporter(_scannedRoot).ExportAsync(
                _baseline,
                DateTimeOffset.Now);
            ReqifTitle = $"{result.ItemCount} items · {result.RelationCount} links · self-check passed";
            ReqifStatusText = result.SkippedRelationCount == 0
                ? "trace.reqif · reqif-mapping.csv · manifest"
                : $"trace.reqif · reqif-mapping.csv · manifest · {result.SkippedRelationCount} dangling link(s) skipped";
            ReqifPathText = result.DirectoryPath;
            HasReqifExport = true;
            _reportStatus($"ReqIF exported to {result.DirectoryPath}");
            await TryAuditAsync(
                TraceAuditActions.ReqifExport,
                result.BaselineId,
                $"{result.ItemCount} item(s) · {result.RelationCount} link(s) · self-check passed");
            await RefreshAuditAsync();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
                                             or InvalidOperationException or InvalidDataException
                                             or ArgumentException)
        {
            ReqifTitle = "ReqIF export failed";
            ReqifStatusText = exception.Message;
            ReqifPathText = string.Empty;
            HasReqifExport = false;
            _reportStatus($"ReqIF export failed: {exception.Message}");
        }
    }

    [RelayCommand]
    private async Task OpenReqifAsync()
    {
        if (HasReqifExport && Directory.Exists(ReqifPathText))
        {
            await _openSource(ReqifPathText);
        }
    }

    private async Task LoadRuleConfigurationAsync(string root, CancellationToken cancellationToken)
    {
        try
        {
            _ruleConfiguration = await new TraceRuleConfigurationStore(root).LoadAsync(cancellationToken);
            RuleStatusText = _ruleConfiguration.HasOverrides
                ? "Project overrides loaded from .polypane/trace/config.json."
                : "Built-in rule set.";
        }
        catch (Exception exception) when (exception is InvalidDataException or IOException
                                             or UnauthorizedAccessException)
        {
            _ruleConfiguration = TraceRuleConfiguration.Default;
            RuleStatusText = $"Rule configuration ignored: {exception.Message}";
            _reportStatus(RuleStatusText);
        }

        RebuildRuleRows();
    }

    private void RebuildRuleRows()
    {
        RuleRows.Clear();
        foreach (var definition in TraceRuleCatalog.All)
        {
            RuleRows.Add(new TraceRuleRowViewModel(definition, _ruleConfiguration, OnRuleChanged));
        }

        UpdateRuleSummary();
    }

    /// <summary>
    /// A toggle or severity change is saved to the project configuration and the
    /// graph is rebuilt from the untailored scan, so findings always stay derived.
    /// </summary>
    private void OnRuleChanged(TraceRuleRowViewModel row)
    {
        try
        {
            _ruleConfiguration = _ruleConfiguration.With(row.Code, row.IsEnabled, row.Severity.Severity);
        }
        catch (ArgumentException exception)
        {
            RuleStatusText = exception.Message;
            return;
        }

        _ = PersistRuleConfigurationAsync();
        ReapplyRules();
    }

    private async Task PersistRuleConfigurationAsync()
    {
        if (_scannedRoot.Length == 0)
        {
            return;
        }

        try
        {
            await new TraceRuleConfigurationStore(_scannedRoot).SaveAsync(_ruleConfiguration);
            RuleStatusText = _ruleConfiguration.HasOverrides
                ? "Saved to .polypane/trace/config.json."
                : "Built-in rule set; the override file was removed.";
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            RuleStatusText = $"Rule configuration could not be saved: {exception.Message}";
        }
    }

    [RelayCommand]
    private async Task ResetRulesAsync()
    {
        _ruleConfiguration = TraceRuleConfiguration.Default;
        RebuildRuleRows();
        ReapplyRules();
        _reportStatus("Rule tailoring reset to the built-in set.");
        await PersistRuleConfigurationAsync();
    }

    private void ReapplyRules()
    {
        UpdateRuleSummary();
        if (_ruleSourceGraph is null)
        {
            return;
        }

        ApplyGraph(TraceRuleTailoring.Apply(_ruleSourceGraph, _ruleConfiguration));
    }

    private void UpdateRuleSummary()
    {
        var total = TraceRuleCatalog.All.Count;
        RuleSummary = _ruleConfiguration.HasOverrides
            ? $"{_ruleConfiguration.EnabledCount}/{total} active · {_ruleConfiguration.Settings.Count} override(s)"
            : $"{total}/{total} active · defaults";
    }

    private TraceReviewSession? _activeReview;
    private IReadOnlyList<TraceBaselineHeader> _reviewBaselines = [];

    [ObservableProperty]
    private string _reviewsHeader = "REVIEWS (0)";

    [ObservableProperty]
    private string _reviewStatusText = "No review sessions yet.";

    [ObservableProperty]
    private string _newReviewTitle = string.Empty;

    [ObservableProperty]
    private string _newReviewScope = string.Empty;

    [ObservableProperty]
    private TraceBaselineOptionViewModel? _selectedReviewBaseline;

    [ObservableProperty]
    private bool _hasActiveReview;

    [ObservableProperty]
    private bool _isActiveReviewOpen;

    [ObservableProperty]
    private string _activeReviewTitle = string.Empty;

    [ObservableProperty]
    private string _activeReviewMeta = string.Empty;

    [ObservableProperty]
    private string _newCommentItemId = string.Empty;

    [ObservableProperty]
    private string _newCommentText = string.Empty;

    [ObservableProperty]
    private TraceCommentKindOption? _selectedCommentKind;

    [ObservableProperty]
    private TraceOutcomeOption? _selectedOutcome;

    [ObservableProperty]
    private string _conclusionNotes = string.Empty;

    public ObservableCollection<TraceReviewRowViewModel> ReviewRows { get; } = [];
    public ObservableCollection<TraceBaselineOptionViewModel> ReviewBaselineOptions { get; } = [];
    public ObservableCollection<TraceReviewCommentRowViewModel> ReviewComments { get; } = [];

    public IReadOnlyList<TraceCommentKindOption> CommentKindOptions { get; } =
    [
        new(TraceReviewCommentKind.Comment, "Comment"),
        new(TraceReviewCommentKind.Concern, "Concern"),
        new(TraceReviewCommentKind.Decision, "Decision")
    ];

    public IReadOnlyList<TraceOutcomeOption> ReviewOutcomeOptions { get; } =
    [
        new(TraceReviewOutcome.Accepted, "Accepted"),
        new(TraceReviewOutcome.AcceptedWithFollowUp, "Accepted with follow-up"),
        new(TraceReviewOutcome.ReworkRequired, "Rework required"),
        new(TraceReviewOutcome.NoConclusion, "No conclusion")
    ];

    private async Task RefreshReviewsAsync(CancellationToken cancellationToken = default)
    {
        ReviewRows.Clear();
        ReviewBaselineOptions.Clear();
        if (_scannedRoot.Length == 0)
        {
            ReviewsHeader = "REVIEWS (0)";
            ReviewStatusText = "Scan a project to start reviews.";
            _activeReview = null;
            HasActiveReview = false;
            return;
        }

        try
        {
            _reviewBaselines = (await new TraceBaselineStore(_scannedRoot).LoadHeadersAsync(cancellationToken))
                .OrderByDescending(header => header.FrozenAt)
                .ToList();
            var previousBaseline = SelectedReviewBaseline?.Id;
            foreach (var header in _reviewBaselines)
            {
                ReviewBaselineOptions.Add(new TraceBaselineOptionViewModel(header));
            }

            SelectedReviewBaseline = ReviewBaselineOptions.FirstOrDefault(option => option.Id == previousBaseline)
                                     ?? ReviewBaselineOptions.FirstOrDefault();

            var store = new TraceReviewStore(_scannedRoot);
            var catalog = await store.ListSummariesAsync(cancellationToken);
            foreach (var summary in catalog.Entries)
            {
                ReviewRows.Add(new TraceReviewRowViewModel(summary, OpenReview));
            }

            ReviewsHeader = $"REVIEWS ({catalog.Entries.Count})";
            ReviewStatusText = catalog.Problems.Count > 0
                ? string.Join(" · ", catalog.Problems)
                : catalog.Entries.Count == 0
                    ? "No review sessions yet. Reviews are anchored to a frozen baseline."
                    : $"{catalog.Entries.Count(entry => entry.IsOpen)} open · " +
                      $"{catalog.Entries.Count(entry => !entry.IsOpen)} closed";

            if (_activeReview is not null)
            {
                var stillListed = catalog.Entries.Any(entry => entry.Id == _activeReview.Id);
                if (!stillListed)
                {
                    _activeReview = null;
                    HasActiveReview = false;
                }
                else
                {
                    _activeReview = await store.LoadAsync(_activeReview.Id, cancellationToken);
                    MapActiveReview();
                }
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
                                             or InvalidDataException or InvalidOperationException)
        {
            ReviewsHeader = "REVIEWS";
            ReviewStatusText = $"Reviews could not be loaded: {exception.Message}";
        }
    }

    /// <summary>The list only holds headers; the full session is parsed on demand.</summary>
    private void OpenReview(TraceReviewRowViewModel row) => _ = OpenReviewAsync(row);

    private async Task OpenReviewAsync(TraceReviewRowViewModel row)
    {
        try
        {
            _activeReview = await new TraceReviewStore(_scannedRoot).LoadAsync(row.Summary.Id);
            MapActiveReview();
        }
        catch (Exception exception) when (exception is InvalidDataException or IOException
                                             or UnauthorizedAccessException)
        {
            ReviewStatusText = $"Review {row.Summary.Id} could not be opened: {exception.Message}";
        }
    }

    private void MapActiveReview()
    {
        ReviewComments.Clear();
        if (_activeReview is not { } review)
        {
            HasActiveReview = false;
            IsActiveReviewOpen = false;
            return;
        }

        HasActiveReview = true;
        IsActiveReviewOpen = review.IsOpen;
        ActiveReviewTitle = review.Title;
        var scope = review.CoversWholeBaseline ? "whole baseline" : string.Join(", ", review.ItemIds);
        var outcome = review.Conclusion is { } recorded
            ? ReviewOutcomeOptions.FirstOrDefault(option => option.Outcome == recorded.Outcome)?.Label ??
              recorded.Outcome.ToString()
            : string.Empty;
        var closed = review.ClosedAt is { } closedAt
            ? $"closed {closedAt:yyyy-MM-dd HH:mm} by {review.ClosedBy} · {outcome}"
            : "open";
        var shortHash = review.BaselineContentHash.Length > 8
            ? review.BaselineContentHash[..8]
            : review.BaselineContentHash;
        ActiveReviewMeta = $"{review.Id} · {closed}\nBaseline {review.BaselineId} · {shortHash}\nScope: {scope}";
        foreach (var comment in review.Comments)
        {
            ReviewComments.Add(new TraceReviewCommentRowViewModel(comment, CreateSelection(comment.ItemId)));
        }

        if (review.Conclusion is { } conclusion)
        {
            SelectedOutcome = ReviewOutcomeOptions.FirstOrDefault(option => option.Outcome == conclusion.Outcome);
            ConclusionNotes = conclusion.Notes;
        }
    }

    [RelayCommand]
    private void CloseReviewDetail()
    {
        _activeReview = null;
        HasActiveReview = false;
        NewCommentItemId = string.Empty;
        NewCommentText = string.Empty;
    }

    [RelayCommand]
    private async Task CreateReviewAsync()
    {
        if (_scannedRoot.Length == 0)
        {
            ReviewStatusText = "Scan a project before starting a review.";
            return;
        }

        try
        {
            var selected = SelectedReviewBaseline;
            var baseline = selected is null
                ? _baseline
                : await new TraceBaselineStore(_scannedRoot).LoadByIdAsync(selected.Id);
            if (baseline is null)
            {
                ReviewStatusText = "Freeze a baseline before starting a review.";
                return;
            }

            var scope = NewReviewScope.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            var review = TraceReview.Create(NewReviewTitle, baseline, scope, Environment.UserName, DateTimeOffset.Now);
            await new TraceReviewStore(_scannedRoot).SaveAsync(review);
            await TryAuditAsync(
                TraceAuditActions.ReviewSessionOpen,
                review.Id,
                $"{review.Title} · {review.BaselineId} · {(review.CoversWholeBaseline ? "whole baseline" : $"{review.ItemIds.Count} item(s)")}");
            NewReviewTitle = string.Empty;
            NewReviewScope = string.Empty;
            _activeReview = review;
            MapActiveReview();
            await RefreshReviewsAsync();
            await RefreshAuditAsync();
            ReviewStatusText = $"Review {review.Id} created.";
            _reportStatus(ReviewStatusText);
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidDataException
                                             or IOException or InvalidOperationException)
        {
            ReviewStatusText = exception.Message;
            _reportStatus($"Review could not be created: {exception.Message}");
        }
    }

    [RelayCommand]
    private async Task AddReviewCommentAsync()
    {
        if (_activeReview is not { IsOpen: true } review)
        {
            return;
        }

        try
        {
            var baseline = await new TraceBaselineStore(_scannedRoot).LoadByIdAsync(review.BaselineId)
                           ?? _baseline;
            if (baseline is null)
            {
                ReviewStatusText = "The anchored baseline is not available.";
                return;
            }

            var kind = SelectedCommentKind?.Kind ?? TraceReviewCommentKind.Comment;
            _activeReview = TraceReview.AddComment(
                review,
                baseline,
                NewCommentItemId,
                kind,
                NewCommentText,
                Environment.UserName,
                DateTimeOffset.Now);
            await new TraceReviewStore(_scannedRoot).SaveAsync(_activeReview);
            await TryAuditAsync(
                TraceAuditActions.ReviewSessionComment,
                review.Id,
                $"{(string.IsNullOrWhiteSpace(NewCommentItemId) ? "general" : NewCommentItemId.Trim())} · {kind}");
            NewCommentText = string.Empty;
            MapActiveReview();
            await RefreshReviewsAsync();
            await RefreshAuditAsync();
            ReviewStatusText = "Comment added.";
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidDataException
                                             or IOException or InvalidOperationException)
        {
            ReviewStatusText = exception.Message;
        }
    }

    [RelayCommand]
    private async Task CloseReviewAsync()
    {
        if (_activeReview is not { IsOpen: true } review)
        {
            return;
        }

        try
        {
            var outcome = SelectedOutcome?.Outcome ?? TraceReviewOutcome.NoConclusion;
            _activeReview = TraceReview.Close(
                review,
                outcome,
                ConclusionNotes,
                Environment.UserName,
                DateTimeOffset.Now);
            await new TraceReviewStore(_scannedRoot).SaveAsync(_activeReview);
            await TryAuditAsync(
                TraceAuditActions.ReviewSessionClose,
                review.Id,
                $"{outcome} · {review.Comments.Count} comment(s)");
            MapActiveReview();
            await RefreshReviewsAsync();
            await RefreshAuditAsync();
            ReviewStatusText = $"Review {review.Id} closed ({outcome}).";
            _reportStatus(ReviewStatusText);
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidDataException
                                             or IOException or InvalidOperationException)
        {
            ReviewStatusText = exception.Message;
        }
    }

    [RelayCommand]
    private async Task DeleteReviewAsync()
    {
        if (_activeReview is not { IsOpen: true } review)
        {
            return;
        }

        try
        {
            await new TraceReviewStore(_scannedRoot).DeleteAsync(review.Id);
            _activeReview = null;
            HasActiveReview = false;
            await RefreshReviewsAsync();
            ReviewStatusText = $"Review {review.Id} deleted.";
        }
        catch (Exception exception) when (exception is InvalidDataException or IOException
                                             or InvalidOperationException)
        {
            ReviewStatusText = exception.Message;
        }
    }

    private IReadOnlyList<TraceSavedView> _savedViews = [];

    [ObservableProperty]
    private TraceSavedView? _selectedSavedView;

    [ObservableProperty]
    private string _newViewName = string.Empty;

    [ObservableProperty]
    private string _savedViewStatusText = "No saved views.";

    public ObservableCollection<TraceSavedView> SavedViews { get; } = [];

    partial void OnSelectedSavedViewChanged(TraceSavedView? value)
    {
        DeleteSavedViewCommand.NotifyCanExecuteChanged();
        if (value is null)
        {
            return;
        }

        TableSearch = value.Search;
        SelectedTableKind = TableKinds.FirstOrDefault(option => option.Kind == value.Kind) ?? TableKinds[0];
        SelectedTableProcess = value.Process ?? AllProcesses;
        TableColumn = value.Column;
        TableDescending = value.Descending;
        SavedViewStatusText = $"View '{value.Name}' applied.";
    }

    [RelayCommand]
    private async Task SaveCurrentViewAsync()
    {
        if (_scannedRoot.Length == 0)
        {
            SavedViewStatusText = "Scan a project before saving views.";
            return;
        }

        var name = NewViewName.Trim();
        if (name.Length == 0)
        {
            name = SelectedSavedView?.Name ?? $"View {_savedViews.Count + 1}";
        }

        try
        {
            var view = new TraceSavedView
            {
                Name = name,
                Search = TableSearch,
                Kind = SelectedTableKind?.Kind,
                Process = SelectedTableProcess == AllProcesses ? null : SelectedTableProcess,
                Column = TableColumn,
                Descending = TableDescending
            };
            _savedViews =
            [
                .. _savedViews.Where(item => !string.Equals(item.Name, name, StringComparison.OrdinalIgnoreCase)),
                view
            ];
            await new TraceSavedViewStore(_scannedRoot).SaveAsync(_savedViews);
            NewViewName = string.Empty;
            RefreshSavedViewList(name);
            SavedViewStatusText = $"View '{name}' saved.";
        }
        catch (Exception exception) when (exception is InvalidDataException or IOException)
        {
            SavedViewStatusText = exception.Message;
        }
    }

    /// <summary>This button deletes a saved filter view, so it needs one selected.</summary>
    private bool CanDeleteSavedView() => SelectedSavedView is not null && _scannedRoot.Length > 0;

    [RelayCommand(CanExecute = nameof(CanDeleteSavedView))]
    private async Task DeleteSavedViewAsync()
    {
        if (SelectedSavedView is not { } view || _scannedRoot.Length == 0)
        {
            return;
        }

        try
        {
            _savedViews = [.. _savedViews.Where(item => item.Name != view.Name)];
            await new TraceSavedViewStore(_scannedRoot).SaveAsync(_savedViews);
            RefreshSavedViewList(null);
            SavedViewStatusText = $"View '{view.Name}' deleted.";
        }
        catch (Exception exception) when (exception is InvalidDataException or IOException)
        {
            SavedViewStatusText = exception.Message;
        }
    }

    private async Task RefreshSavedViewsAsync(CancellationToken cancellationToken = default)
    {
        if (_scannedRoot.Length == 0)
        {
            _savedViews = [];
            SavedViews.Clear();
            return;
        }

        try
        {
            _savedViews = await new TraceSavedViewStore(_scannedRoot).LoadAsync(cancellationToken);
            SavedViewStatusText = _savedViews.Count == 0
                ? "No saved views."
                : $"{_savedViews.Count} saved view(s) in .polypane/trace/views.json";
        }
        catch (Exception exception) when (exception is InvalidDataException or IOException)
        {
            _savedViews = [];
            SavedViewStatusText = $"Saved views ignored: {exception.Message}";
        }

        RefreshSavedViewList(null);
    }

    private void RefreshSavedViewList(string? selectName)
    {
        SavedViews.Clear();
        foreach (var view in _savedViews)
        {
            SavedViews.Add(view);
        }

        SelectedSavedView = SavedViews.FirstOrDefault(view => view.Name == selectName);
    }

    [ObservableProperty]
    private bool _isCommandPaletteOpen;

    [ObservableProperty]
    private string _commandPaletteText = string.Empty;

    [ObservableProperty]
    private TraceCommandPaletteItem? _selectedCommandPaletteItem;

    public ObservableCollection<TraceCommandPaletteItem> CommandPaletteItems { get; } = [];

    public void OpenCommandPalette()
    {
        CommandPaletteText = string.Empty;
        RebuildCommandPalette();
        IsCommandPaletteOpen = true;
    }

    public void CloseCommandPalette() => IsCommandPaletteOpen = false;

    private async Task RescanFromPaletteAsync()
    {
        if (_scannedRoot.Length > 0)
        {
            await ScanAsync(_scannedRoot);
            return;
        }

        var path = await _pickFolder();
        if (!string.IsNullOrWhiteSpace(path))
        {
            await ScanAsync(path);
        }
    }

    partial void OnCommandPaletteTextChanged(string value) => RebuildCommandPalette();

    [RelayCommand]
    private void ExecuteCommandPaletteItem(TraceCommandPaletteItem? item)
    {
        (item ?? SelectedCommandPaletteItem)?.RunCommand.Execute(null);
    }

    public void MoveCommandPaletteSelection(int delta)
    {
        if (CommandPaletteItems.Count == 0)
        {
            return;
        }

        var index = SelectedCommandPaletteItem is null
            ? -1
            : CommandPaletteItems.IndexOf(SelectedCommandPaletteItem);
        index = Math.Clamp(index + delta, 0, CommandPaletteItems.Count - 1);
        SetSelectedCommandPaletteItem(CommandPaletteItems[index]);
    }

    private void SetSelectedCommandPaletteItem(TraceCommandPaletteItem? item)
    {
        if (ReferenceEquals(SelectedCommandPaletteItem, item))
        {
            return;
        }

        foreach (var candidate in CommandPaletteItems)
        {
            candidate.IsSelected = ReferenceEquals(candidate, item);
        }

        SelectedCommandPaletteItem = item;
    }

    /// <summary>
    /// Commands, saved views and item lookup share one palette. Item search reuses
    /// the table filter pipeline instead of a second search implementation.
    /// </summary>
    private void RebuildCommandPalette()
    {
        CommandPaletteItems.Clear();
        var text = CommandPaletteText.Trim();

        void Add(string label, string detail, Action run) =>
            CommandPaletteItems.Add(new TraceCommandPaletteItem(label, detail, () =>
            {
                IsCommandPaletteOpen = false;
                CommandPaletteText = string.Empty;
                run();
            }));

        if (text.StartsWith("search ", StringComparison.OrdinalIgnoreCase))
        {
            var query = text[7..].Trim();
            if (query.Length > 0)
            {
                Add($"Search items for '{query}'", "Filter the trace table", () => TableSearch = query);
            }
        }
        else if (text.StartsWith("glossary", StringComparison.OrdinalIgnoreCase))
        {
            var query = text.Length > 8 ? text[9..].Trim() : string.Empty;
            foreach (var entry in TraceGlossary.Entries
                         .Where(entry => entry.Term.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                                         entry.Meaning.Contains(query, StringComparison.OrdinalIgnoreCase))
                         .Take(20))
            {
                Add($"Glossary: {entry.Term}", entry.Meaning, () => IsGlossaryExpanded = true);
            }
        }
        else if (text.StartsWith("view ", StringComparison.OrdinalIgnoreCase))
        {
            var query = text[5..].Trim();
            (string Label, string Detail, Action Expand)[] sections =
            [
                ("assess", "Show only the assurance, coverage and item detail cards", () =>
                {
                    IsAssessExpanded = true;
                    IsDeliverExpanded = false;
                    IsConnectExpanded = false;
                    IsActivityExpanded = false;
                }),
                ("deliver", "Show baseline, exports, templates and rules", () => IsDeliverExpanded = true),
                ("connect", "Show Feishu, docs, GitLab, team and approvals", () => IsConnectExpanded = true),
                ("activity", "Show audit and the recent operations log", () => IsActivityExpanded = true)
            ];
            foreach (var section in sections.Where(section => section.Label.Contains(query, StringComparison.OrdinalIgnoreCase)))
            {
                Add($"Section: {section.Label}", section.Detail, section.Expand);
            }

            foreach (var view in _savedViews.Where(view => view.Name.Contains(query, StringComparison.OrdinalIgnoreCase)))
            {
                Add($"View: {view.Name}", "Apply saved view", () => SelectedSavedView = view);
            }
        }
        else
        {
            (string Label, string Detail, Action Run)[] commands =
            [
                ("Rescan project", "Rebuild the trace graph", () => _ = RescanFromPaletteAsync()),
                ("Freeze baseline", "Freeze the current graph", () => FreezeBaselineCommand.Execute(null)),
                ("Export review package", "HTML/PDF/DOCX/XLSX from the frozen baseline", () => ExportReviewCommand.Execute(null)),
                ("Export ReqIF", "ReqIF 1.2 exchange package", () => ExportReqifCommand.Execute(null)),
                ("Compare baselines", "Baseline-to-baseline diff", () => CompareBaselinesCommand.Execute(null)),
                ("Reset rules", "Restore the built-in rule set", () => ResetRulesCommand.Execute(null)),
                ("Open audit log", "Show .polypane/trace/audit.jsonl", () => OpenAuditLogCommand.Execute(null)),
                ("Open reviews folder", "Show review session files", () => OpenReviewsFolderCommand.Execute(null)),
                ("Glossary", "Explain the workbench terms (or type 'glossary <term>')", () => IsGlossaryExpanded = true)
            ];
            foreach (var command in commands.Where(command => command.Label.Contains(text, StringComparison.OrdinalIgnoreCase)))
            {
                Add(command.Label, command.Detail, command.Run);
            }

            foreach (var view in _savedViews.Where(view => view.Name.Contains(text, StringComparison.OrdinalIgnoreCase)))
            {
                Add($"View: {view.Name}", "Apply saved view", () => SelectedSavedView = view);
            }

            if (text.Length > 0)
            {
                foreach (var node in _graph.Nodes
                             .Where(node => node.Id.Contains(text, StringComparison.OrdinalIgnoreCase) ||
                                            node.DisplayTitle.Contains(text, StringComparison.OrdinalIgnoreCase))
                             .Take(20))
                {
                    Add(node.Id, node.DisplayTitle, () => SelectNodeById(node.Id));
                }

                Add(
                    $"Search items for '{text}'",
                    "Filter the trace table by id, title and attributes",
                    () => TableSearch = text);
            }
        }

        while (CommandPaletteItems.Count > 50)
        {
            CommandPaletteItems.RemoveAt(CommandPaletteItems.Count - 1);
        }

        SetSelectedCommandPaletteItem(CommandPaletteItems.FirstOrDefault());
    }

    [RelayCommand]
    private async Task OpenReviewsFolderAsync()
    {
        if (_scannedRoot.Length == 0)
        {
            return;
        }

        var path = new TraceReviewStore(_scannedRoot).ReviewsRoot;
        if (Directory.Exists(path))
        {
            await _openSource(path);
        }
        else
        {
            ReviewStatusText = "No review files yet.";
        }
    }


    [RelayCommand]
    private async Task ScanDocumentsAsync()
    {
        var root = _scannedRoot.Length > 0 ? _scannedRoot : _getActivePath();
        if (string.IsNullOrWhiteSpace(root))
        {
            _reportStatus("Open a folder before scanning documents.");
            return;
        }

        DocumentStatusText = "Scanning documents...";
        try
        {
            var scan = await new SupDocumentScanner().ScanAsync(root);
            if (_scannedRoot.Length == 0)
            {
                _scannedRoot = scan.RootPath;
            }

            ApplyDocuments(scan);
            _reportStatus(DocumentStatusText);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            DocumentStatusText = $"Document scan failed: {exception.Message}";
            _reportStatus(DocumentStatusText);
        }
    }

    private bool CanBuildEvidencePackage() => _scannedRoot.Length > 0 && !_graph.IsEmpty;

    /// <summary>
    /// Projects the GitLab snapshot into the evidence shape. Only merged merge requests
    /// are sealed; descriptions and commit bodies stay in the derived snapshot.
    /// </summary>
    private async Task<SupGitLabEvidence?> BuildGitLabEvidenceAsync()
    {
        var state = await GitLabSyncState.LoadAsync(GitLabSyncState.GetPath(_scannedRoot));
        if (state.Issues.Count == 0 && state.MergeRequests.Count == 0)
        {
            return null;
        }

        var project = state.Project;
        var configPath = GitLabProjectConfigStore.GetConfigPath(_scannedRoot);
        if (File.Exists(configPath))
        {
            try
            {
                project = (await GitLabProjectConfigStore.LoadAsync(configPath)).Project;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
                                                 or System.Text.Json.JsonException)
            {
                // The snapshot still names the project it was read from.
            }
        }

        return new SupGitLabEvidence(
            _lastScanRevision,
            DateTimeOffset.Now,
            project,
            state.Issues.Count(record => record.ItemId.Length > 0),
            [.. state.MergeRequests
                .Where(request => request.IsMerged)
                .OrderBy(request => request.Iid)
                .Select(request => new SupGitLabMergeRequestRecord(
                    request.Iid,
                    request.Title,
                    request.Sha,
                    request.MergedAt,
                    request.Pipeline ?? "unknown",
                    request.Branch,
                    request.WebUrl ?? string.Empty))]);
    }

    [RelayCommand(CanExecute = nameof(CanBuildEvidencePackage))]
    private async Task BuildEvidencePackageAsync()
    {
        EvidenceTitle = "Building evidence package...";
        EvidenceStatusText = string.Empty;
        try
        {
            var store = new TraceEvidenceStore(_scannedRoot);
            var feishuDocuments = (await FeishuDocumentCache.LoadAsync(
                FeishuDocumentCache.GetPath(_scannedRoot))).Documents;
            var gitLab = await BuildGitLabEvidenceAsync();
            var package = await store.CreateAsync(
                _graph,
                _lastScanRevision,
                _baseline,
                DateTimeOffset.Now,
                _documents,
                feishuDocuments,
                gitLab);
            _evidenceEntries = await TraceEvidenceCatalog.LoadAsync(_scannedRoot);
            RefreshAssurance(_graph);
            var verification = await TraceEvidenceStore.VerifyAsync(package.DirectoryPath);
            EvidenceTitle = package.Manifest.PackageId;
            EvidenceStatusText = verification.IsValid
                ? $"{package.Manifest.Files.Count} file(s) · verified · manifest {ShortHash(package.ManifestSha256)}"
                : $"Verification failed: {string.Join("; ", verification.Problems)}";
            UpdateConfigurationSummary();
            _reportStatus($"Evidence package {package.Manifest.PackageId}. {EvidenceStatusText}");
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
                                             or InvalidOperationException or System.Text.Json.JsonException)
        {
            EvidenceStatusText = $"Evidence package failed: {exception.Message}";
            _reportStatus(EvidenceStatusText);
        }
    }

    private bool CanShowImpact() => _baseline is not null && !_graph.IsEmpty;
    [RelayCommand(CanExecute = nameof(CanShowImpact))]
    private async Task ShowImpactAsync()
    {
        if (_baseline is null)
        {
            BaselineStatusText = "Freeze a baseline before checking impact.";
            _reportStatus(BaselineStatusText);
            return;
        }

        // Compare against the baseline graph so links whose upstream revision moved
        // become suspect even in a fresh session, then expand the closure.
        var compared = TraceReconciler.Reconcile(_baseline.ToGraph(), _graph);
        var report = TraceImpactAnalyzer.Compare(_baseline, compared);
        Impacts.Clear();
        foreach (var change in report.Changes)
        {
            var node = change.After ?? change.Before;
            if (node is null)
            {
                continue;
            }

            var select = change.After is null ? null : CreateSelection(node.Id);
            var detail = change.Before is not null && change.After is not null
                ? $"revision {TraceNodeViewModel.ShortRevision(change.Before.Revision)} → {TraceNodeViewModel.ShortRevision(change.After.Revision)}"
                : change.Kind == TraceChangeKind.Removed
                    ? "no longer in the current graph"
                    : "new since the baseline";
            Impacts.Add(new TraceImpactItemViewModel(
                node.Id,
                $"{node.Id} · {change.Summary}",
                $"{TraceNodeViewModel.FormatKind(node.Kind)} · {detail}",
                change.Kind == TraceChangeKind.Removed ? "Baseline only" : "Changed item",
                suspect: false,
                select));
        }

        foreach (var item in report.Impacted)
        {
            Impacts.Add(new TraceImpactItemViewModel(
                item.Node.Id,
                item.Node.Id,
                $"{TraceNodeViewModel.FormatKind(item.Node.Kind)} · downstream of {item.RootId}",
                item.Path.Describe(),
                item.SuspectPath,
                CreateSelection(item.Node.Id)));
        }

        ImpactHeader = $"Impact ({Impacts.Count})";
        ImpactSummary = report.Summary;
        HasImpacts = true;
        BaselineStatusText = report.Summary;
        _impactGraph = compared;
        _impactSourceGraph = _graph;
        VModel.SetImpactOverlay(TraceImpactOverlayBuilder.Build(_baseline, compared));
        ExportImpactCommand.NotifyCanExecuteChanged();
        _reportStatus($"Impact since {_baseline.BaselineId}: {report.Summary}");
        await TryAuditAsync(TraceAuditActions.ImpactCompare, _baseline.BaselineId, report.Summary);
        await RefreshAuditAsync();
    }

    private bool CanExportImpact() =>
        HasImpacts && _baseline is not null && _scannedRoot.Length > 0;

    [RelayCommand(CanExecute = nameof(CanExportImpact))]
    private async Task ExportImpactAsync()
    {
        if (_baseline is null || _impactGraph is null)
        {
            ImpactExportText = "Check the impact against a baseline first.";
            _reportStatus(ImpactExportText);
            return;
        }

        ImpactExportText = "Exporting impact attachment...";
        try
        {
            var result = await new TraceImpactExporter(_scannedRoot).ExportAsync(
                _baseline,
                _impactGraph,
                [TraceExportFormat.Html, TraceExportFormat.Pdf],
                DateTimeOffset.Now);
            ImpactExportText = $"{result.Files.Count} format(s) · hash {ShortHash(result.BaselineContentHash)}";
            ImpactPathText = result.DirectoryPath;
            HasImpactExport = true;
            _reportStatus($"Impact attachment exported to {result.DirectoryPath}");
            await TryAuditAsync(
                TraceAuditActions.ImpactExport,
                result.BaselineId,
                string.Join(", ", result.Files.Select(file => file.Name)));
            await RefreshAuditAsync();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
                                             or InvalidOperationException or InvalidDataException
                                             or ArgumentException)
        {
            ImpactExportText = $"Impact export failed: {exception.Message}";
            ImpactPathText = string.Empty;
            HasImpactExport = false;
            _reportStatus(ImpactExportText);
        }
    }

    [RelayCommand]
    private async Task OpenImpactAsync()
    {
        if (HasImpactExport && Directory.Exists(ImpactPathText))
        {
            await _openSource(ImpactPathText);
        }
    }

    /// <summary>
    /// Loads every stored baseline and preselects the chained pair so a reviewer
    /// sees "what changed between the last two freezes" in one click.
    /// </summary>
    [RelayCommand]
    private async Task CompareBaselinesAsync()
    {
        if (_scannedRoot.Length == 0)
        {
            _reportStatus("Scan a folder before comparing baselines.");
            return;
        }

        try
        {
            var baselines = (await new TraceBaselineStore(_scannedRoot).LoadAllAsync())
                .OrderBy(baseline => baseline.FrozenAt)
                .ToList();
            if (baselines.Count < 2)
            {
                IsBaselineDiffVisible = false;
                _reportStatus("Two frozen baselines are required before comparing.");
                return;
            }

            _baselineOptions = baselines;
            BaselineDiffChoices.Clear();
            foreach (var baseline in baselines)
            {
                BaselineDiffChoices.Add(new TraceBaselineOptionViewModel(baseline));
            }

            var right = BaselineDiffChoices[^1];
            var left = BaselineDiffChoices[^2];
            var chained = BaselineDiffChoices.FirstOrDefault(option => option.Id == baselines[^1].PreviousBaselineId);
            if (chained is not null)
            {
                left = chained;
            }

            SelectedDiffLeft = left;
            SelectedDiffRight = right;
            IsBaselineDiffVisible = true;
            RebuildBaselineDiff();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
                                             or InvalidOperationException or InvalidDataException)
        {
            IsBaselineDiffVisible = false;
            _reportStatus($"Baseline comparison failed: {exception.Message}");
        }
    }

    partial void OnSelectedDiffLeftChanged(TraceBaselineOptionViewModel? value) => RebuildBaselineDiff();

    partial void OnSelectedDiffRightChanged(TraceBaselineOptionViewModel? value) => RebuildBaselineDiff();

    private void RebuildBaselineDiff()
    {
        DiffRows.Clear();
        _baselineDiff = null;
        DiffExportText = string.Empty;
        DiffPathText = string.Empty;
        HasDiffExport = false;
        ExportBaselineDiffCommand.NotifyCanExecuteChanged();
        if (!IsBaselineDiffVisible || SelectedDiffLeft is null || SelectedDiffRight is null)
        {
            return;
        }

        if (SelectedDiffLeft.Id == SelectedDiffRight.Id)
        {
            BaselineDiffHeader = "Baseline diff (0)";
            BaselineDiffSummary = "Select two different baselines.";
            return;
        }

        var left = _baselineOptions.FirstOrDefault(baseline => baseline.BaselineId == SelectedDiffLeft.Id);
        var right = _baselineOptions.FirstOrDefault(baseline => baseline.BaselineId == SelectedDiffRight.Id);
        if (left is null || right is null)
        {
            return;
        }

        try
        {
            _baselineDiff = TraceBaselineDiffBuilder.Between(
                left.FrozenAt <= right.FrozenAt ? left : right,
                left.FrozenAt <= right.FrozenAt ? right : left);
        }
        catch (InvalidDataException exception)
        {
            BaselineDiffHeader = "Baseline diff (0)";
            BaselineDiffSummary = exception.Message;
            _reportStatus($"Baseline comparison failed: {exception.Message}");
            return;
        }

        foreach (var node in _baselineDiff.ChangedNodes.Take(200))
        {
            DiffRows.Add(new TraceDiffRowViewModel(node, node.Right is null ? null : CreateSelection(node.Id)));
        }

        BaselineDiffHeader = $"Baseline diff ({_baselineDiff.ChangedNodes.Count})";
        BaselineDiffSummary = _baselineDiff.Summary;
        ExportBaselineDiffCommand.NotifyCanExecuteChanged();
    }

    private bool CanExportBaselineDiff() => _baselineDiff is not null && _scannedRoot.Length > 0;

    [RelayCommand(CanExecute = nameof(CanExportBaselineDiff))]
    private async Task ExportBaselineDiffAsync()
    {
        if (_baselineDiff is null)
        {
            DiffExportText = "Compare two baselines first.";
            _reportStatus(DiffExportText);
            return;
        }

        DiffExportText = "Exporting baseline diff...";
        try
        {
            var result = await new TraceBaselineDiffExporter(_scannedRoot).ExportAsync(
                _baselineDiff,
                [TraceExportFormat.Html, TraceExportFormat.Pdf],
                DateTimeOffset.Now);
            DiffExportText = $"{result.Files.Count} format(s) · {result.LeftId} → {result.RightId}";
            DiffPathText = result.DirectoryPath;
            HasDiffExport = true;
            _reportStatus($"Baseline diff exported to {result.DirectoryPath}");
            await TryAuditAsync(
                TraceAuditActions.DiffExport,
                $"{result.LeftId}..{result.RightId}",
                result.DirectoryPath);
            await RefreshAuditAsync();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
                                             or InvalidOperationException or InvalidDataException
                                             or ArgumentException)
        {
            DiffExportText = $"Diff export failed: {exception.Message}";
            DiffPathText = string.Empty;
            HasDiffExport = false;
            _reportStatus(DiffExportText);
        }
    }

    [RelayCommand]
    private async Task OpenDiffAsync()
    {
        if (HasDiffExport && Directory.Exists(DiffPathText))
        {
            await _openSource(DiffPathText);
        }
    }

    [RelayCommand]
    private void CloseBaselineDiff()
    {
        IsBaselineDiffVisible = false;
        DiffRows.Clear();
        _baselineDiff = null;
        ExportBaselineDiffCommand.NotifyCanExecuteChanged();
    }

    [RelayCommand]
    private async Task PushTeamSnapshotAsync()
    {
        if (IsTeamPushing)
        {
            return;
        }

        using var client = TeamServerClient.TryCreateFromEnvironment();
        if (client is null)
        {
            TeamResultText = "Set POLYPANE_TEAM_SERVER (for example http://localhost:5290) and restart.";
            return;
        }

        var root = _scannedRoot;
        if (root.Length == 0)
        {
            root = _getActivePath();
        }

        if (root.Length == 0)
        {
            TeamResultText = "Scan a folder before pushing a snapshot.";
            return;
        }

        var revision = RevisionText.StartsWith("Revision ", StringComparison.Ordinal)
            ? RevisionText["Revision ".Length..]
            : RevisionText;
        var snapshot = TeamSnapshotBuilder.Build(
            TeamSnapshotBuilder.SuggestProjectId(root),
            Path.GetFileName(Path.TrimEndingDirectorySeparator(root)),
            revision,
            _baseline?.BaselineId ?? string.Empty,
            _graph,
            _assurance,
            _documents.Count,
            DateTimeOffset.UtcNow);

        IsTeamPushing = true;
        TeamPushLabel = "Pushing…";
        try
        {
            var result = await client.PushAsync(snapshot);
            TeamResultText = result.Message;
            if (result.Success)
            {
                _lastTeamPushAt = snapshot.PushedAt;
                _lastTeamPushRevision = snapshot.Revision;
                _lastTeamPushNodes = snapshot.Counts.Nodes;
                await TryAuditAsync(
                    TraceAuditActions.TeamPush,
                    snapshot.ProjectId,
                    $"{snapshot.Counts.Nodes} item(s) · revision {snapshot.Revision}");
            }

            _reportStatus(result.Message);
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException
                                             or InvalidOperationException or UriFormatException)
        {
            TeamResultText = $"Push failed: {exception.Message}";
            _reportStatus(TeamResultText);
        }
        finally
        {
            IsTeamPushing = false;
            TeamPushLabel = "Push snapshot";
            RefreshTeamState();
        }
    }

    private void RefreshTeamState()
    {
        _teamRole = TeamRoles.Parse(Environment.GetEnvironmentVariable("POLYPANE_TEAM_ROLE"));
        TeamRoleText = $"Role: {TeamRoles.ToHeaderValue(_teamRole)} (POLYPANE_TEAM_ROLE)";
        var server = Environment.GetEnvironmentVariable("POLYPANE_TEAM_SERVER");
        HasTeam = !string.IsNullOrWhiteSpace(server);
        if (!HasTeam)
        {
            TeamStatusText = "Team server not configured.";
            TeamSummaryText = "Set POLYPANE_TEAM_SERVER (and POLYPANE_TEAM_TOKEN) to push a read-only snapshot.";
            return;
        }

        TeamStatusText = $"Team server: {server}";
        TeamSummaryText = _lastTeamPushAt is { } pushedAt
            ? $"Pushed revision {(_lastTeamPushRevision.Length <= 8 ? _lastTeamPushRevision : _lastTeamPushRevision[..8])} at {pushedAt.ToLocalTime():yyyy-MM-dd HH:mm} · {_lastTeamPushNodes} item(s)."
            : "No snapshot pushed from this session.";
    }

    [RelayCommand]
    private async Task RefreshApprovalsAsync()
    {
        if (IsApprovalBusy)
        {
            return;
        }

        using var client = TeamServerClient.TryCreateFromEnvironment();
        if (client is null)
        {
            ApprovalResultText = "Set POLYPANE_TEAM_SERVER to read approvals.";
            return;
        }

        var projectId = CurrentTeamProjectId();
        if (projectId.Length == 0)
        {
            ApprovalResultText = "Scan a folder before reading approvals.";
            return;
        }

        IsApprovalBusy = true;
        try
        {
            await LoadApprovalsAsync(client, projectId);
            ApprovalResultText = ApprovalSummaryText;
            _reportStatus(ApprovalResultText);
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException
                                             or InvalidOperationException or UriFormatException)
        {
            ApprovalResultText = $"Approval refresh failed: {exception.Message}";
            _reportStatus(ApprovalResultText);
        }
        finally
        {
            IsApprovalBusy = false;
        }
    }

    [RelayCommand]
    private Task RequestFreezeApprovalAsync() => SubmitApprovalAsync(ApprovalKind.BaselineFreeze);

    [RelayCommand]
    private Task RequestReqifApprovalAsync() => SubmitApprovalAsync(ApprovalKind.ReqifExport);

    [RelayCommand]
    private Task RequestDocumentApprovalAsync() =>
        SelectedDocument is { } selected
            ? SubmitApprovalAsync(
                ApprovalKind.DocumentApproval,
                _lastScanRevision,
                $"{selected.Id} · {selected.Document.VersionText}",
                selected.Id)
            : Task.CompletedTask;

    private async Task SubmitApprovalAsync(
        ApprovalKind kind,
        string? revision = null,
        string? detail = null,
        string? subject = null)
    {
        if (IsApprovalBusy)
        {
            return;
        }

        using var client = TeamServerClient.TryCreateFromEnvironment();
        if (client is null)
        {
            ApprovalResultText = "Set POLYPANE_TEAM_SERVER to request an approval.";
            return;
        }

        var projectId = CurrentTeamProjectId();
        if (projectId.Length == 0)
        {
            ApprovalResultText = "Scan a folder before requesting an approval.";
            return;
        }

        var actor = CurrentTeamActor();
        var submittedRevision = revision ?? _lastScanRevision;
        var submission = new ApprovalSubmission
        {
            ProjectId = projectId,
            Kind = kind,
            Title = ApprovalKinds.Describe(kind),
            SubmittedBy = actor,
            Detail = detail ?? $"{_graph.Nodes.Count} item(s) · revision {TraceNodeViewModel.ShortRevision(_lastScanRevision)}",
            Revision = submittedRevision,
            Subject = subject ?? string.Empty
        };

        IsApprovalBusy = true;
        try
        {
            var result = await client.SubmitApprovalAsync(submission);
            ApprovalResultText = result.Message;
            _reportStatus(result.Message);
            if (result.Success)
            {
                await TryAuditAsync(
                    TraceAuditActions.ApprovalSubmit,
                    result.Request?.Id ?? projectId,
                    $"{kind} · revision {TraceNodeViewModel.ShortRevision(submittedRevision)}");
                await LoadApprovalsAsync(client, projectId);
            }
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException
                                             or InvalidOperationException or UriFormatException)
        {
            ApprovalResultText = $"Approval request failed: {exception.Message}";
            _reportStatus(ApprovalResultText);
        }
        finally
        {
            IsApprovalBusy = false;
        }
    }

    private async Task DecideApprovalAsync(string id, bool approve)
    {
        if (IsApprovalBusy)
        {
            return;
        }

        using var client = TeamServerClient.TryCreateFromEnvironment();
        if (client is null)
        {
            ApprovalResultText = "Set POLYPANE_TEAM_SERVER to decide approvals.";
            return;
        }

        var actor = CurrentTeamActor();
        IsApprovalBusy = true;
        try
        {
            var result = await client.DecideApprovalAsync(id, approve, actor);
            ApprovalResultText = result.Message;
            _reportStatus(result.Message);
            if (result.Success)
            {
                await TryAuditAsync(
                    TraceAuditActions.ApprovalDecide,
                    id,
                    approve ? $"approved by {actor}" : $"rejected by {actor}");
                await LoadApprovalsAsync(client, CurrentTeamProjectId());
            }
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException
                                             or InvalidOperationException or UriFormatException)
        {
            ApprovalResultText = $"Approval decision failed: {exception.Message}";
            _reportStatus(ApprovalResultText);
        }
        finally
        {
            IsApprovalBusy = false;
        }
    }

    private async Task WithdrawApprovalAsync(string id)
    {
        if (IsApprovalBusy)
        {
            return;
        }

        using var client = TeamServerClient.TryCreateFromEnvironment();
        if (client is null)
        {
            ApprovalResultText = "Set POLYPANE_TEAM_SERVER to withdraw approvals.";
            return;
        }

        var actor = CurrentTeamActor();
        IsApprovalBusy = true;
        try
        {
            var result = await client.WithdrawApprovalAsync(id, actor);
            ApprovalResultText = result.Message;
            _reportStatus(result.Message);
            if (result.Success)
            {
                await TryAuditAsync(TraceAuditActions.ApprovalWithdraw, id, $"withdrawn by {actor}");
                await LoadApprovalsAsync(client, CurrentTeamProjectId());
            }
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException
                                             or InvalidOperationException or UriFormatException)
        {
            ApprovalResultText = $"Approval withdrawal failed: {exception.Message}";
            _reportStatus(ApprovalResultText);
        }
        finally
        {
            IsApprovalBusy = false;
        }
    }

    private async Task LoadApprovalsAsync(TeamServerClient client, string projectId)
    {
        var approvals = await client.ListApprovalsAsync(projectId);
        _approvals = approvals;
        var actor = CurrentTeamActor();
        ApprovalRows.Clear();
        foreach (var request in approvals)
        {
            var pending = request.State == ApprovalState.Pending;
            ApprovalRows.Add(new TraceApprovalRowViewModel(
                request,
                canDecide: pending &&
                           TeamPermissions.CanDecideApproval(_teamRole) &&
                           !string.Equals(actor, request.SubmittedBy, StringComparison.OrdinalIgnoreCase),
                canWithdraw: pending && string.Equals(actor, request.SubmittedBy, StringComparison.Ordinal),
                (id, approve) => DecideApprovalAsync(id, approve),
                WithdrawApprovalAsync));
        }

        var pendingCount = approvals.Count(request => request.State == ApprovalState.Pending);
        var approvedCount = approvals.Count(request => request.State == ApprovalState.Approved);
        ApprovalSummaryText = approvals.Count == 0
            ? $"No approval requests for {projectId}."
            : $"{approvals.Count} request(s) · {pendingCount} pending · {approvedCount} approved";
        HasApprovals = ApprovalRows.Count > 0;
    }

    /// <summary>
    /// Returns whether a gated action may run. The gate is off unless
    /// <c>POLYPANE_TEAM_APPROVALS=required</c>, and when it is on it fails closed: an unreachable
    /// approval service blocks the action instead of silently allowing it.
    /// </summary>
    private async Task<(bool Allowed, string Reason)> CheckApprovalAsync(
        ApprovalKind kind,
        string? revision = null,
        string? subject = null)
    {
        var mode = Environment.GetEnvironmentVariable("POLYPANE_TEAM_APPROVALS");
        if (!string.Equals(mode?.Trim(), "required", StringComparison.OrdinalIgnoreCase))
        {
            return (true, string.Empty);
        }

        using var client = TeamServerClient.TryCreateFromEnvironment();
        if (client is null)
        {
            return (false, "POLYPANE_TEAM_APPROVALS=required needs POLYPANE_TEAM_SERVER.");
        }

        var projectId = CurrentTeamProjectId();
        if (projectId.Length == 0)
        {
            return (false, "Scan a folder before checking approvals.");
        }

        try
        {
            var approvals = await client.ListApprovalsAsync(projectId);
            _approvals = approvals;
            var gate = ApprovalGate.Evaluate(kind, projectId, revision ?? _lastScanRevision, approvals, subject);
            return (gate.Allowed, gate.Reason);
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException
                                             or InvalidOperationException or UriFormatException)
        {
            return (false, $"The approval service is unreachable: {exception.Message}");
        }
    }

    private string CurrentTeamProjectId()
    {
        var root = _scannedRoot.Length > 0 ? _scannedRoot : _getActivePath();
        return root.Length == 0 ? string.Empty : TeamSnapshotBuilder.SuggestProjectId(root);
    }

    private static string CurrentTeamActor()
    {
        var actor = Environment.GetEnvironmentVariable("POLYPANE_TEAM_ACTOR");
        if (!string.IsNullOrWhiteSpace(actor))
        {
            return actor.Trim();
        }

        var user = Environment.UserName;
        return string.IsNullOrWhiteSpace(user) ? "unknown" : user;
    }

    [ObservableProperty]
    private string _orgTemplateDescription = "Pick an organization template to compare this project against it.";

    [ObservableProperty]
    private string _orgTemplateStatusText = "No template applied.";

    [ObservableProperty]
    private bool _hasTemplateDocuments;

    [ObservableProperty]
    private OrganizationTemplateOption? _selectedTemplate;

    private bool _templatesLoaded;

    public ObservableCollection<OrganizationTemplateOption> TemplateOptions { get; } = [];
    public ObservableCollection<TemplateDocumentRowViewModel> TemplateDocuments { get; } = [];

    partial void OnSelectedTemplateChanged(OrganizationTemplateOption? value) => RefreshTemplateDocuments();

    private void RefreshTemplateState()
    {
        if (!_templatesLoaded)
        {
            foreach (var template in OrganizationTemplateCatalog.All)
            {
                TemplateOptions.Add(new OrganizationTemplateOption(template.Id, template.Name));
            }

            _templatesLoaded = true;
        }

        SelectedTemplate ??= TemplateOptions.FirstOrDefault();
        RefreshTemplateDocuments();
    }

    private void RefreshTemplateDocuments()
    {
        TemplateDocuments.Clear();
        var template = OrganizationTemplateCatalog.Find(SelectedTemplate?.Id);
        if (template is null)
        {
            OrgTemplateDescription = "Pick an organization template to compare this project against it.";
            OrgTemplateStatusText = "No template selected.";
            HasTemplateDocuments = false;
            return;
        }

        OrgTemplateDescription = template.Description;
        var files = _documents.Select(document => document.Source.DisplayName).ToList();
        var statuses = OrganizationTemplateCatalog.CheckDocuments(template, files);
        foreach (var status in statuses)
        {
            TemplateDocuments.Add(new TemplateDocumentRowViewModel(status));
        }

        var present = statuses.Count(status => status.Present);
        OrgTemplateStatusText = statuses.Count == 0
            ? "This template lists no documents."
            : $"{present}/{statuses.Count} document(s) present · {template.Rules.Count} rule override(s)";
        HasTemplateDocuments = statuses.Count > 0;
    }

    [RelayCommand]
    private async Task ApplyTemplateAsync()
    {
        var template = OrganizationTemplateCatalog.Find(SelectedTemplate?.Id);
        if (template is null || _scannedRoot.Length == 0)
        {
            OrgTemplateStatusText = "Scan a folder before applying a template.";
            return;
        }

        TraceRuleConfiguration configuration;
        try
        {
            configuration = template.ToRuleConfiguration();
        }
        catch (InvalidDataException exception)
        {
            OrgTemplateStatusText = exception.Message;
            _reportStatus(OrgTemplateStatusText);
            return;
        }

        _ruleConfiguration = configuration;
        RebuildRuleRows();
        ReapplyRules();
        await PersistRuleConfigurationAsync();
        OrgTemplateStatusText = $"Applied {template.Name}: {RuleSummary}";
        _reportStatus($"Template {template.Name} applied to this project.");
        await TryAuditAsync(TraceAuditActions.TemplateApply, template.Id, RuleSummary);
    }

    [ObservableProperty]
    private string _teamAuditSummaryText = "Upload the local audit log, then read the cross-project counts.";

    [ObservableProperty]
    private string _teamAuditResultText = string.Empty;

    [ObservableProperty]
    private bool _hasTeamAuditResult;

    [ObservableProperty]
    private bool _isTeamAuditBusy;

    [ObservableProperty]
    private bool _hasTeamAuditBuckets;

    [ObservableProperty]
    private string _teamAuditPathText = string.Empty;

    [ObservableProperty]
    private bool _hasTeamAuditExport;

    private const int TeamAuditWindowDays = 30;
    private TeamAuditQueryResult? _teamAuditQuery;

    public ObservableCollection<TraceAuditBucketRowViewModel> TeamAuditBuckets { get; } = [];

    partial void OnTeamAuditResultTextChanged(string value) => OnPropertyChanged(nameof(HasTeamAuditResult));

    [RelayCommand]
    private async Task PushTeamAuditAsync()
    {
        if (IsTeamAuditBusy)
        {
            return;
        }

        using var client = TeamServerClient.TryCreateFromEnvironment();
        if (client is null)
        {
            TeamAuditResultText = "Set POLYPANE_TEAM_SERVER to upload the audit log.";
            return;
        }

        if (!TeamPermissions.CanPushSnapshot(_teamRole))
        {
            TeamAuditResultText = "The viewer role cannot upload audit lines.";
            return;
        }

        if (_scannedRoot.Length == 0)
        {
            TeamAuditResultText = "Scan a folder before uploading audit lines.";
            return;
        }

        var projectId = CurrentTeamProjectId();
        if (projectId.Length == 0)
        {
            TeamAuditResultText = "Scan a folder before uploading audit lines.";
            return;
        }

        IsTeamAuditBusy = true;
        try
        {
            var entries = await new TraceAuditLog(_scannedRoot).ReadAsync(200);
            var records = entries
                .OrderBy(entry => entry.Sequence)
                .Select(entry => new TeamAuditRecord
                {
                    ProjectId = projectId,
                    Action = entry.Action,
                    At = entry.At,
                    Actor = entry.Actor,
                    Target = entry.Target,
                    Detail = entry.Detail
                })
                .ToList();
            var result = await client.PushAuditAsync(projectId, records);
            TeamAuditResultText = result.Message;
            _reportStatus(result.Message);
            if (result.Success)
            {
                await TryAuditAsync(
                    TraceAuditActions.TeamAuditUpload,
                    projectId,
                    $"{records.Count} line(s) offered");
                await LoadTeamAuditAsync(client);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
                                             or HttpRequestException or TaskCanceledException
                                             or InvalidOperationException or UriFormatException)
        {
            TeamAuditResultText = $"Audit upload failed: {exception.Message}";
            _reportStatus(TeamAuditResultText);
        }
        finally
        {
            IsTeamAuditBusy = false;
        }
    }

    [RelayCommand]
    private async Task RefreshTeamAuditAsync()
    {
        if (IsTeamAuditBusy)
        {
            return;
        }

        using var client = TeamServerClient.TryCreateFromEnvironment();
        if (client is null)
        {
            TeamAuditResultText = "Set POLYPANE_TEAM_SERVER to read the cross-project audit.";
            return;
        }

        IsTeamAuditBusy = true;
        try
        {
            await LoadTeamAuditAsync(client);
            TeamAuditResultText = TeamAuditSummaryText;
            _reportStatus(TeamAuditSummaryText);
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException
                                             or InvalidOperationException or UriFormatException)
        {
            TeamAuditResultText = $"Audit refresh failed: {exception.Message}";
            _reportStatus(TeamAuditResultText);
        }
        finally
        {
            IsTeamAuditBusy = false;
        }
    }

    [RelayCommand]
    private async Task ExportTeamAuditAsync()
    {
        if (IsTeamAuditBusy || _scannedRoot.Length == 0)
        {
            TeamAuditResultText = "Scan a folder before exporting the audit report.";
            return;
        }

        using var client = TeamServerClient.TryCreateFromEnvironment();
        if (client is null)
        {
            TeamAuditResultText = "Set POLYPANE_TEAM_SERVER to export the cross-project audit.";
            return;
        }

        IsTeamAuditBusy = true;
        try
        {
            await LoadTeamAuditAsync(client);
            var query = _teamAuditQuery ?? new TeamAuditQueryResult { Summary = TeamAuditSummary.Build([]) };
            var scope = "all projects";
            var directory = Path.Combine(_scannedRoot, ".polypane", "team");
            Directory.CreateDirectory(directory);
            await File.WriteAllTextAsync(
                Path.Combine(directory, "audit-report.md"),
                TeamAuditReport.ToMarkdown(scope, query.Summary, query.Records));
            await File.WriteAllTextAsync(
                Path.Combine(directory, "audit-report.html"),
                TeamAuditReport.ToHtml(scope, query.Summary, query.Records));
            TeamAuditPathText = directory;
            HasTeamAuditExport = true;
            TeamAuditResultText = $"Exported audit-report.md and audit-report.html · {query.Summary.Total} record(s).";
            _reportStatus(TeamAuditResultText);
            await TryAuditAsync(
                TraceAuditActions.DiffExport,
                "audit-report",
                $"{query.Summary.Total} record(s) · {query.Summary.ProjectCount} project(s)");
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
                                             or HttpRequestException or TaskCanceledException
                                             or InvalidOperationException or UriFormatException)
        {
            TeamAuditResultText = $"Audit export failed: {exception.Message}";
            HasTeamAuditExport = false;
            _reportStatus(TeamAuditResultText);
        }
        finally
        {
            IsTeamAuditBusy = false;
        }
    }

    [RelayCommand]
    private async Task OpenTeamAuditAsync()
    {
        if (HasTeamAuditExport && Directory.Exists(TeamAuditPathText))
        {
            await _openSource(TeamAuditPathText);
        }
    }

    private async Task LoadTeamAuditAsync(TeamServerClient client)
    {
        var since = DateTimeOffset.UtcNow.AddDays(-TeamAuditWindowDays);
        var query = await client.QueryAuditAsync(since: since);
        _teamAuditQuery = query;
        TeamAuditSummaryText = query.Summary.Total == 0
            ? $"No audit records on the server in the last {TeamAuditWindowDays} day(s)."
            : $"{query.Summary.Total} record(s) · {query.Summary.ProjectCount} project(s) · " +
              $"{query.Summary.ByAction.Count} action(s) · last {TeamAuditWindowDays} day(s)";
        TeamAuditBuckets.Clear();
        foreach (var bucket in query.Summary.ByAction.Take(8))
        {
            TeamAuditBuckets.Add(new TraceAuditBucketRowViewModel(bucket));
        }

        HasTeamAuditBuckets = TeamAuditBuckets.Count > 0;
    }

    [RelayCommand]
    private async Task OpenAuditLogAsync()
    {
        if (_scannedRoot.Length > 0)
        {
            await _openSource(new TraceAuditLog(_scannedRoot).FilePath);
        }
    }

    /// <summary>
    /// Appends an activity entry. An unavailable log is surfaced once and never
    /// blocks the operation that produced it.
    /// </summary>
    private async Task TryAuditAsync(string action, string target, string detail)
    {
        if (_scannedRoot.Length == 0)
        {
            return;
        }

        try
        {
            await new TraceAuditLog(_scannedRoot).AppendAsync(action, target, detail, DateTimeOffset.Now);
            _auditUnavailable = false;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            if (!_auditUnavailable)
            {
                _auditUnavailable = true;
                AuditStatusText = $"Audit log unavailable: {exception.Message}";
                _reportStatus(AuditStatusText);
            }
        }
    }

    private async Task RefreshAuditAsync()
    {
        AuditEntries.Clear();
        if (_scannedRoot.Length == 0)
        {
            HasAuditEntries = false;
            AuditStatusText = "No activity recorded yet.";
            return;
        }

        try
        {
            var log = new TraceAuditLog(_scannedRoot);
            var entries = await log.ReadAsync(500);
            var verification = await log.VerifyAsync();
            foreach (var entry in entries.Take(8))
            {
                AuditEntries.Add(new TraceAuditRowViewModel(entry));
            }

            AuditTrendText = TraceAuditTrends.Build(entries, DateTimeOffset.Now).Describe();

            HasAuditEntries = entries.Count > 0;
            AuditStatusText = verification.IsValid
                ? $"chain verified · {verification.Count} entries"
                : $"chain broken at #{verification.BrokenSequence}: {verification.Problem}";
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            HasAuditEntries = false;
            AuditStatusText = $"Audit log unavailable: {exception.Message}";
        }
    }

    private bool CanVerifyFromGit() =>
        _baseline is not null && _scannedRoot.Length > 0 &&
        TraceBaselineVerifier.IsGitRevision(_baseline.SourceRevision);

    [RelayCommand(CanExecute = nameof(CanVerifyFromGit))]
    private async Task VerifyFromGitAsync()
    {
        if (_baseline is null)
        {
            return;
        }

        BaselineStatusText = "Verifying against Git...";
        _reportStatus(BaselineStatusText);
        try
        {
            var result = await TraceBaselineVerifier.VerifyAsync(_scannedRoot, _baseline);
            BaselineStatusText = result.Summary;
            if (result.Differences.Count > 0)
            {
                BaselineStatusText += " " + string.Join("; ", result.Differences.Take(3));
            }

            _reportStatus($"Git verification: {result.Summary}");
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
                                             or InvalidOperationException)
        {
            BaselineStatusText = $"Git verification failed: {exception.Message}";
            _reportStatus(BaselineStatusText);
        }
    }

    private Action? CreateSelection(string nodeId)
    {
        if (!_nodesById.TryGetValue(TraceIdentity.CreateKey(nodeId), out var viewModel))
        {
            return null;
        }

        return () => SelectNode(viewModel);
    }

    /// <summary>
    /// Selects one item by id. The link graph uses this so clicking a node lands
    /// on the same item in the tree, the table and the document panel.
    /// </summary>
    private void UpdateChain(TraceNodeViewModel node)
    {
        var chain = TraceChain.Build(_graph, node.Id);
        _chainRowsAll = chain is null
            ? []
            : [.. chain.Nodes
                .Where(member => member.ReachedBy is not null)
                .Select(member => new TraceChainRowViewModel(member, SelectNodeById))];
        ChainBreaks.Clear();
        if (chain is null)
        {
            ClearChain();
            return;
        }

        foreach (var chainBreak in chain.Breaks)
        {
            ChainBreaks.Add(new TraceChainBreakRowViewModel(chainBreak, SelectNodeById));
        }

        HasChain = true;
        HasChainBreaks = chain.Breaks.Count > 0;
        ChainHeader = $"Chain ({chain.Nodes.Count})";
        ChainSummary =
            $"{chain.DesignIds.Count} design · {chain.CodeIds.Count} code · {chain.TestIds.Count} tests · {BreakCount(chain.Breaks.Count)}";
        ApplyChainFilter();
    }

    private void ClearChain()
    {
        _chainRowsAll = [];
        ChainRows.Clear();
        ChainBreaks.Clear();
        HasChain = false;
        HasChainBreaks = false;
        ChainHeader = "Chain (0)";
        ChainSummary = "Select a requirement to see its design, code and test chain.";
    }

    private void ApplyChainFilter()
    {
        var broken = ChainBreaks
            .Select(item => TraceIdentity.CreateKey(item.ItemId))
            .ToHashSet(StringComparer.Ordinal);
        var visible = ChainOnlyBreaks
            ? _chainRowsAll.Where(row => broken.Contains(TraceIdentity.CreateKey(row.Id)))
            : _chainRowsAll;

        ChainRows.Clear();
        foreach (var row in visible)
        {
            ChainRows.Add(row);
        }
    }

    partial void OnChainOnlyBreaksChanged(bool value) => ApplyChainFilter();

    private static string BreakCount(int breaks) => breaks == 1 ? "1 break" : $"{breaks} breaks";

    private void SelectNodeById(string nodeId)
    {
        if (_nodesById.TryGetValue(TraceIdentity.CreateKey(nodeId), out var viewModel))
        {
            SelectNode(viewModel);
        }
    }

    private async Task LoadLatestBaselineAsync()
    {
        if (_scannedRoot.Length == 0)
        {
            return;
        }

        try
        {
            _baseline = await new TraceBaselineStore(_scannedRoot).LoadLatestAsync();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            _baseline = null;
            BaselineStatusText = $"Baseline could not be loaded: {exception.Message}";
        }

        UpdateBaselineSummary();
        ClearImpactState();
        ShowImpactCommand.NotifyCanExecuteChanged();
        UpdateConfigurationSummary();
        RefreshAssurance(_graph);
        await RefreshAuditAsync();
    }

    /// <summary>The overlay and its list describe one graph; a rescan invalidates both.</summary>
    private void ClearImpactState()
    {
        Impacts.Clear();
        ImpactHeader = "Impact (0)";
        ImpactSummary = string.Empty;
        HasImpacts = false;
        _impactGraph = null;
        _impactSourceGraph = null;
        ImpactExportText = string.Empty;
        ImpactPathText = string.Empty;
        HasImpactExport = false;
        VModel.SetImpactOverlay(null);
        ExportImpactCommand.NotifyCanExecuteChanged();
    }

    private void UpdateBaselineSummary()
    {
        BaselineTitle = _baseline is null ? "No frozen baseline" : _baseline.BaselineId;
        BaselineDetails = _baseline is null
            ? "Freeze the current graph to compare later changes."
            : $"{_baseline.NodeCount} items · {_baseline.RelationCount} links · {_baseline.DocumentCount} document(s) · {_baseline.FrozenAt.ToLocalTime():yyyy-MM-dd HH:mm} · hash {ShortHash(_baseline.ContentHash)}";
        VerifyFromGitCommand.NotifyCanExecuteChanged();
    }

    private async Task RefreshDocumentsAsync(string root, CancellationToken cancellationToken)
    {
        try
        {
            var scan = await new SupDocumentScanner().ScanAsync(root, cancellationToken);
            ApplyDocuments(scan);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            _documents = [];
            Documents.Clear();
            HasDocuments = false;
            DocumentsHeader = "DOCUMENTS (0)";
            DocumentSummary = "No managed documents.";
            DocumentStatusText = $"Documents could not be scanned: {exception.Message}";
            FreezeBaselineCommand.NotifyCanExecuteChanged();
        }
    }

    [RelayCommand]
    private void ShowDocuments() => IsKnowledgeView = false;

    [RelayCommand]
    private void ShowKnowledge() => IsKnowledgeView = true;

    partial void OnKnowledgeFilterChanged(string value) => RebuildKnowledge();

    private void RebuildKnowledge()
    {
        KnowledgeGroups.Clear();
        var pages = _documents.Where(document => document.IsWiki).ToList();
        var filter = KnowledgeFilter.Trim();
        var visible = pages
            .Where(document => filter.Length == 0 || MatchesKnowledgeFilter(document, filter))
            .ToList();
        foreach (var group in visible
                     .GroupBy(KnowledgeGroupKey)
                     .OrderBy(group => group.Key, StringComparer.OrdinalIgnoreCase))
        {
            var pageGroup = new KnowledgeGroupViewModel(group.Key);
            foreach (var document in group.OrderBy(item => item.DisplayTitle, StringComparer.OrdinalIgnoreCase))
            {
                if (Documents.FirstOrDefault(item => TraceIdentity.IsSameId(item.Id, document.Id)) is { } page)
                {
                    pageGroup.Pages.Add(page);
                }
            }

            KnowledgeGroups.Add(pageGroup);
        }

        var unlinked = pages.Count(document => document.Links.Count == 0);
        var noOwner = pages.Count(document => string.IsNullOrWhiteSpace(document.Owner));
        var broken = SupDocuments.ValidateLinks(pages, _graph)
            .Count(diagnostic => diagnostic.Code == TraceDiagnosticCode.UnknownDocumentLink);
        var tags = pages
            .SelectMany(document => document.Tags)
            .GroupBy(tag => tag, StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(group => group.Count())
            .ThenBy(group => group.Key, StringComparer.OrdinalIgnoreCase)
            .Take(6)
            .Select(group => $"{group.Key} ({group.Count()})")
            .ToList();

        KnowledgeSummary = pages.Count == 0
            ? "No knowledge pages."
            : $"{pages.Count} page(s) · {visible.Count} shown";
        KnowledgeIndexText = pages.Count == 0
            ? "Add kind: \"wiki\" to a polypane-doc block to publish a knowledge page."
            : $"not linked {unlinked} · no owner {noOwner} · broken links {broken}" +
              (tags.Count == 0 ? string.Empty : Environment.NewLine + "tags: " + string.Join(", ", tags));
        HasKnowledgePages = visible.Count > 0;
    }

    private static bool MatchesKnowledgeFilter(SupDocument document, string filter) =>
        document.Id.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
        document.DisplayTitle.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
        document.Source.DisplayName.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
        document.Tags.Any(tag => tag.Contains(filter, StringComparison.OrdinalIgnoreCase));

    private string KnowledgeGroupKey(SupDocument document)
    {
        if (_scannedRoot.Length == 0)
        {
            return "(project)";
        }

        var relative = Path.GetRelativePath(_scannedRoot, document.Source.FilePath);
        if (relative.StartsWith("..", StringComparison.Ordinal))
        {
            return "(project)";
        }

        var directory = Path.GetDirectoryName(relative);
        return string.IsNullOrEmpty(directory) ? "(project)" : directory.Replace('\\', '/');
    }

    private void ApplyDocuments(SupDocumentScanResult scan)
    {
        var previousSelection = SelectedDocument?.Id;
        _documents = scan.Documents;
        Documents.Clear();
        foreach (var document in _documents
                     .OrderBy(value => TraceIdentity.CreateKey(value.Id), StringComparer.Ordinal))
        {
            Documents.Add(new SupDocumentViewModel(document, () => SelectDocument(document)));
        }

        SelectedDocument = Documents.FirstOrDefault(item =>
                               string.Equals(item.Id, previousSelection, StringComparison.OrdinalIgnoreCase)) ??
                           Documents.FirstOrDefault();

        var problems = scan.Diagnostics
            .Concat(SupDocuments.ValidateLinks(_documents, _graph))
            .ToList();
        var unapproved = _documents.Count(document => !document.IsApproved);
        DocumentsHeader = $"DOCUMENTS ({_documents.Count})";
        HasDocuments = _documents.Count > 0;
        DocumentSummary = _documents.Count == 0
            ? "No managed documents."
            : $"{_documents.Count} document(s) · {_documents.Count - unapproved} approved";
        DocumentStatusText = unapproved > 0
            ? $"{unapproved} document(s) must be Approved or Released before freezing."
            : problems.Count == 0
                ? "All document links resolved."
                : $"{problems.Count} document diagnostic(s).";
        FreezeBaselineCommand.NotifyCanExecuteChanged();
        UpdateConfigurationSummary();
        RefreshProcessEvidence();
        RebuildKnowledge();
        RebuildDocumentGroup();
    }

    private void UpdateConfigurationSummary()
    {
        var baselineCount = 0;
        var evidenceCount = 0;
        if (_scannedRoot.Length > 0)
        {
            try
            {
                var baselineDirectory = new TraceBaselineStore(_scannedRoot).DirectoryPath;
                if (Directory.Exists(baselineDirectory))
                {
                    baselineCount = Directory.GetFiles(baselineDirectory, "baseline-*.json").Length;
                }

                var evidenceDirectory = new TraceEvidenceStore(_scannedRoot).DirectoryPath;
                if (Directory.Exists(evidenceDirectory))
                {
                    evidenceCount = Directory.GetDirectories(evidenceDirectory)
                        .Count(directory => !Path.GetFileName(directory).StartsWith('.'));
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
            }
        }

        var status = SupConfiguration.Summarize(_graph, _documents, baselineCount, evidenceCount);
        var changes = SupConfiguration.CompareToBaseline(_baseline, _graph, _documents);
        ConfigurationText = _baseline is null
            ? status.Summary
            : $"{status.Summary} · {changes.Summary}";
    }

    private void SelectDocument(SupDocument document)
    {
        SelectedDocument = Documents.FirstOrDefault(item =>
            string.Equals(item.Id, document.Id, StringComparison.OrdinalIgnoreCase));
        if (document.IsWiki)
        {
            return;
        }

        foreach (var link in document.Links)
        {
            if (_nodesById.TryGetValue(TraceIdentity.CreateKey(link), out var viewModel))
            {
                SelectNode(viewModel);
                return;
            }
        }
    }

    /// <summary>
    /// Selecting a document node on the knowledge graph opens that document. Unlike
    /// <see cref="SelectDocument"/> it does not jump to the first linked item.
    /// </summary>
    private void SelectDocumentById(string id)
    {
        SelectedDocument = Documents.FirstOrDefault(document => TraceIdentity.IsSameId(document.Id, id));
    }

    private void RefreshSelectedDocument()
    {
        ClearAiReview();
        DocumentDiffSummary = string.Empty;
        DocumentDiffText = string.Empty;
        HasDocumentDiff = false;
        if (SelectedDocument is not { } selected)
        {
            DocumentLifecycleStatus = string.Empty;
            DocumentLifecycleMessage = string.Empty;
            LifecycleActor = string.Empty;
            LifecycleApprovalId = string.Empty;
            LifecycleApprovedAt = string.Empty;
            EvidenceDraftId = string.Empty;
            SignatureStatusText = string.Empty;
            return;
        }

        var document = selected.Document;
        DocumentLifecycleStatus =
            $"{document.Id} · {document.VersionText} · {selected.StatusText} · {document.Source.DisplayName}";
        LifecycleActor = document.ApprovedBy.Length > 0
            ? document.ApprovedBy
            : document.Owner;
        LifecycleApprovalId = document.ApprovalId;
        LifecycleApprovedAt = document.ApprovedAt.Length > 0
            ? document.ApprovedAt
            : DateTimeOffset.Now.ToString("O");
        EvidenceDraftId = document.Id;
        DocumentLifecycleMessage = document.Supersedes.Length > 0
            ? $"Supersedes {document.Supersedes}."
            : string.Empty;
        RefreshSignatureStatus();
    }

    partial void OnDocumentLifecycleMessageChanged(string value) =>
        HasDocumentLifecycleMessage = !string.IsNullOrWhiteSpace(value);

    /// <summary>
    /// Reads the newest confirmation record for the selected requirement and re-verifies it. The check
    /// runs on selection rather than on demand because the answer depends on bytes on disk that can
    /// change outside the app.
    /// </summary>
    private void RefreshRequirementConfirmation(TraceNodeViewModel? node)
    {
        if (node is null || _scannedRoot.Length == 0 || !ReqGenGate.IsRequirementKind(node.Node.Kind))
        {
            HasRequirementConfirmation = false;
            RequirementConfirmationStatus = string.Empty;
            RequirementConfirmationDetail = string.Empty;
            RequirementConfirmationDiff = string.Empty;
            return;
        }

        HasRequirementConfirmation = true;
        RequirementConfirmationStatus = "Confirmation: checking…";
        RequirementConfirmationDetail = string.Empty;
        RequirementConfirmationDiff = string.Empty;
        _ = LoadRequirementConfirmationAsync(node);
    }

    private async Task LoadRequirementConfirmationAsync(TraceNodeViewModel node)
    {
        string status;
        string detail;
        string diff;
        try
        {
            var check = await ReqGenRecordCheck.VerifyAsync(_scannedRoot, node.Id).ConfigureAwait(true);
            if (!TraceIdentity.IsSameId(SelectedNode?.Id, node.Id))
            {
                return;
            }

            status = $"Confirmation: {check.Detail}";
            detail = check.HasRecord
                ? $"{ReqGenSignatureVerifier.Label(check.Status)} · {ReqGenStore.FolderName}/" +
                  $"{TraceIdentity.Normalize(node.Id)}.json" +
                  (check.KeyId.Length > 0 ? $" · key {check.KeyId[..Math.Min(8, check.KeyId.Length)]}" : string.Empty) +
                  (check.At.Length > 0 ? $" · {check.At}" : string.Empty) +
                  (check.SnapshotPath.Length == 0 ? " · no snapshot of this version" : string.Empty)
                : "No record under .polypane/trace/reqgen; confirming it would create one.";

            var changes = check.SnapshotPath.Length == 0
                ? null
                : await ReqGenRecordCheck.DiffAsync(_scannedRoot, node.Id).ConfigureAwait(true);
            if (!TraceIdentity.IsSameId(SelectedNode?.Id, node.Id))
            {
                return;
            }

            diff = changes is { HasChanges: true } ? RenderDiff(changes) : string.Empty;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
                                             or InvalidDataException)
        {
            if (!TraceIdentity.IsSameId(SelectedNode?.Id, node.Id))
            {
                return;
            }

            status = $"Confirmation: the record cannot be read ({exception.Message})";
            detail = string.Empty;
            diff = string.Empty;
        }

        RequirementConfirmationStatus = status;
        RequirementConfirmationDetail = detail;
        RequirementConfirmationDiff = diff;
    }

    /// <summary>
    /// The diff is the reason a stale requirement is actionable: the reviewer sees the exact lines that
    /// changed instead of only a hash mismatch.
    /// </summary>
    private static string RenderDiff(TraceDocumentDiffResult result)
    {
        const int limit = 40;
        var lines = result.Lines
            .Take(limit)
            .Select(line => (line.Kind == TraceDocumentDiffKind.Added ? "+ " : "- ") + line.Text);
        var body = $"{result.Summary}\n{string.Join('\n', lines)}";
        return result.Lines.Count <= limit ? body : $"{body}\n… {result.Lines.Count - limit} more line(s)";
    }

    /// <summary>The same check the auditor's CLI runs, so "re-check" never means something different.</summary>
    [RelayCommand]
    private Task VerifyRequirementConfirmationAsync()
    {
        if (SelectedNode is not { } node)
        {
            return Task.CompletedTask;
        }

        RequirementConfirmationStatus = "Confirmation: checking…";
        return LoadRequirementConfirmationAsync(node);
    }

    /// <summary>
    /// Re-confirming reads the text that is on disk now, shows it in the same review panel a candidate
    /// goes through, and appends a new record without rewriting the file. The reviewer still accepts;
    /// nothing is confirmed on their behalf.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanReconfirmRequirement))]
    private async Task ReconfirmRequirementAsync()
    {
        if (SelectedNode is not { } node || _scannedRoot.Length == 0)
        {
            return;
        }

        var read = ReqGenSlotsReader.ReadFile(node.SourcePath, node.Id);
        if (!read.IsSuccess || read.Slots is null)
        {
            RequirementConfirmationStatus = $"Confirmation: cannot re-confirm ({read.Problem})";
            _reportStatus(RequirementConfirmationStatus);
            return;
        }

        var documentHash = ReqGenWriter.DocumentHashOfFile(node.SourcePath);
        ReqGenConfirmResult? result;
        try
        {
            result = await _requirementReconfirm(
                _scannedRoot,
                CurrentTeamActor(),
                read.Slots,
                documentHash);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
                                             or InvalidOperationException)
        {
            RequirementConfirmationStatus = $"Confirmation: re-confirmation failed ({exception.Message})";
            _reportStatus(RequirementConfirmationStatus);
            return;
        }

        if (result is null)
        {
            _reportStatus($"{node.Id}: re-confirmation was cancelled.");
            return;
        }

        await ScanAsync(_scannedRoot);
        SelectNodeById(node.Id);
        _reportStatus($"{node.Id}: {result.SignatureText}");
    }

    private bool CanReconfirmRequirement() =>
        SelectedNode is { } node && _scannedRoot.Length > 0 && ReqGenGate.IsRequirementKind(node.Node.Kind);

    /// <summary>
    /// A signature only means something if it still covers the bytes on disk, so this is recomputed
    /// on every selection change rather than cached.
    /// </summary>
    private void RefreshSignatureStatus()
    {
        SignatureStatusText = DescribeSignature(SelectedDocument?.Document);
    }

    private string DescribeSignature(SupDocument? document)
    {
        if (document is null || _scannedRoot.Length == 0)
        {
            return string.Empty;
        }

        string content;
        try
        {
            content = File.ReadAllText(document.Source.FilePath);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return $"Signature unknown: {exception.Message}";
        }

        var store = new TraceApprovalStore(_scannedRoot);
        var check = TraceApprovalVerifier.Check(
            store.ReadLatest(document.Id),
            content,
            store.LoadTrustedKeys());
        return check.Status switch
        {
            TraceSignatureStatus.Verified => DescribeVerified(store, document.Id),
            TraceSignatureStatus.Stale => "Signed content changed after approval",
            TraceSignatureStatus.Unverified => "Signed by an unregistered key",
            TraceSignatureStatus.Invalid => $"Signature does not verify: {check.Problem}",
            _ => document.IsApproved ? "Approval declared, not signed" : "Not signed"
        };
    }

    private static string DescribeVerified(TraceApprovalStore store, string documentId)
    {
        var record = store.ReadLatest(documentId);
        var claim = record is null ? null : TraceApprovalClaims.TryParse(record.Payload);
        if (claim is null)
        {
            return "Signed";
        }

        var name = store.TrustedKeyName(claim.KeyId) ?? claim.Actor;
        var shortKey = claim.KeyId[..Math.Min(8, claim.KeyId.Length)];
        return $"Signed by {name} ({shortKey}) · {claim.At}";
    }

    /// <summary>
    /// Signs the current content and lifecycle state. Creates the project key on first use so the
    /// button does not dead-end on a fresh checkout.
    /// </summary>
    [RelayCommand]
    private async Task SignApprovalAsync()
    {
        if (SelectedDocument is not { } selected || _scannedRoot.Length == 0)
        {
            return;
        }

        var document = _documents.FirstOrDefault(item => TraceIdentity.IsSameId(item.Id, selected.Id));
        if (document is null)
        {
            SignatureStatusText = "The selected document is no longer present in the scan.";
            return;
        }

        try
        {
            SignatureStatusText = await SignDocumentAsync(document).ConfigureAwait(true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
                                             or CryptographicException or ArgumentException)
        {
            SignatureStatusText = $"The approval could not be signed: {exception.Message}";
            _reportStatus(SignatureStatusText);
            return;
        }

        _reportStatus($"{document.Id}: {SignatureStatusText}");
        await TryAuditAsync(TraceAuditActions.DocumentSign, document.Id, "signed approval");
        await RefreshAuditAsync();
    }

    private async Task<string> SignDocumentAsync(SupDocument document)
    {
        var store = new TraceApprovalStore(_scannedRoot);
        var created = !store.HasLocalKey;
        using var key = created ? store.CreateLocalKey(SignerName(document)) : store.TryLoadLocalKey();
        if (key is null)
        {
            return "The local signing key could not be read.";
        }

        var text = await ReadTextAsync(document.Source.FilePath).ConfigureAwait(true);
        var claim = new TraceApprovalClaim
        {
            DocumentId = document.Id,
            Version = document.Version,
            ContentHash = TraceApprovalClaims.ContentHash(text.Text),
            Decision = document.Status.ToString(),
            Actor = string.IsNullOrWhiteSpace(LifecycleActor) ? key.KeyId : LifecycleActor.Trim(),
            At = DateTimeOffset.UtcNow.ToString("O"),
            KeyId = key.KeyId
        };
        var payload = TraceApprovalClaims.Canonicalize(claim);
        await store.AppendAsync(new TraceApprovalRecord(payload, key.Sign(payload))).ConfigureAwait(true);
        RefreshSignatureStatus();

        // The moment a key exists is the moment it can leak: say so here rather than in a wiki page.
        var hygiene = await TraceKeyHygiene.CheckAsync(_scannedRoot).ConfigureAwait(true);
        if (hygiene.Text.Length > 0)
        {
            SignatureStatusText = $"{SignatureStatusText} · {hygiene.Text}";
        }

        return created ? $"{SignatureStatusText} · new key created" : SignatureStatusText;
    }

    private string SignerName(SupDocument document) =>
        !string.IsNullOrWhiteSpace(LifecycleActor) ? LifecycleActor.Trim() : document.Owner.Length > 0
            ? document.Owner
            : Environment.UserName;

    [RelayCommand]
    private async Task ApplyDocumentTransitionAsync(string? transition)
    {
        if (SelectedDocument is not { } selected ||
            _scannedRoot.Length == 0 ||
            !Enum.TryParse<SupDocumentTransition>(transition, ignoreCase: true, out var parsed))
        {
            return;
        }

        var document = _documents.FirstOrDefault(item => TraceIdentity.IsSameId(item.Id, selected.Id));
        if (document is null)
        {
            DocumentLifecycleMessage = "The selected document is no longer present in the scan.";
            return;
        }

        var result = SupDocumentLifecycle.Apply(
            document,
            parsed,
            LifecycleActor,
            LifecycleApprovalId,
            LifecycleApprovedAt);
        if (!result.Allowed)
        {
            DocumentLifecycleMessage = string.Join(" ", result.Problems);
            return;
        }

        if (parsed == SupDocumentTransition.Approve)
        {
            var gate = await CheckApprovalAsync(
                ApprovalKind.DocumentApproval,
                _lastScanRevision,
                document.Id);
            if (!gate.Allowed)
            {
                DocumentLifecycleMessage = $"Team approval required: {gate.Reason}";
                return;
            }
        }

        var path = document.Source.FilePath;
        if (!IsWritableMarkdown(_scannedRoot, path))
        {
            DocumentLifecycleMessage = "The document is outside the scanned project or is not Markdown.";
            return;
        }

        try
        {
            var current = await ReadTextAsync(path);
            var updated = SupDocumentEditor.SetFields(
                current.Text,
                document.Id,
                SupDocumentLifecycle.Fields(result.Document!));
            if (!await WriteMarkdownAsync(path, updated, current.HasBom, current.Hash))
            {
                DocumentLifecycleMessage =
                    "The file changed on disk since it was loaded; the transition was not written. Rescan and try again.";
                _reportStatus(DocumentLifecycleMessage);
                return;
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
                                             or InvalidOperationException)
        {
            DocumentLifecycleMessage = $"The transition could not be written: {exception.Message}";
            _reportStatus(DocumentLifecycleMessage);
            return;
        }

        var id = document.Id;
        await ScanAsync(_scannedRoot);
        if (_documents.FirstOrDefault(item => TraceIdentity.IsSameId(item.Id, id)) is { } refreshed)
        {
            SelectDocument(refreshed);
        }

        DocumentLifecycleMessage =
            $"{id}: {result.From} → {result.To}. Declared actor: {LifecycleActor.Trim()}.";
        _reportStatus(DocumentLifecycleMessage);

        // A project that has a signing key should not need a second click to make the approval
        // verifiable; one without a key keeps recording a declared approval, as it always did.
        if (result.To is SupDocumentStatus.Approved or SupDocumentStatus.Released &&
            _documents.FirstOrDefault(item => TraceIdentity.IsSameId(item.Id, id)) is { } approved &&
            new TraceApprovalStore(_scannedRoot).HasLocalKey)
        {
            try
            {
                await SignDocumentAsync(approved).ConfigureAwait(true);
                _reportStatus($"{DocumentLifecycleMessage} {SignatureStatusText}");
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
                                                 or CryptographicException or ArgumentException)
            {
                SignatureStatusText = $"The approval could not be signed: {exception.Message}";
                _reportStatus(SignatureStatusText);
            }
        }
        await TryAuditAsync(
            TraceAuditActions.DocumentTransition,
            id,
            $"{result.From} -> {result.To} by {LifecycleActor.Trim()}");
        await RefreshAuditAsync();
    }

    [RelayCommand]
    private async Task LoadDocumentDiffAsync()
    {
        if (_baseline is null)
        {
            DocumentDiffSummary = "Freeze a baseline before comparing document versions.";
            DocumentDiffText = string.Empty;
            HasDocumentDiff = false;
            return;
        }

        if (SelectedDocument is not { } selected || _scannedRoot.Length == 0)
        {
            return;
        }

        var document = _documents.FirstOrDefault(item => TraceIdentity.IsSameId(item.Id, selected.Id));
        if (document is null)
        {
            DocumentDiffSummary = "The selected document is no longer present in the scan.";
            DocumentDiffText = string.Empty;
            HasDocumentDiff = false;
            return;
        }

        try
        {
            var relative = Path.GetRelativePath(_scannedRoot, document.Source.FilePath).Replace('\\', '/');
            var current = await ReadTextAsync(document.Source.FilePath);
            var diff = TraceDocumentDiff.CompareToBaseline(_baseline, relative, current.Text);
            if (diff is null)
            {
                DocumentDiffSummary = $"{relative} is not part of the frozen baseline.";
                DocumentDiffText = string.Empty;
                HasDocumentDiff = false;
                return;
            }

            DocumentDiffSummary = diff.Summary + (diff.Truncated ? " · first 200 lines shown" : string.Empty);
            DocumentDiffText = string.Join('\n', diff.Lines.Select(line => line.Kind == TraceDocumentDiffKind.Added
                ? $"+ {diff.RelativePath}:{line.CurrentLine}  {line.Text}"
                : $"- {diff.RelativePath} (baseline):{line.BaselineLine}  {line.Text}"));
            HasDocumentDiff = diff.HasChanges;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            DocumentDiffSummary = $"The document could not be read: {exception.Message}";
            DocumentDiffText = string.Empty;
            HasDocumentDiff = false;
        }
    }

    [RelayCommand]
    private async Task CreateDocumentDraftAsync()
    {
        if (_baseline is null)
        {
            DocumentLifecycleMessage = "Freeze a baseline before creating a draft from frozen history.";
            return;
        }

        if (SelectedDocument is not { } selected || _scannedRoot.Length == 0)
        {
            return;
        }

        var current = _documents.FirstOrDefault(item => TraceIdentity.IsSameId(item.Id, selected.Id));
        var frozen = _baseline.Documents.FirstOrDefault(item =>
            current is not null && TraceIdentity.IsSameId(item.Id, current.Id));
        if (frozen is null)
        {
            DocumentLifecycleMessage = "The selected document has no frozen record to draft from.";
            return;
        }

        var newId = SupDocumentDrafts.UniqueId(
            $"{frozen.Id}-DRAFT",
            _documents.Select(document => document.Id));
        var version = SupDocumentDrafts.NextVersion(frozen.Version);
        var markdown = SupDocumentDrafts.CreateMarkdown(frozen, newId, version);
        var relative = Path.Combine("docs", $"{newId}.md");
        var path = UniquePath(Path.Combine(_scannedRoot, relative));
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await WriteMarkdownAsync(path, markdown, hasBom: false);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            DocumentLifecycleMessage = $"The draft could not be written: {exception.Message}";
            _reportStatus(DocumentLifecycleMessage);
            return;
        }

        await ScanAsync(_scannedRoot);
        if (_documents.FirstOrDefault(item => TraceIdentity.IsSameId(item.Id, newId)) is { } created)
        {
            SelectDocument(created);
        }

        DocumentLifecycleMessage =
            $"Created draft {newId} v{version} from {frozen.Id}; it supersedes {frozen.Id}. " +
            "The frozen baseline was not changed.";
        _reportStatus(DocumentLifecycleMessage);
        await TryAuditAsync(TraceAuditActions.DocumentDraft, newId, $"supersedes {frozen.Id} · v{version}");
        await RefreshAuditAsync();
    }

    [RelayCommand]
    private async Task CreateEvidenceSkeletonAsync()
    {
        if (SelectedEvidenceTemplate is not { } option ||
            _scannedRoot.Length == 0 ||
            OrganizationEvidenceTemplateCatalog.Find(option.Id) is not { } template)
        {
            return;
        }

        var requested = EvidenceDraftId.Trim();
        if (requested.Length == 0)
        {
            DocumentLifecycleMessage = "Enter an id for the new record.";
            return;
        }

        var id = SupDocumentDrafts.UniqueId(requested, _documents.Select(document => document.Id));
        var markdown = OrganizationEvidenceTemplateCatalog.CreateSkeletonMarkdown(template, id, "0.1");
        var fileName = Path.GetFileNameWithoutExtension(template.FileName);
        var path = UniquePath(Path.Combine(_scannedRoot, "docs", $"{fileName}.md"));
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await WriteMarkdownAsync(path, markdown, hasBom: false);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            DocumentLifecycleMessage = $"The skeleton could not be written: {exception.Message}";
            _reportStatus(DocumentLifecycleMessage);
            return;
        }

        await ScanAsync(_scannedRoot);
        if (_documents.FirstOrDefault(item => TraceIdentity.IsSameId(item.Id, id)) is { } created)
        {
            SelectDocument(created);
        }

        DocumentLifecycleMessage =
            $"Created {template.Process} draft {id}. Fill {string.Join(", ", template.RequiredFields)} before submitting for review.";
        _reportStatus(DocumentLifecycleMessage);
        await TryAuditAsync(TraceAuditActions.DocumentSkeleton, id, template.EvidenceType);
        await RefreshAuditAsync();
    }

    private static string UniquePath(string path)
    {
        if (!File.Exists(path))
        {
            return path;
        }

        var directory = Path.GetDirectoryName(path)!;
        var name = Path.GetFileNameWithoutExtension(path);
        var extension = Path.GetExtension(path);
        for (var suffix = 2; suffix < 10_000; suffix++)
        {
            var candidate = Path.Combine(directory, $"{name}-{suffix}{extension}");
            if (!File.Exists(candidate))
            {
                return candidate;
            }
        }

        throw new InvalidOperationException($"No free file name could be derived from '{path}'.");
    }

    private static string ShortHash(string hash) =>
        hash.Length > 12 ? hash[..12] : hash;

    private void SelectDiagnostic(TraceDiagnosticViewModel diagnostic)
    {
        if (diagnostic?.NodeId is not null && _nodesById.TryGetValue(TraceIdentity.CreateKey(diagnostic.NodeId), out var node))
        {
            SelectNode(node);
        }
    }

    /// <summary>
    /// Managed polypane-doc documents are not trace items, so the scanner never turns them into
    /// graph nodes. The Processes tree still has to show them: <c>+ Doc</c> writes a file, and a
    /// file the navigator does not list reads as a failed creation.
    /// </summary>
    private void RebuildDocumentGroup()
    {
        foreach (var group in Groups)
        {
            group.Documents = [];
        }

        for (var index = Groups.Count - 1; index >= 0; index--)
        {
            if (string.Equals(Groups[index].Name, DocumentsGroupName, StringComparison.Ordinal))
            {
                Groups.RemoveAt(index);
            }
        }

        _documentRowsById.Clear();
        // Row objects are replaced on every rebuild, so the trash button must not keep pointing at
        // a row that no longer exists in the tree.
        _selectedDocumentRow = null;
        DeleteSelectedNodeCommand.NotifyCanExecuteChanged();
        if (_documents.Count == 0)
        {
            return;
        }

        var unattached = new List<TraceDocumentRowViewModel>();
        foreach (var document in _documents.OrderBy(
                     document => TraceIdentity.CreateKey(document.Id),
                     StringComparer.Ordinal))
        {
            var row = new TraceDocumentRowViewModel(document, SelectDocumentRow, DocumentMenuFor(document));
            _documentRowsById[TraceIdentity.CreateKey(row.Id)] = row;
            if (ResolveDocumentProcess(document) is { } process && EnsureGroup(process) is { } group)
            {
                if (group.Nodes.Count > 0 && group.Nodes[^1].IsLastInGroup)
                {
                    // Items now have documents below them, so the rail continues instead of ending.
                    group.Nodes[^1].IsLastInGroup = false;
                }

                group.Documents = [.. group.Documents, row];
            }
            else
            {
                unattached.Add(row);
            }
        }

        foreach (var group in Groups)
        {
            if (group.Documents.Count > 0)
            {
                group.Documents[^1].IsLastInGroup = true;
            }
        }

        if (unattached.Count > 0)
        {
            // Only documents that name no module end up here. Inventing a bucket for the rest would
            // split the same module across two places in the tree.
            Groups.Add(new ProcessGroupViewModel(DocumentsGroupName, [], isExpanded: true, unattached));
        }

        SyncDocumentRowSelection();
    }

    /// <summary>
    /// Which module a document belongs to, in order of how explicit the declaration is: the
    /// processes it claims to supply evidence for, the folder it was filed in, then the process its
    /// identifier spells out.
    /// </summary>
    private string? ResolveDocumentProcess(SupDocument document)
    {
        foreach (var declared in document.Processes)
        {
            if (CanonicalProcess(declared) is { } canonical)
            {
                return canonical;
            }
        }

        if (_scannedRoot.Length > 0)
        {
            var relative = Path.GetRelativePath(_scannedRoot, document.Source.FilePath).Replace('\\', '/');
            var segments = relative.Split('/');
            if (segments.Length >= 3 && CanonicalProcess(segments[1]) is { } fromFolder)
            {
                return fromFolder;
            }
        }

        foreach (var token in document.Id.Split('-', StringSplitOptions.RemoveEmptyEntries))
        {
            if (CanonicalProcess(token) is { } fromId)
            {
                return fromId;
            }
        }

        return null;
    }

    private static string? CanonicalProcess(string value) => value.Length == 0
        ? null
        : TraceProcessValues.All.FirstOrDefault(process => string.Equals(
            StripSeparators(process),
            StripSeparators(value),
            StringComparison.OrdinalIgnoreCase));

    private static string StripSeparators(string value) =>
        new([.. value.Where(char.IsLetterOrDigit)]);

    /// <summary>Finds the module group, creating it in canonical order when only documents use it.</summary>
    private ProcessGroupViewModel? EnsureGroup(string process)
    {
        if (Groups.FirstOrDefault(group => string.Equals(group.Name, process, StringComparison.Ordinal)) is { } existing)
        {
            return existing;
        }

        var position = Groups.Count;
        var target = TraceProcessValues.All.ToList().IndexOf(process);
        for (var index = 0; index < Groups.Count; index++)
        {
            var current = TraceProcessValues.All.ToList().IndexOf(Groups[index].Name);
            if (current >= 0 && target >= 0 && current > target)
            {
                position = index;
                break;
            }
        }

        var group = new ProcessGroupViewModel(process, [], _expandedGroups.Contains(process));
        Groups.Insert(position, group);
        return group;
    }

    /// <summary>
    /// Set by the window: a view model that reaches for the clipboard itself cannot be tested, and
    /// ordinary tests run without a window at all.
    /// </summary>
    public Func<string, Task>? CopyText { get; set; }

    private TraceRowMenu RowMenuFor(TraceNode node) => new(
        node.Id,
        node.Source.FilePath,
        _openSource,
        DeleteNodeAsync,
        _scannedRoot.Length == 0 ? null : () => ScanAsync(_scannedRoot),
        text => CopyText?.Invoke(text) ?? Task.CompletedTask,
        GitMenuFor(node.Source.FilePath));

    private TraceRowMenu DocumentMenuFor(SupDocument document) =>
        DocumentMenuFor(document.Id, document.Source.FilePath);

    private TraceRowMenu DocumentMenuFor(string id, string path) => new(
        id,
        path,
        _openSource,
        DeleteDocumentAsync,
        _scannedRoot.Length == 0 ? null : () => ScanAsync(_scannedRoot),
        text => CopyText?.Invoke(text) ?? Task.CompletedTask,
        GitMenuFor(path));

    private GitRowMenu? GitMenuFor(string path) =>
        _git is { HasRepository: true } session ? new GitRowMenu(path, session) : null;

    /// <summary>
    /// Row menus capture the file state when they are built, so a fresh status has to rebuild them:
    /// otherwise "Discard" stays enabled on a file that was just committed.
    /// </summary>
    private void RebuildRowMenus()
    {
        foreach (var node in _nodesById.Values)
        {
            node.Menu = RowMenuFor(node.Node);
        }

        foreach (var row in _documentRowsById.Values)
        {
            row.Menu = DocumentMenuFor(row.Id, row.SourcePath);
        }
    }

    private void SelectDocumentRow(TraceDocumentRowViewModel row)
    {
        if (_selectedNode is not null)
        {
            _selectedNode.IsSelected = false;
        }

        _selectedNode = null;
        _selectedDocumentRow = row;
        DeleteSelectedNodeCommand.NotifyCanExecuteChanged();
        SelectDocumentById(row.Id);
        SyncDocumentRowSelection();
    }

    /// <summary>Highlights the row of <see cref="SelectedDocument"/> and nothing else.</summary>
    private void SyncDocumentRowSelection()
    {
        var selected = SelectedDocument?.Id;
        foreach (var pair in _documentRowsById)
        {
            pair.Value.IsSelected =
                selected is not null && TraceIdentity.IsSameId(pair.Value.Id, selected);
        }
    }

    private void ClearDocumentRowSelection()
    {
        foreach (var row in _documentRowsById.Values)
        {
            row.IsSelected = false;
        }
    }

    private void ApplyGraph(TraceGraph graph)
    {
        var previousSelectionId = _selectedNode?.Id;
        _graph = graph;
        Coverage.Load(graph);
        _tableSource = TraceTable.Build(graph);
        _nodesById.Clear();
        Groups.Clear();

        var gapCounts = graph.Diagnostics
            .Where(diagnostic => IsGap(diagnostic.Code) && diagnostic.NodeId is not null)
            .GroupBy(diagnostic => TraceIdentity.CreateKey(diagnostic.NodeId))
            .ToDictionary(group => group.Key, group => group.Count(), StringComparer.Ordinal);

        var nodes = graph.Nodes
            .Select(node =>
            {
                var key = TraceIdentity.CreateKey(node.Id);
                var gaps = gapCounts.TryGetValue(key, out var count) ? count : 0;
                var viewModel = new TraceNodeViewModel(node, SelectNode, gaps, RowMenuFor(node));
                _nodesById[key] = viewModel;
                return viewModel;
            })
            .ToList();

        var byProcess = new Dictionary<string, List<TraceNodeViewModel>>(StringComparer.Ordinal);
        foreach (var process in TraceProcessValues.All)
        {
            var members = nodes
                .Where(node => node.Node.Processes.Contains(process, StringComparer.OrdinalIgnoreCase))
                .OrderBy(node => node.Node.Kind)
                .ThenBy(node => node.Id, StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (members.Count > 0)
            {
                members[^1].IsLastInGroup = true;
                byProcess[process] = members;
            }
        }

        var unassigned = nodes
            .Where(node => node.Node.Processes.Count == 0)
            .OrderBy(node => node.Node.Kind)
            .ThenBy(node => node.Id, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var expanded = _expandedGroups;
        foreach (var process in TraceProcessValues.All)
        {
            if (byProcess.TryGetValue(process, out var members))
            {
                AddGroup(new ProcessGroupViewModel(process, members, expanded.Contains(process)));
            }
        }

        if (unassigned.Count > 0)
        {
            unassigned[^1].IsLastInGroup = true;
            AddGroup(new ProcessGroupViewModel("Unassigned", unassigned, expanded.Contains("Unassigned")));
        }

        RebuildDocumentGroup();

        var gapTotal = graph.Diagnostics.Count(diagnostic => IsGap(diagnostic.Code));
        var suspectTotal = graph.Diagnostics.Count(diagnostic => diagnostic.Code == TraceDiagnosticCode.SuspectRelation);
        var dataIssues = graph.Diagnostics.Count(diagnostic =>
            diagnostic.Severity == TraceDiagnosticSeverity.Error && !IsGap(diagnostic.Code));
        SummaryText = graph.IsEmpty
            ? "No trace items in this folder."
            : $"{graph.Nodes.Count} items · {graph.Relations.Count} links · {gapTotal} gaps · {suspectTotal} suspect · {dataIssues} data issue(s)";
        IsEmpty = graph.IsEmpty;
        OnPropertyChanged(nameof(HasNodes));
        if (graph.IsEmpty)
        {
            EmptyTitle = _scannedRoot.Length == 0 ? "Open a project folder" : "No trace items in this folder";
            EmptyMessage = _scannedRoot.Length == 0
                ? "PolyPane only reads Markdown. Point it at a folder and every polypane block inside becomes a trace item."
                : "Nothing in this folder declares a polypane block yet. Create the sample project, or import an Excel or Word table.";
        }

        LoadDiagnostics(graph);
        RefreshAssurance(graph);
        RefreshTable();
        RefreshVerificationRuns();
        RefreshCoverage(graph);
        UpdateConfigurationSummary();
        UpdateRuleSummary();

        TraceNodeViewModel? selection = null;
        if (previousSelectionId is not null)
        {
            _nodesById.TryGetValue(TraceIdentity.CreateKey(previousSelectionId), out selection);
        }

        selection ??= Groups.SelectMany(group => group.Nodes).FirstOrDefault();
        SelectNode(selection);
        RefreshNextStep();
    }

    private void RefreshAssurance(TraceGraph graph)
    {
        if (_impactSourceGraph is not null && !ReferenceEquals(_impactSourceGraph, graph))
        {
            ClearImpactState();
        }

        _assurance = TraceAssurance.Assess(graph);
        Assessments.Clear();
        foreach (var process in _assurance.Processes)
        {
            Assessments.Add(new ProcessAssessmentViewModel(process));
        }

        HasAssessments = Assessments.Count > 0;
        AssuranceSummary = _assurance.Summary;
        VModel.Update(_assurance, graph, _evidenceEntries, _baseline, _documents);
        RefreshProcessEvidence();
        FreezeBaselineCommand.NotifyCanExecuteChanged();
        ShowImpactCommand.NotifyCanExecuteChanged();
        BuildEvidencePackageCommand.NotifyCanExecuteChanged();
    }

    /// <summary>
    /// Evaluates the twenty-two process evidence slots against the scanned documents
    /// and the project policy. It reports facts; it never declares compliance.
    /// </summary>
    private void RefreshProcessEvidence()
    {
        if (_scannedRoot.Length == 0)
        {
            _allProcessEvidenceRows = [];
            ProcessEvidence.Clear();
            HasFilteredProcessEvidence = false;
            EvidenceAreas = [AllEvidenceAreas];
            EvidenceSummaryText = "Scan a project to evaluate process evidence.";
            EvidenceFirstGapText = string.Empty;
            HasEvidenceFirstGap = false;
            return;
        }

        var policy = TraceEvidencePolicy.Load(_scannedRoot);
        var entries = TraceProcessEvidence.Evaluate(_documents, policy.Policy);
        _allProcessEvidenceRows =
        [
            .. entries.Select(entry => new ProcessEvidenceRowViewModel(entry, OpenEvidenceSource))
        ];

        EvidenceAreas =
        [
            AllEvidenceAreas,
            .. entries.Select(entry => entry.Area)
                .Distinct(StringComparer.Ordinal)
                .OrderBy(area => area, StringComparer.Ordinal)
        ];
        if (!EvidenceAreas.Contains(SelectedEvidenceArea, StringComparer.Ordinal))
        {
            SelectedEvidenceArea = AllEvidenceAreas;
        }

        var summary = TraceProcessEvidence.Summarize(entries);
        var policyNote = policy.IsValid ? string.Empty : " · policy rejected, defaults used";
        EvidenceSummaryText =
            $"{summary.Text} · catalog {Aspice31EvidenceCatalog.CatalogVersion}{policyNote}";

        var firstGap = entries.FirstOrDefault(entry => entry.Required && entry.IsGap);
        HasEvidenceFirstGap = firstGap is not null;
        EvidenceFirstGapText = firstGap is null
            ? "No required evidence gap in the current scan."
            : $"First gap: {firstGap.Process} · {firstGap.SlotId} — {firstGap.Reason}";

        RefreshProcessEvidenceRows();
    }

    private void RefreshProcessEvidenceRows()
    {
        ProcessEvidence.Clear();
        foreach (var row in _allProcessEvidenceRows)
        {
            if (SelectedEvidenceArea != AllEvidenceAreas &&
                !string.Equals(row.Entry.Area, SelectedEvidenceArea, StringComparison.Ordinal))
            {
                continue;
            }

            if (SelectedEvidenceState != AllEvidenceStates &&
                !string.Equals(row.State, SelectedEvidenceState, StringComparison.Ordinal))
            {
                continue;
            }

            ProcessEvidence.Add(row);
        }

        HasFilteredProcessEvidence = ProcessEvidence.Count > 0;
    }

    private void OpenEvidenceSource(ProcessEvidenceRowViewModel row)
    {
        if (row.Entry.SourcePath.Length > 0)
        {
            _ = _openSource(row.Entry.SourcePath);
        }
    }

    /// <summary>
    /// Keeps one actionable hint in front of the user: what to do next with the graph
    /// they are looking at, and why a gated action is still disabled.
    /// </summary>
    private void RefreshNextStep()
    {
        HasNextStep = !_graph.IsEmpty;
        if (!HasNextStep)
        {
            NextStepText = string.Empty;
            return;
        }

        var gaps = _graph.Diagnostics.Count(diagnostic => IsGap(diagnostic.Code));
        if (gaps > 0)
        {
            NextStepText = gaps == 1
                ? "1 gap to close. Next: open the first item and add the missing link."
                : $"{gaps} gaps to close. Next: open the first item and add the missing link.";
            return;
        }

        if (_baseline is null)
        {
            NextStepText = CanFreezeBaseline()
                ? "No gaps. Next: freeze a baseline so reviewers get a frozen package."
                : $"No gaps. Next: clear what blocks the baseline freeze — {FreezeBlockerText()}.";
            return;
        }

        NextStepText = HasExport
            ? "Baseline frozen and review package exported. Next: hand the Gaps page to your auditor."
            : "Baseline frozen. Next: export the review package.";
    }

    private string FreezeBlockerText()
    {
        var blockers = new List<string>();
        if (_assurance.ErrorCount > 0)
        {
            blockers.Add(_assurance.ErrorCount == 1 ? "1 graph error" : $"{_assurance.ErrorCount} graph errors");
        }

        var unapproved = _documents.Count(document => !document.IsApproved);
        if (unapproved > 0)
        {
            blockers.Add(unapproved == 1 ? "1 document not approved" : $"{unapproved} documents not approved");
        }

        return blockers.Count == 0 ? "no blocker is reported yet" : string.Join(" and ", blockers);
    }

    [RelayCommand]
    private void GoToNextStep()
    {
        if (_graph.IsEmpty)
        {
            SelectProjectFolderCommand.Execute(null);
            return;
        }

        var firstGap = _graph.Diagnostics
            .FirstOrDefault(diagnostic => IsGap(diagnostic.Code) && diagnostic.NodeId is not null);
        if (firstGap?.NodeId is not null)
        {
            SelectNodeById(firstGap.NodeId);
            return;
        }

        if (_baseline is null)
        {
            if (FreezeBaselineCommand.CanExecute(null))
            {
                FreezeBaselineCommand.Execute(null);
            }

            return;
        }

        if (ExportReviewCommand.CanExecute(null))
        {
            ExportReviewCommand.Execute(null);
        }
    }

    private void LoadDiagnostics(TraceGraph graph)
    {
        Diagnostics.Clear();
        foreach (var diagnostic in graph.Diagnostics.Take(200))
        {
            Diagnostics.Add(new TraceDiagnosticViewModel(diagnostic, SelectDiagnostic));
        }

        DiagnosticsHeader = $"Diagnostics ({graph.Diagnostics.Count})";
        HasDiagnostics = Diagnostics.Count > 0;
    }

    private void SelectProcess(string process)
    {
        var group = Groups.FirstOrDefault(candidate =>
            string.Equals(candidate.Name, process, StringComparison.OrdinalIgnoreCase));
        var node = group?.Nodes.FirstOrDefault();
        if (node is not null)
        {
            SelectNode(node);
        }
    }

    private void SelectNode(TraceNodeViewModel? node)    {
        if (node is null)
        {
            if (_selectedNode is not null)
            {
                _selectedNode.IsSelected = false;
            }

            _selectedNode = null;
            HasSelection = false;
            SelectionTitle = "No item selected";
            SelectionKind = string.Empty;
            SelectionDetails = string.Empty;
            SelectionState = string.Empty;
            Upstream.Clear();
            Downstream.Clear();
            SelectionGaps.Clear();
            HasUpstream = false;
            HasDownstream = false;
            HasGaps = false;
            UpstreamHeader = "Upstream (0)";
            DownstreamHeader = "Downstream (0)";
            GapsHeader = "Gaps (0)";
            ClearChain();
            References.Clear();
            ReferencesHeader = "References (0)";
            HasReferences = false;
            LinkTargets.Clear();
            SelectedLinkTarget = null;
            HasLinkTargets = false;
            ClearDocument();
            AttributeOwner = string.Empty;
            AttributeStatus = string.Empty;
            AttributeVerification = string.Empty;
            SelectionAttributes = "No attributes declared.";
            foreach (var row in TableRows)
            {
                row.IsSelected = false;
            }

            SyncSelectedTableRow(string.Empty);
            OnPropertyChanged(nameof(SelectedNode));
            OpenSourceCommand.NotifyCanExecuteChanged();
            DeleteSelectedNodeCommand.NotifyCanExecuteChanged();
            RefreshRequirementConfirmation(null);
            ReconfirmRequirementCommand.NotifyCanExecuteChanged();
            return;
        }

        if (_selectedNode is not null && !ReferenceEquals(_selectedNode, node))
        {
            _selectedNode.IsSelected = false;
        }

        // The trash button follows the last row the person touched, so it must not point at a
        // document row while an item row is selected.
        _selectedDocumentRow = null;
        _selectedNode = node;
        node.IsSelected = true;
        ClearDocumentRowSelection();
        // A collapsed group would hide the item the user just selected from the table or the graph.
        foreach (var group in Groups)
        {
            if (group.Nodes.Contains(node))
            {
                group.IsExpanded = true;
                break;
            }
        }
        HasSelection = true;
        SelectionTitle = $"{node.Id} · {node.Title}";
        SelectionKind = $"{node.KindText} · {node.ProcessText}";
        SelectionDetails = $"{node.SourceText} · revision {node.RevisionText}";
        AttributeOwner = node.Node.GetAttribute(TraceAttributeNames.Owner) ?? string.Empty;
        AttributeStatus = node.Node.GetAttribute(TraceAttributeNames.Status) ?? string.Empty;
        AttributeVerification = node.Node.GetAttribute(TraceAttributeNames.Verification) ?? string.Empty;
        SelectionAttributes = node.Node.Attributes.Count == 0
            ? "No attributes declared."
            : string.Join(" · ", node.Node.Attributes.Select(attribute => $"{attribute.Name} {attribute.Value}"));
        foreach (var row in TableRows)
        {
            row.IsSelected = TraceIdentity.IsSameId(row.Id, node.Id);
        }
        var incident = _graph.GetIncoming(node.Id).Concat(_graph.GetOutgoing(node.Id)).ToList();
        var suspect = incident.Count(relation => relation.Status == TraceLinkStatus.Suspect);
        var retracted = incident.Count(relation => relation.Status == TraceLinkStatus.Retracted);
        SelectionState = suspect > 0
            ? $"{suspect} suspect link(s)"
            : retracted > 0
                ? $"{retracted} retracted link(s)"
                : incident.Count == 0
                    ? "No links"
                    : "All links active";

        FillLinks(Upstream, _graph.GetDirectUpstream(node.Id), upstream: true);
        FillLinks(Downstream, _graph.GetDirectDownstream(node.Id), upstream: false);
        UpstreamHeader = $"Upstream ({Upstream.Count})";
        DownstreamHeader = $"Downstream ({Downstream.Count})";
        HasUpstream = Upstream.Count > 0;
        HasDownstream = Downstream.Count > 0;

        SelectionGaps.Clear();
        foreach (var diagnostic in _graph.Diagnostics
                     .Where(diagnostic => IsGap(diagnostic.Code) &&
                                          string.Equals(
                                              TraceIdentity.CreateKey(diagnostic.NodeId),
                                              TraceIdentity.CreateKey(node.Id),
                                              StringComparison.Ordinal))
                     .DistinctBy(diagnostic => (diagnostic.Code, diagnostic.Message)))
        {
            SelectionGaps.Add(new TraceDiagnosticViewModel(diagnostic));
        }

        GapsHeader = $"Gaps ({SelectionGaps.Count})";
        HasGaps = SelectionGaps.Count > 0;
        UpdateChain(node);
        UpdateReferences(node);
        UpdateLinkTargets(node);
        RefreshRequirementConfirmation(node);
        ReconfirmRequirementCommand.NotifyCanExecuteChanged();
        SyncSelectedTableRow(TraceIdentity.CreateKey(node.Id));
        _ = LoadDocumentAsync(node);
        OnPropertyChanged(nameof(SelectedNode));
        OpenSourceCommand.NotifyCanExecuteChanged();
        DeleteSelectedNodeCommand.NotifyCanExecuteChanged();
    }

    private void UpdateReferences(TraceNodeViewModel node)
    {
        References.Clear();
        void SelectTarget(string id)
        {
            if (_nodesById.TryGetValue(TraceIdentity.CreateKey(id), out var target))
            {
                SelectNode(target);
            }
        }

        foreach (var reference in _graph.GetIncomingReferences(node.Id))
        {
            References.Add(new TraceReferenceViewModel(reference, incoming: true, SelectTarget, RemoveReference));
        }

        foreach (var reference in _graph.GetOutgoingReferences(node.Id))
        {
            References.Add(new TraceReferenceViewModel(reference, incoming: false, SelectTarget, RemoveReference));
        }

        ReferencesHeader = $"References ({References.Count})";
        HasReferences = References.Count > 0;
    }

    /// <summary>Every other item becomes a candidate for a new body reference.</summary>
    private void UpdateLinkTargets(TraceNodeViewModel node)
    {
        LinkTargets.Clear();
        foreach (var candidate in _nodesById.Values
                     .Where(candidate => !TraceIdentity.IsSameId(candidate.Id, node.Id))
                     .OrderBy(candidate => candidate.Id, StringComparer.OrdinalIgnoreCase))
        {
            LinkTargets.Add(candidate);
        }

        SelectedLinkTarget = LinkTargets.FirstOrDefault();
        HasLinkTargets = LinkTargets.Count > 0;
    }

    partial void OnDocumentSourceTextChanged(string value) =>
        IsDocumentDirty = IsDocumentEditing && TraceMarkdownDraft.IsChanged(_documentOriginalText, value);

    partial void OnIsDocumentEditingChanged(bool value)
    {
        OnPropertyChanged(nameof(ShowSourceList));
        OnPropertyChanged(nameof(CanSaveDocument));
        SaveDocumentCommand.NotifyCanExecuteChanged();
        ReloadDocumentCommand.NotifyCanExecuteChanged();
    }

    partial void OnIsDocumentDirtyChanged(bool value)
    {
        OnPropertyChanged(nameof(CanSaveDocument));
        SaveDocumentCommand.NotifyCanExecuteChanged();
    }

    partial void OnHasDocumentChanged(bool value) =>
        OnPropertyChanged(nameof(CanEditDocument));

    private void ClearDocument()
    {
        DocumentLines.Clear();
        DocumentModuleRows.Clear();
        DocumentModuleSummary = "No objects in this document.";
        DocumentMarkdown = string.Empty;
        DocumentTitle = string.Empty;
        DocumentReadStatus = string.Empty;
        DocumentSourceText = string.Empty;
        DocumentEditStatus = string.Empty;
        DocumentBlockStatus = string.Empty;
        DocumentBlockStatusIsError = false;
        DocumentMode = DocumentViewMode.Rendered;
        IsDocumentEditing = false;
        IsDocumentDirty = false;
        _documentPath = string.Empty;
        _documentOriginalText = string.Empty;
        HasDocument = false;
    }

    [RelayCommand]
    private void SetDocumentMode(string? mode)
    {
        if (!Enum.TryParse<DocumentViewMode>(mode, ignoreCase: true, out var parsed))
        {
            parsed = DocumentViewMode.Rendered;
        }

        if (parsed == DocumentViewMode.Rich && !CanUseRichDocument)
        {
            ReportRichMessage("Rich editing needs the native WebView, which PolyPane ships on Windows and macOS.");
            return;
        }

        if (parsed != DocumentViewMode.Source && IsDocumentDirty)
        {
            DocumentEditStatus = "Save or discard the pending edits before leaving the source view.";
            return;
        }

        DocumentMode = parsed;
    }

    /// <summary>Shows a message from the Rich editor next to the document.</summary>
    public void ReportRichMessage(string message) => ReportBlockError(message);

    /// <summary>Switches to the source view and scrolls to the requested line.</summary>
    public void ShowDocumentSource(int line)
    {
        DocumentMode = DocumentViewMode.Source;
        DocumentFocusLine = line;
    }

    [RelayCommand]
    private void ToggleDocumentEdit()
    {
        if (!HasDocument)
        {
            return;
        }

        if (IsDocumentEditing)
        {
            CancelDocumentEdit();
            return;
        }

        DocumentMode = DocumentViewMode.Source;
        IsDocumentEditing = true;
        DocumentEditStatus = "Editing. Save writes this file and rescans the project.";
    }

    private void CancelDocumentEdit()
    {
        IsDocumentEditing = false;
        DocumentSourceText = _documentOriginalText;
        IsDocumentDirty = false;
        DocumentEditStatus = "Edit cancelled; the file was not changed.";
    }

    private bool CanReloadDocument() => IsDocumentEditing && _documentPath.Length > 0;

    [RelayCommand(CanExecute = nameof(CanReloadDocument))]
    private async Task ReloadDocumentAsync()
    {
        if (_selectedNode is null)
        {
            return;
        }

        await LoadDocumentAsync(_selectedNode);
        IsDocumentEditing = true;
        DocumentEditStatus = "Reloaded from disk.";
    }

    [RelayCommand(CanExecute = nameof(CanSaveDocument))]
    private async Task SaveDocumentAsync()
    {
        var path = _documentPath;
        if (path.Length == 0 || !IsWritableMarkdown(_scannedRoot, path))
        {
            DocumentEditStatus = "This document is outside the scanned project or is not a Markdown file.";
            _reportStatus(DocumentEditStatus);
            return;
        }

        try
        {
            var current = await ReadTextAsync(path);
            if (TraceMarkdownDraft.IsChanged(current.Text, _documentOriginalText))
            {
                DocumentEditStatus = "The file changed on disk since it was loaded; reload before saving.";
                _reportStatus(DocumentEditStatus);
                return;
            }

            if (!await WriteMarkdownAsync(
                    path,
                    TraceMarkdownDraft.ApplyNewline(DocumentSourceText, _documentNewline),
                    _documentHasBom,
                    current.Hash))
            {
                DocumentEditStatus = "The file changed on disk while saving; nothing was written.";
                _reportStatus(DocumentEditStatus);
                return;
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
                                             or InvalidOperationException)
        {
            DocumentEditStatus = $"Document could not be written: {exception.Message}";
            _reportStatus(DocumentEditStatus);
            return;
        }

        IsDocumentEditing = false;
        IsDocumentDirty = false;
        await ScanAsync(_scannedRoot);
        if (_selectedNode is not null)
        {
            await LoadDocumentAsync(_selectedNode);
        }

        DocumentEditStatus =
            $"Saved {Path.GetFileName(path)}. The baseline and impact analysis must be checked again.";
        _reportStatus(DocumentEditStatus);
        await TryAuditAsync(
            TraceAuditActions.DocumentSave,
            Path.GetFileName(path),
            $"{DocumentSourceText.Length} character(s)");
        await RefreshAuditAsync();
    }

    /// <summary>
    /// Saves one edited prose block by replacing exactly its source range. The
    /// guards keep the file as the single source of truth: the block must still
    /// match the source, the file fingerprint must be unchanged, and the draft
    /// must not be blank. Returns null on success, otherwise the inline message.
    /// </summary>
    public async Task<string?> SaveBlockAsync(MarkdownBlock block, string? text)
    {
        ArgumentNullException.ThrowIfNull(block);
        var path = _documentPath;
        if (path.Length == 0 || !IsWritableMarkdown(_scannedRoot, path))
        {
            return ReportBlockError("This document is outside the scanned project or is not a Markdown file.");
        }

        if (IsDocumentEditing && IsDocumentDirty)
        {
            return ReportBlockError("Save or discard the source editor draft before editing a block.");
        }

        string updated;
        try
        {
            var current = await ReadTextAsync(path);
            if (!string.Equals(
                    TraceMarkdownDraft.Fingerprint(current.Text),
                    _documentFingerprint,
                    StringComparison.Ordinal))
            {
                return ReportBlockError("The file changed on disk since it was loaded; reload before editing.");
            }

            updated = MarkdownBlockEditor.ReplaceBlock(DocumentMarkdown, block, text);
            if (!TraceMarkdownDraft.IsChanged(updated, _documentOriginalText))
            {
                DocumentBlockStatus = "No change to save.";
                DocumentBlockStatusIsError = false;
                _reportStatus(DocumentBlockStatus);
                return null;
            }

            if (!await WriteMarkdownAsync(
                    path,
                    TraceMarkdownDraft.ApplyNewline(updated, _documentNewline),
                    _documentHasBom,
                    current.Hash))
            {
                return ReportBlockError("The file changed on disk while saving; nothing was written.");
            }
        }
        catch (InvalidOperationException exception)
        {
            return ReportBlockError(exception.Message);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return ReportBlockError($"Document could not be written: {exception.Message}");
        }

        await ScanAsync(_scannedRoot);
        if (_selectedNode is not null)
        {
            await LoadDocumentAsync(_selectedNode);
        }

        DocumentBlockStatus = $"Saved {Path.GetFileName(path)} line {block.StartLine}.";
        DocumentBlockStatusIsError = false;
        _reportStatus(DocumentBlockStatus);
        await TryAuditAsync(
            TraceAuditActions.DocumentEdit,
            Path.GetFileName(path),
            $"line {block.StartLine} ({block.Kind})");
        await RefreshAuditAsync();
        return null;
    }

    /// <summary>Delete needs something to delete, so the button is only live with a selection.</summary>
    private bool CanDeleteSelectedNode() => _selectedNode is not null || _selectedDocumentRow is not null;

    /// <summary>
    /// Deletes the selected trace item by removing its <c>polypane</c> block from the
    /// Markdown file that declares it. The file stays the source of truth: the graph
    /// is rebuilt from disk afterwards, so items that linked to the deleted id now
    /// report a gap instead of pointing at a phantom.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanDeleteSelectedNode))]
    public Task DeleteSelectedNodeAsync() =>
        _selectedNode is not null
            ? DeleteNodeAsync(_selectedNode)
            : _selectedDocumentRow is { } row
                ? DeleteDocumentAsync(row.Id)
                : DeleteNodeAsync((TraceNodeViewModel?)null);

    private Task DeleteNodeAsync(string id) =>
        DeleteNodeAsync(_nodesById.TryGetValue(TraceIdentity.CreateKey(id), out var node) ? node : null);

    /// <summary>
    /// Deletes a managed document by removing its file. Items behave differently on purpose: their
    /// polypane block is removed and the file stays, because one file can hold several items; a
    /// document row has its own file, so "delete" can only mean the file.
    /// </summary>
    public async Task DeleteDocumentAsync(string id)
    {
        var document = _documents.FirstOrDefault(value => TraceIdentity.IsSameId(value.Id, id));
        if (document is null)
        {
            StatusText = $"{id} is no longer part of this project. Rescan to refresh the list.";
            _reportStatus(StatusText);
            return;
        }

        var path = document.Source.FilePath;
        if (!File.Exists(path) || !IsWritableMarkdown(_scannedRoot, path))
        {
            StatusText = $"{document.Id} has no Markdown file inside the scanned project.";
            _reportStatus(StatusText);
            return;
        }

        if (!await _confirm(
                "Delete document",
                $"Delete {document.Id} and remove {Path.GetFileName(path)} from disk? "
                + "The file is deleted, not just detached, and cannot be recovered.",
                "Delete document"))
        {
            return;
        }

        try
        {
            File.Delete(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            StatusText = $"Delete failed: {exception.Message}";
            _reportStatus(StatusText);
            return;
        }

        await ScanAsync(_scannedRoot);
        StatusText = $"Deleted {document.Id} ({Path.GetFileName(path)}).";
        _reportStatus(StatusText);
        await TryAuditAsync(TraceAuditActions.DocumentDelete, document.Id, Path.GetFileName(path));
        await RefreshAuditAsync();
    }

    private async Task DeleteNodeAsync(TraceNodeViewModel? selected)
    {
        if (selected is null)
        {
            StatusText = "Select a trace item to delete.";
            _reportStatus(StatusText);
            return;
        }

        var node = selected;
        var path = node.SourcePath;
        if (!IsWritableMarkdown(_scannedRoot, path))
        {
            StatusText = $"{node.Id} has no Markdown source inside the scanned project.";
            _reportStatus(StatusText);
            return;
        }

        if (!await _confirm(
                "Delete trace item",
                $"Remove {node.Id} from {Path.GetFileName(path)}? Links that point to it become gaps.",
                "Delete item"))
        {
            return;
        }

        try
        {
            var current = await ReadTextAsync(path);
            if (!await WriteMarkdownAsync(path, TraceNodeEditor.Remove(current.Text, node.Id), current.HasBom, current.Hash))
            {
                StatusText = "The file changed on disk; the item was not deleted. Rescan and try again.";
                _reportStatus(StatusText);
                return;
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
                                             or InvalidOperationException)
        {
            StatusText = $"Delete failed: {exception.Message}";
            _reportStatus(StatusText);
            return;
        }

        // The file no longer declares the item, so it must not come back as a
        // historical node while the scan rebuilds the graph from disk.
        _graph = _graph.WithoutNode(node.Id);
        await ScanAsync(_scannedRoot);
        StatusText = $"Deleted {node.Id} from {Path.GetFileName(path)}.";
        _reportStatus(StatusText);
        await TryAuditAsync(TraceAuditActions.TraceDelete, node.Id, Path.GetFileName(path));
        await RefreshAuditAsync();
    }

    /// <summary>
    /// Copies a picked image next to the open document (under assets/) and returns
    /// the path to insert in Markdown. Returns null when nothing was picked, so the
    /// caller can fall back to the plain placeholder.
    /// </summary>
    public async Task<string?> ImportBlockImageAsync()
    {
        var path = _documentPath;
        if (path.Length == 0 || !IsWritableMarkdown(_scannedRoot, path))
        {
            ReportBlockError("Open a document in the project before inserting an image.");
            return null;
        }

        var picked = await _pickImage(DocumentDirectory);
        if (string.IsNullOrWhiteSpace(picked) || !File.Exists(picked))
        {
            return null;
        }

        try
        {
            var assets = Path.Combine(DocumentDirectory, "assets");
            Directory.CreateDirectory(assets);
            var name = Path.GetFileName(picked);
            var stem = Path.GetFileNameWithoutExtension(name);
            var extension = Path.GetExtension(name);
            var target = Path.Combine(assets, name);
            var index = 1;
            while (File.Exists(target))
            {
                target = Path.Combine(assets, $"{stem}-{index++}{extension}");
            }

            File.Copy(picked, target);
            var relative = $"assets/{Path.GetFileName(target)}";
            DocumentBlockStatus = $"Copied {Path.GetFileName(target)} into the document folder.";
            DocumentBlockStatusIsError = false;
            _reportStatus(DocumentBlockStatus);
            return relative;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            ReportBlockError($"Image could not be copied: {exception.Message}");
            return null;
        }
    }

    private string ReportBlockError(string message)
    {
        DocumentBlockStatus = message;
        DocumentBlockStatusIsError = true;
        _reportStatus(message);
        return message;
    }

    /// <summary>
    /// Builds the module view of one file: its headings in document order plus the
    /// items and the controlled document declared in it. A pure projection of the
    /// scan, so the table can never disagree with the graph.
    /// </summary>
    private void FillDocumentModule(string markdown, string path, string selectedId)
    {
        DocumentModuleRows.Clear();
        var rows = new List<DocumentModuleRowViewModel>();
        foreach (var heading in MarkdownBlockEditor.ReadHeadings(markdown))
        {
            rows.Add(new DocumentModuleRowViewModel(
                DocumentModuleRowKind.Heading,
                $"H{heading.Level}",
                heading.Text,
                string.Empty,
                heading.Line,
                isSelected: false,
                NavigateModuleRow,
                SaveModuleTitleAsync));
        }

        foreach (var item in _tableSource.Where(row =>
                     string.Equals(row.Node.Source.FilePath, path, PathComparison)))
        {
            rows.Add(new DocumentModuleRowViewModel(
                DocumentModuleRowKind.Item,
                item.Id,
                item.Title,
                ModuleState(item.Status, item.Result),
                item.Node.Source.Line,
                string.Equals(
                    TraceIdentity.CreateKey(item.Id),
                    TraceIdentity.CreateKey(selectedId),
                    StringComparison.Ordinal),
                NavigateModuleRow,
                SaveModuleTitleAsync));
        }

        foreach (var document in _documents.Where(document =>
                     string.Equals(document.Source.FilePath, path, PathComparison)))
        {
            rows.Add(new DocumentModuleRowViewModel(
                DocumentModuleRowKind.Document,
                document.Id,
                document.DisplayTitle,
                ModuleState(document.VersionText, document.Status.ToString()),
                document.Source.Line,
                isSelected: false,
                NavigateModuleRow,
                SaveModuleTitleAsync));
        }

        foreach (var row in rows.OrderBy(row => row.Line).ThenBy(row => row.Kind))
        {
            DocumentModuleRows.Add(row);
        }

        DocumentModuleSummary = DocumentModuleRows.Count == 0
            ? "No headings, items or documents were found in this file."
            : $"{DocumentModuleRows.Count} object(s) · double-click an item or document title to rename it.";
    }

    private static string ModuleState(string first, string second) =>
        string.Join(" · ", new[] { first, second }.Where(part => !string.IsNullOrWhiteSpace(part)));

    /// <summary>A heading scrolls the rendered prose; item and document rows select.</summary>
    private void NavigateModuleRow(DocumentModuleRowViewModel row)
    {
        switch (row.Kind)
        {
            case DocumentModuleRowKind.Heading:
                DocumentMode = DocumentViewMode.Rendered;
                DocumentFocusLine = row.Line;
                break;
            case DocumentModuleRowKind.Item:
                if (_nodesById.TryGetValue(TraceIdentity.CreateKey(row.Label), out var node))
                {
                    SelectNode(node);
                }

                break;
            case DocumentModuleRowKind.Document:
                var document = _documents.FirstOrDefault(candidate =>
                    string.Equals(candidate.Id, row.Label, StringComparison.OrdinalIgnoreCase));
                if (document is not null)
                {
                    SelectDocument(document);
                }

                break;
        }
    }

    /// <summary>Only one module row edits at a time, so two drafts cannot race.</summary>
    public void BeginModuleTitleEdit(DocumentModuleRowViewModel row)
    {
        if (!row.CanEditTitle)
        {
            return;
        }

        foreach (var other in DocumentModuleRows)
        {
            if (!ReferenceEquals(other, row))
            {
                other.CancelEdit();
            }
        }

        row.BeginEdit();
    }

    /// <summary>
    /// Renames one declared object. Items and documents go through their own block
    /// editors, so only the matched fence is rewritten and the prose stays intact.
    /// </summary>
    private async Task<string?> SaveModuleTitleAsync(DocumentModuleRowViewModel row, string? title)
    {
        var path = _documentPath;
        if (path.Length == 0 || !IsWritableMarkdown(_scannedRoot, path))
        {
            return ReportBlockError("This document is outside the scanned project or is not a Markdown file.");
        }

        if (IsDocumentEditing && IsDocumentDirty)
        {
            return ReportBlockError("Save or discard the source editor draft before renaming an object.");
        }

        var text = title?.Trim() ?? string.Empty;
        if (text.Length == 0)
        {
            return ReportBlockError("A title cannot be empty.");
        }

        if (string.Equals(row.Title, text, StringComparison.Ordinal))
        {
            DocumentBlockStatus = "No change to save.";
            DocumentBlockStatusIsError = false;
            return null;
        }

        try
        {
            var current = await ReadTextAsync(path);
            if (!string.Equals(
                    TraceMarkdownDraft.Fingerprint(current.Text),
                    _documentFingerprint,
                    StringComparison.Ordinal))
            {
                return ReportBlockError("The file changed on disk since it was loaded; reload before editing.");
            }

            var updated = row.Kind == DocumentModuleRowKind.Document
                ? SupDocumentEditor.SetFields(
                    current.Text,
                    row.Label,
                    new Dictionary<string, string?> { ["title"] = text })
                : TraceNodeEditor.SetTitle(current.Text, row.Label, text);
            if (string.Equals(updated, current.Text, StringComparison.Ordinal))
            {
                DocumentBlockStatus = "No change to save.";
                DocumentBlockStatusIsError = false;
                return null;
            }

            if (!await WriteMarkdownAsync(path, updated, current.HasBom, current.Hash))
            {
                return ReportBlockError("The file changed on disk while saving; nothing was written.");
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
                                             or InvalidOperationException or ArgumentException)
        {
            return ReportBlockError(exception.Message);
        }

        await ScanAsync(_scannedRoot);
        if (_selectedNode is not null)
        {
            await LoadDocumentAsync(_selectedNode);
        }

        DocumentBlockStatus = $"Renamed {row.Label}.";
        DocumentBlockStatusIsError = false;
        _reportStatus(DocumentBlockStatus);
        await TryAuditAsync(
            TraceAuditActions.DocumentEdit,
            Path.GetFileName(path),
            $"{row.Label} · title");
        await RefreshAuditAsync();
        return null;
    }

    /// <summary>A direct edit may only touch Markdown inside the scanned project.</summary>
    private static bool IsWritableMarkdown(string root, string path)
    {
        if (root.Length == 0 ||
            !string.Equals(Path.GetExtension(path), ".md", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var relative = Path.GetRelativePath(Path.GetFullPath(root), Path.GetFullPath(path));
        return relative != ".." &&
               !relative.StartsWith($"..{Path.DirectorySeparatorChar}", StringComparison.Ordinal) &&
               !Path.IsPathRooted(relative);
    }

    /// <summary>
    /// Writes through a temporary file so a half-written document never appears on disk. When
    /// <paramref name="expectedHash"/> is given, the file must still match the bytes that were read:
    /// an outside edit stops the write instead of being silently overwritten.
    /// </summary>
    private static async Task<bool> WriteMarkdownAsync(
        string path,
        string text,
        bool hasBom,
        string? expectedHash = null)
    {
        var directory = Path.GetDirectoryName(path)
                        ?? throw new InvalidOperationException("The document has no parent directory.");
        if (!TraceWriteGuard.StillMatches(path, expectedHash ?? string.Empty))
        {
            return false;
        }

        var temporary = Path.Combine(directory, $".{Path.GetFileName(path)}.{Guid.NewGuid():N}.tmp");
        try
        {
            await File.WriteAllTextAsync(temporary, text, new System.Text.UTF8Encoding(hasBom));
            File.Move(temporary, path, overwrite: true);
            return true;
        }
        finally
        {
            try
            {
                if (File.Exists(temporary))
                {
                    File.Delete(temporary);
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

    private async Task LoadDocumentAsync(TraceNodeViewModel node)
    {
        var cancellation = new CancellationTokenSource();
        var previous = Interlocked.Exchange(ref _documentCancellation, cancellation);
        if (previous is not null)
        {
            try
            {
                previous.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }

            previous.Dispose();
        }

        try
        {
            var original = await ReadTextAsync(node.SourcePath);
            cancellation.Token.ThrowIfCancellationRequested();

            var normalized = TraceMarkdownDraft.Normalize(original.Text);
            var lines = TraceMarkdownDraft.SplitLines(normalized);
            var discarded = IsDocumentDirty &&
                            _documentPath.Length > 0 &&
                            !string.Equals(_documentPath, node.SourcePath, PathComparison);

            var byLine = _graph.InlineReferences
                .Where(reference => string.Equals(reference.Source.FilePath, node.SourcePath, PathComparison))
                .GroupBy(reference => reference.Source.Line)
                .ToDictionary(group => group.Key, group => (IReadOnlyList<TraceInlineReference>)[.. group]);

            var rows = new List<DocumentLineViewModel>(lines.Count);
            for (var index = 0; index < lines.Count; index++)
            {
                var number = index + 1;
                rows.Add(DocumentLineViewModel.Create(
                    number,
                    lines[index],
                    byLine.TryGetValue(number, out var references) ? references : [],
                    number == node.Node.Source.Line,
                    SelectReferenceTarget));
            }

            DocumentLines.Clear();
            foreach (var row in rows)
            {
                DocumentLines.Add(row);
            }

            _documentPath = node.SourcePath;
            _documentOriginalText = normalized;
            _documentFingerprint = TraceMarkdownDraft.Fingerprint(original.Text);
            _documentNewline = TraceMarkdownDraft.NewlineOf(original.Text);
            _documentHasBom = original.HasBom;
            DocumentSourceText = normalized;
            IsDocumentDirty = false;
            DocumentTitle = $"{Path.GetFileName(node.SourcePath)} · {rows.Count} lines";
            DocumentMarkdown = normalized;
            DocumentReadStatus = string.Empty;
            DocumentBlockStatus = string.Empty;
            DocumentBlockStatusIsError = false;
            FillDocumentModule(normalized, node.SourcePath, node.Id);
            DocumentEditStatus = discarded
                ? "Unsaved edits to the previous document were discarded."
                : string.Empty;
            HasDocument = true;
            DocumentFocusLine = node.Node.Source.Line;
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            ClearDocument();
            DocumentReadStatus = $"Document could not be read: {exception.Message}";
        }
        finally
        {
            if (ReferenceEquals(_documentCancellation, cancellation))
            {
                _documentCancellation = null;
            }

            cancellation.Dispose();
        }
    }

    public void SelectReferenceTarget(string id)
    {
        if (_nodesById.TryGetValue(TraceIdentity.CreateKey(id), out var target))
        {
            SelectNode(target);
        }
        else
        {
            _reportStatus($"'{id}' is referenced but does not exist.");
        }
    }

    private void FillLinks(ObservableCollection<TraceLinkViewModel> target, IReadOnlyList<TracePath> paths, bool upstream)
    {
        target.Clear();
        foreach (var path in paths)
        {
            var node = upstream ? path.Start : path.End;
            if (_nodesById.TryGetValue(TraceIdentity.CreateKey(node.Id), out var viewModel))
            {
                target.Add(new TraceLinkViewModel(path, viewModel, SelectNode, DecideLink));
            }
        }
    }

    private async Task SaveSnapshotAsync(TraceGraph graph, string revision, CancellationToken cancellationToken)
    {
        if (graph.IsEmpty || string.IsNullOrEmpty(revision) || string.Equals(revision, _lastSavedRevision, StringComparison.Ordinal))
        {
            return;
        }

        try
        {
            var store = new TraceSnapshotStore(_scannedRoot);
            await store.SaveAsync(TraceSnapshot.Capture(graph, revision, DateTimeOffset.UtcNow), cancellationToken);
            _lastSavedRevision = revision;
            RevisionText = $"Revision {TraceNodeViewModel.ShortRevision(revision)} · snapshot saved";
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            RevisionText = "Snapshot could not be saved.";
            _reportStatus($"Trace snapshot could not be saved: {exception.Message}");
        }
    }

    private static bool IsGap(TraceDiagnosticCode code) => TraceGapCodes.IsGap(code);

    private static StringComparison PathComparison => OperatingSystem.IsWindows()
        ? StringComparison.OrdinalIgnoreCase
        : StringComparison.Ordinal;
}

public sealed partial class ProcessGroupViewModel : ObservableObject
{
    public ProcessGroupViewModel(
        string name,
        IReadOnlyList<TraceNodeViewModel> nodes,
        bool isExpanded,
        IReadOnlyList<TraceDocumentRowViewModel>? documents = null)
    {
        Name = name;
        Nodes = [.. nodes];
        Documents = documents is null ? [] : [.. documents];
        GapCount = nodes.Sum(node => node.GapCount);
        _isExpanded = isExpanded;
        ToggleCommand = new RelayCommand(() => IsExpanded = !IsExpanded);
    }

    public string Name { get; }
    public IReadOnlyList<TraceNodeViewModel> Nodes { get; }

    /// <summary>Documents filed under this module; set after the group exists, so it is replaceable.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Header))]
    private IReadOnlyList<TraceDocumentRowViewModel> _documents = [];

    public int GapCount { get; }
    public bool HasGaps => GapCount > 0;

    private int Count => Nodes.Count + Documents.Count;

    public string Header => HasGaps ? $"{Name}  ({Count}) · {GapCount} gap(s)" : $"{Name}  ({Count})";

    /// <summary>Groups start collapsed so ten modules fit on one screen; the selection opens its own.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Chevron))]
    private bool _isExpanded;

    public string Chevron => IsExpanded ? "\u25be" : "\u25b8";

    public IRelayCommand ToggleCommand { get; }
}

public sealed partial class TraceNodeViewModel : ObservableObject
{
    private readonly Action<TraceNodeViewModel> _select;
    private bool _isSelected;

    public TraceNodeViewModel(TraceNode node, Action<TraceNodeViewModel> select, int gapCount, TraceRowMenu? menu = null)
    {
        Node = node;
        _select = select;
        GapCount = gapCount;
        Menu = menu;
        SelectCommand = new RelayCommand(() => _select(this));
    }

    /// <summary>Replaced when the Git status changes, because the enable states depend on it.</summary>
    [ObservableProperty]
    private TraceRowMenu? _menu;

    public TraceNode Node { get; }
    public string Id => Node.Id;
    public string Title => Node.Title;
    public string KindText => FormatKind(Node.Kind);
    public string ProcessText => Node.ProcessSummary;
    public string SourceText => Node.Source.DisplayName;
    public string RevisionText => ShortRevision(Node.Revision);
    public int GapCount { get; }
    public bool HasGaps => GapCount > 0;
    public string GapBadge => GapCount == 0 ? string.Empty : $"{GapCount} gap(s)";

    /// <summary>
    /// Last item of its process group. The Processes tree draws a rail down the group and stops it
    /// at this row's midpoint, the way a file tree ends its last branch.
    /// </summary>
    [ObservableProperty]
    private bool _isLastInGroup;
    public string SourcePath => Node.Source.FilePath;
    public IRelayCommand SelectCommand { get; }

    public bool IsSelected
    {
        get => _isSelected;
        set => SetProperty(ref _isSelected, value);
    }

    internal static string ShortRevision(string revision)
    {
        var separator = revision.LastIndexOf(':');
        var value = separator >= 0 ? revision[(separator + 1)..] : revision;
        return value.Length > 10 ? value[..10] : value;
    }

    internal static string FormatKind(TraceNodeKind kind)
    {
        var name = kind.ToString();
        var builder = new System.Text.StringBuilder(name.Length + 4);
        for (var index = 0; index < name.Length; index++)
        {
            var character = name[index];
            if (index > 0 && char.IsUpper(character) && !char.IsUpper(name[index - 1]))
            {
                builder.Append(' ');
            }

            builder.Append(character);
        }

        return builder.ToString();
    }
}

/// <summary>One managed polypane-doc document in the Processes tree.</summary>
public sealed partial class TraceDocumentRowViewModel : ObservableObject
{
    private readonly Action<TraceDocumentRowViewModel> _select;
    private bool _isSelected;

    public TraceDocumentRowViewModel(SupDocument document, Action<TraceDocumentRowViewModel> select, TraceRowMenu? menu = null)
    {
        Id = document.Id;
        Title = document.Title;
        Subtitle = document.VersionText.Length == 0
            ? "Document"
            : $"Document · {document.VersionText}";
        SourcePath = document.Source.FilePath;
        Menu = menu;
        _select = select;
        SelectCommand = new RelayCommand(() => _select(this));
    }

    /// <summary>Replaced when the Git status changes, because the enable states depend on it.</summary>
    [ObservableProperty]
    private TraceRowMenu? _menu;

    public string Id { get; }
    public string Title { get; }
    public string Subtitle { get; }
    public string SourcePath { get; }
    public IRelayCommand SelectCommand { get; }

    /// <summary>Same rail rule as items: the group's vertical line stops at the last row of the group.</summary>
    [ObservableProperty]
    private bool _isLastInGroup;

    public bool IsSelected
    {
        get => _isSelected;
        set => SetProperty(ref _isSelected, value);
    }
}

/// <summary>
/// What a right click on a row offers. Row-level actions only: the toolbar and the panels already own
/// project-wide commands, and duplicating those here would mean two entry points to maintain.
/// </summary>
public sealed class TraceRowMenu
{
    public TraceRowMenu(
        string id,
        string path,
        Func<string, Task> open,
        Func<string, Task>? delete,
        Func<Task>? rescan,
        Func<string, Task>? copy,
        GitRowMenu? git = null)
    {
        OpenCommand = new AsyncRelayCommand(() => open(path));
        DeleteCommand = delete is null ? null : new AsyncRelayCommand(() => delete(id));
        RescanCommand = rescan is null ? null : new AsyncRelayCommand(rescan);
        CopyIdCommand = new AsyncRelayCommand(() => copy?.Invoke(id) ?? Task.CompletedTask);
        CopyPathCommand = new AsyncRelayCommand(() => copy?.Invoke(path) ?? Task.CompletedTask);
        Git = git;
    }

    public IAsyncRelayCommand OpenCommand { get; }
    public IAsyncRelayCommand? DeleteCommand { get; }
    public IAsyncRelayCommand? RescanCommand { get; }
    public IAsyncRelayCommand CopyIdCommand { get; }
    public IAsyncRelayCommand CopyPathCommand { get; }

    /// <summary>Null when no repository is open, which hides the Git block instead of disabling it.</summary>
    public GitRowMenu? Git { get; }

    public bool HasGit => Git is not null;

    /// <summary>Bound to IsVisible so a row without a delete action does not show a dead entry.</summary>
    public bool CanDelete => DeleteCommand is not null;
}

/// <summary>
/// The Git entries of one row. Same actions as the Files pane, so a person who learned one menu knows
/// the other; the only difference is that a row always means exactly one path.
/// </summary>
public sealed class GitRowMenu
{
    public GitRowMenu(string path, GitSession session)
    {
        var state = session.Status?.Find(path);
        CommitCommand = new AsyncRelayCommand(() => session.CommitAsync([path]));
        CompareCommand = new AsyncRelayCommand(() => session.CompareWithHeadAsync(path));
        DiscardCommand = new AsyncRelayCommand(() => session.DiscardAsync([path]));
        RemoveCommand = new AsyncRelayCommand(() => session.RemoveFromIndexAsync(path));
        HistoryCommand = new AsyncRelayCommand(() => session.ShowHistoryAsync(path));

        // Discard only makes sense for a tracked file with uncommitted work; everything else is left
        // enabled and explains itself, because a disabled entry with no reason is worse than a message.
        CanDiscard = state is { IsTracked: true };
        StateText = state?.Describe ?? "Committed";
    }

    public IAsyncRelayCommand CommitCommand { get; }
    public IAsyncRelayCommand CompareCommand { get; }
    public IAsyncRelayCommand DiscardCommand { get; }
    public IAsyncRelayCommand RemoveCommand { get; }
    public IAsyncRelayCommand HistoryCommand { get; }

    public bool CanDiscard { get; }

    /// <summary>Shown as the header of the Git block: Modified, Added, Untracked, Committed.</summary>
    public string StateText { get; }
}

/// <summary>One row of the module-style item table, projected from a <see cref="TraceTableRow"/>.</summary>
public sealed partial class TraceTableRowViewModel : ObservableObject
{
    private bool _isSelected;

    public TraceTableRowViewModel(TraceTableRow row, Action<TraceTableRowViewModel> select)
    {
        Row = row;
        Key = row.Key;
        SelectCommand = new RelayCommand(() => select(this));
    }

    public TraceTableRow Row { get; private set; }

    /// <summary>Normalized identity used to reuse this row across table refreshes.</summary>
    public string Key { get; private set; }

    public string Id => Row.Id;
    public string KindText => TraceNodeViewModel.FormatKind(Row.Node.Kind);
    public string Title => Row.Title;
    public string ProcessText => Row.Processes;
    public string OwnerText => Display(Row.Owner);
    public string StatusText => Display(Row.Status);
    public string ResultText => Display(Row.Result);
    public string VerificationText => Display(Row.Verification);
    public bool HasGaps => Row.GapCount > 0;
    public string GapBadge => Row.GapCount == 0 ? string.Empty : $"⚠ {Row.GapCount}";
    public IRelayCommand SelectCommand { get; }

    public bool IsSelected
    {
        get => _isSelected;
        set => SetProperty(ref _isSelected, value);
    }

    /// <summary>Refreshes the projected row after a rescan without replacing this instance.</summary>
    public void Update(TraceTableRow row)
    {
        if (ReferenceEquals(Row, row))
        {
            return;
        }

        Row = row;
        Key = row.Key;
        OnPropertyChanged(nameof(Row));
        OnPropertyChanged(nameof(Key));
        OnPropertyChanged(nameof(Id));
        OnPropertyChanged(nameof(KindText));
        OnPropertyChanged(nameof(Title));
        OnPropertyChanged(nameof(ProcessText));
        OnPropertyChanged(nameof(OwnerText));
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(ResultText));
        OnPropertyChanged(nameof(VerificationText));
        OnPropertyChanged(nameof(HasGaps));
        OnPropertyChanged(nameof(GapBadge));
    }

    private static string Display(string value) => value.Length == 0 ? "—" : value;
}

public sealed record TraceTableKindOption(TraceNodeKind? Kind, string Label)
{
    public override string ToString() => Label;
}

/// <summary>One difference row of the FEISHU card.</summary>
public sealed class TraceFeishuDiffRowViewModel
{
    public TraceFeishuDiffRowViewModel(
        FeishuReconciliationEntry entry,
        string differenceText,
        bool canLocate,
        Action<string> locate)
    {
        ItemId = entry.ItemId;
        TableText = entry.TableId;
        DifferenceText = differenceText;
        Detail = entry.Detail;
        CanLocate = canLocate;
        ToolTip = $"{ItemId} · {TableText} · {differenceText} · {Detail}";
        LocateCommand = new RelayCommand(() => locate(ItemId));
    }

    public string ItemId { get; }

    public string TableText { get; }

    public string DifferenceText { get; }

    public string Detail { get; }

    public bool CanLocate { get; }

    public string ToolTip { get; }

    public IRelayCommand LocateCommand { get; }
}

/// <summary>One difference row of the GITLAB card.</summary>
public sealed class TraceGitLabDiffRowViewModel
{
    public TraceGitLabDiffRowViewModel(
        GitLabReconciliationEntry entry,
        string differenceText,
        bool canLocate,
        Action<string> locate)
    {
        ItemId = entry.ItemId;
        DifferenceText = differenceText;
        Detail = entry.Detail;
        CanLocate = canLocate;
        ToolTip = $"{ItemId} · {differenceText} · {Detail}";
        LocateCommand = new RelayCommand(() => locate(ItemId));
    }

    public string ItemId { get; }

    public string DifferenceText { get; }

    public string Detail { get; }

    public bool CanLocate { get; }

    public string ToolTip { get; }

    public IRelayCommand LocateCommand { get; }
}

/// <summary>One entry of the organization template picker.</summary>
public sealed record OrganizationTemplateOption(string Id, string Name)
{
    public override string ToString() => Name;
}

/// <summary>One expected document of the selected organization template.</summary>
public sealed class TemplateDocumentRowViewModel
{
    public TemplateDocumentRowViewModel(TemplateDocumentStatus status)
    {
        Title = status.Document.Title;
        FileName = status.Document.FileName;
        Process = status.Document.Process;
        StateText = status.Present ? "present" : "missing";
        ToolTip = $"{status.Document.Process} · {status.Document.FileName}";
    }

    public string Title { get; }

    public string FileName { get; }

    public string Process { get; }

    public string StateText { get; }

    public string ToolTip { get; }
}

/// <summary>One action row of the AUDIT card; the counts come from the team server.</summary>
public sealed class TraceAuditBucketRowViewModel
{
    public TraceAuditBucketRowViewModel(AuditBucket bucket)
    {
        Label = bucket.Key;
        CountText = bucket.Count.ToString();
        LastText = bucket.LastAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm");
    }

    public string Label { get; }

    public string CountText { get; }

    public string LastText { get; }
}

/// <summary>One approval row of the APPROVALS section in the TEAM card.</summary>
public sealed class TraceApprovalRowViewModel
{
    public TraceApprovalRowViewModel(
        ApprovalRequest request,
        bool canDecide,
        bool canWithdraw,
        Func<string, bool, Task> decide,
        Func<string, Task> withdraw)
    {
        Id = request.Id;
        Title = $"{ApprovalKinds.Describe(request.Kind)} · {request.ProjectId}";
        StateText = request.State.ToString();
        Detail = Describe(request);
        CanDecide = canDecide;
        CanWithdraw = canWithdraw;
        ApproveCommand = new AsyncRelayCommand(() => decide(Id, true));
        RejectCommand = new AsyncRelayCommand(() => decide(Id, false));
        WithdrawCommand = new AsyncRelayCommand(() => withdraw(Id));
    }

    public string Id { get; }

    public string Title { get; }

    public string StateText { get; }

    public string Detail { get; }

    public bool CanDecide { get; }

    public bool CanWithdraw { get; }

    public IAsyncRelayCommand ApproveCommand { get; }

    public IAsyncRelayCommand RejectCommand { get; }

    public IAsyncRelayCommand WithdrawCommand { get; }

    private static string Describe(ApprovalRequest request)
    {
        var parts = new List<string> { request.Id };
        if (request.Revision.Length > 0)
        {
            parts.Add($"rev {TraceNodeViewModel.ShortRevision(request.Revision)}");
        }

        if (request.Detail.Length > 0)
        {
            parts.Add(request.Detail);
        }

        parts.Add($"by {request.SubmittedBy}");
        if (request.DecidedBy.Length > 0)
        {
            parts.Add($"decided by {request.DecidedBy}");
        }

        if (request.Note.Length > 0)
        {
            parts.Add(request.Note);
        }

        return string.Join(" · ", parts);
    }
}

/// <summary>One cloud document row of the FEISHU card.</summary>
public sealed class TraceFeishuDocRowViewModel
{
    public TraceFeishuDocRowViewModel(
        FeishuDocumentBinding binding,
        FeishuDocumentSnapshot? snapshot,
        Action<TraceFeishuDocRowViewModel> show)
    {
        var title = snapshot?.Title is { Length: > 0 } remote ? remote : binding.Title ?? binding.Token;
        if (snapshot is not null &&
            !string.IsNullOrWhiteSpace(binding.Title) &&
            !string.Equals(binding.Title, snapshot.Title, StringComparison.Ordinal))
        {
            title = $"{snapshot.Title} (was {binding.Title})";
        }

        Title = title;
        IsRead = snapshot is not null;
        BlockCount = snapshot?.BlockCount ?? 0;
        FetchedAt = snapshot?.FetchedAt ?? DateTimeOffset.MinValue;
        Preview = snapshot?.PreviewText ?? string.Empty;
        HasPreview = Preview.Length > 0;
        MetaText = snapshot is null
            ? "not read"
            : $"{snapshot.BlockCount} block(s) · rev {snapshot.ShortRevision}";
        ToolTip = snapshot is null
            ? $"{binding.Token} · not read yet"
            : $"{snapshot.Title} · {snapshot.BlockCount} block(s) · revision {snapshot.RevisionId}";
        ShowCommand = new RelayCommand(() => show(this));
    }

    public string Title { get; }

    public string MetaText { get; }

    public bool IsRead { get; }

    public int BlockCount { get; }

    public DateTimeOffset FetchedAt { get; }

    public string Preview { get; }

    public bool HasPreview { get; }

    public string ToolTip { get; }

    public IRelayCommand ShowCommand { get; }
}

/// <summary>One requirement row of the COVERAGE card.</summary>
public sealed class TraceCoverageRowViewModel
{
    public TraceCoverageRowViewModel(
        TraceCoverageEntry entry,
        Action<TraceCoverageRowViewModel> locate,
        TraceVerificationLedger? ledger = null)
    {
        RequirementId = entry.RequirementId;
        State = entry.State;
        StateText = TraceCoverageExport.StateLabel(entry.State);
        TestsText = entry.TestIds.Count == 0 ? "no verification test" : string.Join(", ", entry.TestIds);
        var observed = new List<TraceTestOutcome>();
        var runIds = new List<string>();
        var anomaly = false;
        if (ledger is not null)
        {
            foreach (var testId in entry.TestIds)
            {
                var run = ledger.Latest(testId);
                if (run is null)
                {
                    continue;
                }

                observed.Add(run.Result switch
                {
                    TraceVerificationResult.Pass => TraceTestOutcome.Pass,
                    TraceVerificationResult.Fail => TraceTestOutcome.Fail,
                    TraceVerificationResult.Blocked => TraceTestOutcome.Blocked,
                    _ => TraceTestOutcome.NotRun
                });
                runIds.Add($"{testId}={run.Result} ({run.RunId})");
                anomaly |= ledger.HasAnomaly(run.RunId);
            }
        }

        ObservedText = observed.Count == 0
            ? "Latest observed: not observed"
            : $"Latest observed: {TraceCoverageExport.StateLabel(TraceTestCoverage.StateOf(observed))}" +
              (anomaly ? " · anomaly" : string.Empty);
        ObservedDetail = runIds.Count == 0 ? string.Empty : string.Join("; ", runIds);
        ToolTip = $"{RequirementId} · declared {StateText} · {ObservedText} · {TestsText}";
        LocateCommand = new RelayCommand(() => locate(this));
    }

    public string RequirementId { get; }

    public TraceCoverageState State { get; }

    public string StateText { get; }

    public string TestsText { get; }

    public string ObservedText { get; }

    public string ObservedDetail { get; }

    public string ToolTip { get; }

    public IRelayCommand LocateCommand { get; }
}

/// <summary>One test row comparing the declared result with the latest observed run.</summary>
public sealed class TraceObservedRowViewModel
{
    public TraceObservedRowViewModel(TraceObservedComparisonRow row)
    {
        TestId = row.TestId;
        Declared = row.Declared;
        LatestObserved = row.LatestObserved;
        RunId = row.RunId;
        ExecutedAt = row.ExecutedAt;
        Anomaly = row.Anomaly;
        IsAnomaly = row.IsAnomaly;
        UnknownTest = row.UnknownTest;
        Detail = $"{TestId} · declared {Declared} · observed {LatestObserved} · {RunId} · {ExecutedAt}";
    }

    public string TestId { get; }

    public string Declared { get; }

    public string LatestObserved { get; }

    public string RunId { get; }

    public string ExecutedAt { get; }

    public string Anomaly { get; }

    public bool IsAnomaly { get; }

    public bool UnknownTest { get; }

    public string Detail { get; }
}

/// <summary>One member of the requirement chain shown in the CHAIN card.</summary>
public sealed class TraceChainRowViewModel
{
    public TraceChainRowViewModel(TraceChainNode member, Action<string> locate)
    {
        Id = member.Id;
        StageText = TraceChain.StageName(member.Stage);
        KindText = TraceNodeViewModel.FormatKind(member.Kind);
        RelationText = member.ReachedBy?.ToDisplayName() ?? string.Empty;
        ToolTip = $"{Id} · {KindText} · {RelationText}";
        LocateCommand = new RelayCommand(() => locate(Id));
    }

    public string Id { get; }

    public string StageText { get; }

    public string KindText { get; }

    public string RelationText { get; }

    public string ToolTip { get; }

    public IRelayCommand LocateCommand { get; }
}

/// <summary>One gap already reported for a chain member.</summary>
public sealed class TraceChainBreakRowViewModel
{
    public TraceChainBreakRowViewModel(TraceChainBreak chainBreak, Action<string> locate)
    {
        ItemId = chainBreak.ItemId;
        CodeText = CodeLabel(chainBreak.Code);
        Message = chainBreak.Summary;
        ToolTip = $"{ItemId} · {Message}";
        LocateCommand = new RelayCommand(() => locate(ItemId));
    }

    public string ItemId { get; }

    public string CodeText { get; }

    public string Message { get; }

    public string ToolTip { get; }

    public IRelayCommand LocateCommand { get; }

    private static string CodeLabel(TraceDiagnosticCode code) => code switch
    {
        TraceDiagnosticCode.MissingAllocation => "missing allocation",
        TraceDiagnosticCode.MissingImplementation => "missing implementation",
        TraceDiagnosticCode.MissingVerification => "missing verification",
        TraceDiagnosticCode.IsolatedNode => "isolated item",
        _ => code.ToString()
    };
}

public sealed class TraceLinkViewModel
{
    public TraceLinkViewModel(
        TracePath path,
        TraceNodeViewModel target,
        Action<TraceNodeViewModel> select,
        Action<TraceLinkViewModel, TraceLinkDecisionKind>? decide = null)
    {
        Path = path;
        Target = target;
        SelectCommand = new RelayCommand(() => select(target));
        var relation = path.Relations[^1];
        LinkText = relation.Kind.ToDisplayName();
        StatusText = relation.Status switch
        {
            TraceLinkStatus.Suspect => "suspect",
            TraceLinkStatus.Retracted => "retracted",
            _ => string.Empty
        };
        IsSuspect = relation.Status == TraceLinkStatus.Suspect;
        IsRetracted = relation.Status == TraceLinkStatus.Retracted;
        PathText = path.Describe();
        if (decide is not null)
        {
            AcceptCommand = new RelayCommand(() => decide(this, TraceLinkDecisionKind.Accepted));
            RetractCommand = new RelayCommand(() => decide(this, TraceLinkDecisionKind.Retracted));
        }
    }

    public TracePath Path { get; }
    public TraceNodeViewModel Target { get; }
    public string LinkText { get; }
    public string TargetId => Target.Id;
    public string TargetTitle => Target.Title;
    public string StatusText { get; }
    public bool IsSuspect { get; }
    public bool IsRetracted { get; }
    public bool NeedsDecision => IsSuspect || IsRetracted;
    public string PathText { get; }
    public IRelayCommand SelectCommand { get; }
    public IRelayCommand? AcceptCommand { get; }
    public IRelayCommand? RetractCommand { get; }
}

public sealed class TraceDiagnosticViewModel
{
    public TraceDiagnosticViewModel(TraceDiagnostic diagnostic, Action<TraceDiagnosticViewModel>? select = null)
    {
        NodeId = diagnostic.NodeId;
        Severity = diagnostic.Severity;
        Message = diagnostic.Message;
        Location = diagnostic.Source?.DisplayName ?? string.Empty;
        SeverityText = diagnostic.Severity switch
        {
            TraceDiagnosticSeverity.Error => "Error",
            TraceDiagnosticSeverity.Warning => "Warning",
            _ => "Info"
        };
        IsError = diagnostic.Severity == TraceDiagnosticSeverity.Error;
        SelectCommand = new RelayCommand(() => select?.Invoke(this));
    }

    public string? NodeId { get; }
    public TraceDiagnosticSeverity Severity { get; }
    public string Message { get; }
    public string Location { get; }
    public string SeverityText { get; }
    public bool IsError { get; }
    public IRelayCommand SelectCommand { get; }
    public string Display => Location.Length == 0 ? Message : $"{Message}  ({Location})";
}

public sealed class ProcessAssessmentViewModel
{
    public ProcessAssessmentViewModel(TraceProcessAssessment assessment)
    {
        Process = assessment.Process;
        StatusText = assessment.Status switch
        {
            TraceAssessmentStatus.Ready => "Ready",
            TraceAssessmentStatus.InProgress => "In progress",
            TraceAssessmentStatus.Blocked => "Blocked",
            _ => "Not started"
        };
        IsReady = assessment.Status == TraceAssessmentStatus.Ready;
        IsBlocked = assessment.Status == TraceAssessmentStatus.Blocked;
        Detail = Describe(assessment);
        Reason = assessment.Reason;
    }

    public string Process { get; }
    public string StatusText { get; }
    public string Detail { get; }
    public string Reason { get; }
    public bool IsReady { get; }
    public bool IsBlocked { get; }

    private static string Describe(TraceProcessAssessment assessment)
    {
        var parts = new List<string> { $"{assessment.NodeCount} item(s)" };
        if (assessment.GapCount > 0)
        {
            parts.Add($"{assessment.GapCount} gap(s)");
        }

        if (assessment.SuspectCount > 0)
        {
            parts.Add($"{assessment.SuspectCount} suspect");
        }

        if (assessment.ErrorCount > 0)
        {
            parts.Add($"{assessment.ErrorCount} error(s)");
        }

        return string.Join(" · ", parts);
    }
}

public sealed class TraceImpactItemViewModel
{
    public TraceImpactItemViewModel(
        string id,
        string label,
        string detail,
        string pathText,
        bool suspect,
        Action? select)
    {
        Id = id;
        Label = label;
        Detail = detail;
        PathText = pathText;
        IsSuspect = suspect;
        SelectCommand = new RelayCommand(() => select?.Invoke());
    }

    public string Id { get; }
    public string Label { get; }
    public string Detail { get; }
    public string PathText { get; }
    public bool IsSuspect { get; }
    public string SuspectBadge => IsSuspect ? "suspect" : string.Empty;
    public IRelayCommand SelectCommand { get; }
}

public sealed class TraceBaselineOptionViewModel
{
    public TraceBaselineOptionViewModel(TraceBaseline baseline)
        : this(baseline.BaselineId, baseline.FrozenAt)
    {
    }

    public TraceBaselineOptionViewModel(TraceBaselineHeader header)
        : this(header.BaselineId, header.FrozenAt)
    {
    }

    private TraceBaselineOptionViewModel(string id, DateTimeOffset frozenAt)
    {
        Id = id;
        Label = $"{id} · {frozenAt.ToLocalTime():yyyy-MM-dd HH:mm}";
    }

    public string Id { get; }

    public string Label { get; }

    public override string ToString() => Label;
}

public sealed class TraceDiffRowViewModel
{
    public TraceDiffRowViewModel(TraceDiffNode node, Action? select)
    {
        Id = node.Id;
        Label = $"{node.Id} · {TraceNodeViewModel.FormatKind(node.Kind)}";
        var state = node.State switch
        {
            TraceDiffState.Added => "added",
            TraceDiffState.Removed => "removed",
            _ => "changed"
        };
        var revisions = node.Left is null
            ? $"rev {TraceNodeViewModel.ShortRevision(node.Right!.Revision)}"
            : node.Right is null
                ? $"rev {TraceNodeViewModel.ShortRevision(node.Left.Revision)}"
                : $"rev {TraceNodeViewModel.ShortRevision(node.Left.Revision)} → {TraceNodeViewModel.ShortRevision(node.Right.Revision)}";
        Detail = $"{state} · {revisions}";
        IsAdded = node.State == TraceDiffState.Added;
        IsRemoved = node.State == TraceDiffState.Removed;
        IsChanged = node.State == TraceDiffState.Changed;
        SelectCommand = new RelayCommand(() => select?.Invoke());
    }

    public string Id { get; }
    public string Label { get; }
    public string Detail { get; }
    public bool IsAdded { get; }
    public bool IsRemoved { get; }
    public bool IsChanged { get; }
    public IRelayCommand SelectCommand { get; }
}

public sealed class TraceAuditRowViewModel
{
    public TraceAuditRowViewModel(TraceAuditEntry entry)
    {
        TimeText = entry.At.ToLocalTime().ToString("MM-dd HH:mm");
        ActionText = entry.Action;
        TargetText = entry.Target;
        Detail = entry.Detail;
    }

    public string TimeText { get; }
    public string ActionText { get; }
    public string TargetText { get; }
    public string Detail { get; }
}

public sealed record TraceRuleSeverityOption(TraceDiagnosticSeverity? Severity, string Label)
{
    public override string ToString() => Label;
}

/// <summary>One palette entry. Selection is driven by the keyboard, not by hover.</summary>
public sealed partial class TraceCommandPaletteItem : ObservableObject
{
    public TraceCommandPaletteItem(string label, string detail, Action run)
    {
        Label = label;
        Detail = detail;
        RunCommand = new RelayCommand(run);
    }

    public string Label { get; }
    public string Detail { get; }
    public IRelayCommand RunCommand { get; }

    [ObservableProperty]
    private bool _isSelected;
}

public sealed record TraceCommentKindOption(TraceReviewCommentKind Kind, string Label)
{
    public override string ToString() => Label;
}

public sealed record TraceOutcomeOption(TraceReviewOutcome Outcome, string Label)
{
    public override string ToString() => Label;
}

public sealed class TraceReviewRowViewModel
{
    public TraceReviewRowViewModel(TraceReviewSummary summary, Action<TraceReviewRowViewModel> open)
    {
        Summary = summary;
        StatusText = summary.IsOpen ? "open" : "closed";
        Title = summary.Title;
        var stamp = summary.ClosedAt ?? summary.CreatedAt;
        var scope = summary.ItemCount == 0 ? "whole baseline" : $"{summary.ItemCount} item(s)";
        Meta = $"{scope} · {stamp:MM-dd HH:mm}";
        Detail = $"{summary.BaselineId} · {scope} · {summary.CommentCount} comment(s) · {stamp:MM-dd HH:mm}";
        OpenCommand = new RelayCommand(() => open(this));
    }

    public TraceReviewSummary Summary { get; }
    public string StatusText { get; }
    public string Title { get; }
    public string Meta { get; }
    public string Detail { get; }
    public IRelayCommand OpenCommand { get; }
}

public sealed class TraceReviewCommentRowViewModel
{
    public TraceReviewCommentRowViewModel(TraceReviewComment comment, Action? select)
    {
        // A comment keeps the item id it was written against. When that id is no
        // longer in the current graph the comment stays readable and is marked,
        // instead of failing to load or offering a dead link.
        IsMissingInBaseline = comment.ItemId.Length > 0 && select is null;
        var target = comment.ItemId.Length > 0 ? comment.ItemId : "general";
        Meta = $"{comment.At:MM-dd HH:mm} · {comment.Author} · {comment.Kind} · {target}" +
               (IsMissingInBaseline ? " · missing in baseline" : string.Empty);
        Text = comment.Text;
        HasItem = comment.ItemId.Length > 0 && select is not null;
        LocateCommand = new RelayCommand(() => select?.Invoke());
    }

    public string Meta { get; }
    public string Text { get; }
    public bool HasItem { get; }
    public bool IsMissingInBaseline { get; }
    public IRelayCommand LocateCommand { get; }
}

public sealed class TraceRuleRowViewModel : ObservableObject
{
    public static IReadOnlyList<TraceRuleSeverityOption> SeverityOptions { get; } =
    [
        new(null, "Default"),
        new(TraceDiagnosticSeverity.Info, "Info"),
        new(TraceDiagnosticSeverity.Warning, "Warning"),
        new(TraceDiagnosticSeverity.Error, "Error")
    ];

    private readonly Action<TraceRuleRowViewModel> _changed;
    private bool _isEnabled;
    private TraceRuleSeverityOption _severity;

    public TraceRuleRowViewModel(
        TraceRuleDefinition definition,
        TraceRuleConfiguration configuration,
        Action<TraceRuleRowViewModel> changed)
    {
        _changed = changed;
        Code = definition.Code;
        Label = definition.Label;
        Description = definition.Description;
        DefaultSeverity = definition.DefaultSeverity;
        _isEnabled = configuration.IsEnabled(definition.Code);
        _severity = SeverityOptions.First(option =>
            option.Severity == configuration.SeverityFor(definition.Code));
    }

    public TraceDiagnosticCode Code { get; }
    public string Label { get; }
    public string Description { get; }
    public TraceDiagnosticSeverity DefaultSeverity { get; }
    public IReadOnlyList<TraceRuleSeverityOption> Severities => SeverityOptions;

    public bool IsEnabled
    {
        get => _isEnabled;
        set
        {
            if (SetProperty(ref _isEnabled, value))
            {
                _changed(this);
            }
        }
    }

    public TraceRuleSeverityOption Severity
    {
        get => _severity;
        set
        {
            if (SetProperty(ref _severity, value))
            {
                _changed(this);
            }
        }
    }
}


public sealed class SupDocumentViewModel
{
    public SupDocumentViewModel(SupDocument document, Action? select)
    {
        Document = document;
        Id = document.Id;
        Title = document.DisplayTitle;
        var owner = string.IsNullOrWhiteSpace(document.Owner) ? string.Empty : $" · {document.Owner}";
        Subtitle = $"{document.Id} · {document.VersionText}{owner}";
        StatusText = document.Status switch
        {
            SupDocumentStatus.Draft => "Draft",
            SupDocumentStatus.InReview => "In review",
            SupDocumentStatus.Approved => "Approved",
            SupDocumentStatus.Released => "Released",
            _ => "Obsolete"
        };
        IsApproved = document.IsApproved;
        IsUnapproved = !document.IsApproved;
        var links = document.Links.Count == 0 ? "no links" : $"links: {string.Join(", ", document.Links)}";
        Detail = $"{document.Source.DisplayName} · revision {TraceNodeViewModel.ShortRevision(document.Revision)} · {links}";
        SelectCommand = new RelayCommand(() => select?.Invoke());
    }

    public SupDocument Document { get; }
    public string Id { get; }
    public string Title { get; }
    public string Subtitle { get; }
    public string StatusText { get; }
    public string Detail { get; }
    public bool IsApproved { get; }
    public bool IsUnapproved { get; }
    public bool IsWiki => Document.IsWiki;
    public string KindText => IsWiki
        ? Document.Tags.Count == 0 ? "wiki" : $"wiki · {string.Join(", ", Document.Tags)}"
        : "requirement";
    public IRelayCommand SelectCommand { get; }
}

public sealed class KnowledgeGroupViewModel
{
    public KnowledgeGroupViewModel(string title)
    {
        Title = title;
    }

    public string Title { get; }
    public ObservableCollection<SupDocumentViewModel> Pages { get; } = [];
    public string CountText => Pages.Count == 1 ? "1 page" : $"{Pages.Count} pages";
}

public sealed class AiChatMessageViewModel
{
    public AiChatMessageViewModel(string role, string text, bool isAssistant)
    {
        Role = role;
        Text = text;
        IsAssistant = isAssistant;
    }

    public string Role { get; }
    public string Text { get; }
    public bool IsAssistant { get; }
}

public sealed record EvidenceTemplateOption(
    string Id,
    string Name,
    string Process,
    string EvidenceType,
    string FileName)
{
    public override string ToString() => Name;
}
