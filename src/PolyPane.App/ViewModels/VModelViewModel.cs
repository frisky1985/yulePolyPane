using System.Collections.ObjectModel;
using Avalonia;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PolyPane.Core.Traceability;

namespace PolyPane.App.ViewModels;

public enum AssuranceViewMode
{
    VModel,
    Matrix,
    Drill,
    Link,
    Grid,
    TraceMatrix,
    Coverage,
    Evidence,
    Graph,
    Galaxy
}

public enum VModelStationState
{
    Ready,
    Attention,
    Blocked,
    NoEvidence
}

/// <summary>
/// Projects the assurance report, sealed evidence packages, baseline and trace
/// graph onto the five Process Assurance views. Scanning stays in
/// <see cref="TraceExplorerViewModel"/>; this type only maps data to view models.
/// </summary>
public sealed partial class VModelViewModel : ObservableObject
{
    public const double CanvasHeight = 440;
    public const double LinkCanvasHeight = 420;

    /// <summary>
    /// Graphs larger than this start focused on the selected item and its upstream and
    /// downstream closure. The threshold is a rendering guard, not a quality judgement.
    /// </summary>
    public const int LinkAutoFocusThreshold = 200;

    private readonly Action<string> _selectProcess;
    private readonly Action<string>? _selectItem;
    private readonly Func<string?>? _getSelectedItemId;
    private readonly Action<string>? _selectDocument;
    private readonly Func<TraceKnowledgeMap, Task<string>>? _exportGraph;
    private VModelLayoutResult _layout = VModelLayout.Build(1100, CanvasHeight);
    private IReadOnlyList<VModelEvidenceSummary> _packages = [];
    private IReadOnlyList<TraceEvidenceCatalogEntry> _catalog = [];
    private TraceGraph _graph = TraceGraph.Empty;
    private TraceAssuranceReport _report = TraceAssurance.Assess(TraceGraph.Empty);
    private TraceBaseline? _baseline;
    private AssuranceViewMode _mode = AssuranceViewMode.VModel;
    private string? _selectedPackageId;
    private double _viewportWidth;
    private double _vModelZoom = 1;
    private bool _isVModelFolded;
    private VModelStationViewModel? _selectedStation;
    private string _summaryText = "No assessment yet.";
    private string _documentsText = string.Empty;
    private string _coverageHint = string.Empty;
    private Geometry _spineGeometry = new StreamGeometry();
    private Geometry _stemGeometry = new StreamGeometry();
    private Geometry _pairsGeometry = new StreamGeometry();
    private Geometry _hotPairGeometry = new StreamGeometry();
    private Geometry _linkSolidGeometry = new StreamGeometry();
    private Geometry _linkDashedGeometry = new StreamGeometry();
    private Geometry _linkDottedGeometry = new StreamGeometry();
    private Geometry _linkSuspectGeometry = new StreamGeometry();
    private Geometry _linkRemovedGeometry = new StreamGeometry();
    private Geometry _linkHotGeometry = new StreamGeometry();
    private VModelLinkMap _linkMap = new([], [], 0, 0);
    private TraceImpactOverlay? _impactOverlay;
    private bool _showImpactOverlay;
    private string? _linkFocusId;
    private int _linkHops = 2;
    private string? _linkAutoFocusId;
    private string _linkScopeText = string.Empty;
    private bool _showAllLinks;
    private double _linkZoom = 1;
    private double _linkPanX;
    private double _linkPanY;
    private string _linkCountText = string.Empty;
    private IReadOnlyList<SupDocument> _documents = [];
    private TraceKnowledgeMap _graphMap = TraceKnowledgeMap.Empty(TraceKnowledgeGraph.MinimumWidth);
    private double _graphViewportWidth;
    private bool _showGraphDocuments = true;
    private bool _focusGraphGaps;
    private string _graphCountText = string.Empty;
    private string _graphSummaryText = string.Empty;
    private Geometry _graphSolidGeometry = new StreamGeometry();
    private Geometry _graphDashedGeometry = new StreamGeometry();
    private Geometry _graphDottedGeometry = new StreamGeometry();
    private Geometry _graphDocumentGeometry = new StreamGeometry();
    private TraceGalaxyMap _galaxyMap = TraceGalaxyMap.Empty(TraceKnowledgeGalaxy.MinimumWidth);
    private double _galaxyViewportWidth;
    private double _galaxyViewportHeight;
    private bool _showGalaxyDocuments = true;
    private bool _focusGalaxyGaps;
    private string? _galaxyTypeKey;
    private string _galaxyCountText = string.Empty;
    private string _galaxySummaryText = string.Empty;
    private double _galaxyZoom = 1;
    private double _galaxyPanX;
    private double _galaxyPanY;
    private double _galaxyHubLeft;
    private double _galaxyHubTop;
    private Geometry _galaxySolidGeometry = new StreamGeometry();
    private Geometry _galaxyDashedGeometry = new StreamGeometry();
    private Geometry _galaxyDottedGeometry = new StreamGeometry();
    private Geometry _galaxyDocumentGeometry = new StreamGeometry();
    private Geometry _galaxySpokeGeometry = new StreamGeometry();

    public VModelViewModel(
        Action<string> selectProcess,
        Action<string>? selectItem = null,
        Func<string?>? getSelectedItemId = null,
        Action<string>? selectDocument = null,
        Func<TraceKnowledgeMap, Task<string>>? exportGraph = null)
    {
        _selectProcess = selectProcess;
        _selectItem = selectItem;
        _getSelectedItemId = getSelectedItemId;
        _selectDocument = selectDocument;
        _exportGraph = exportGraph;
        TraceMatrix = new TraceMatrixViewModel(selectItem ?? (_ => { }));

        foreach (var kind in Enum.GetValues<TraceRelationKind>())
        {
            LinkRelationToggles.Add(new VModelLinkToggleViewModel(
                kind,
                kind.ToDeclarationName(),
                RebuildCanvases));
        }

        foreach (var status in Enum.GetValues<TraceLinkStatus>())
        {
            LinkStatusToggles.Add(new VModelLinkToggleViewModel(
                status,
                status.ToString().ToLowerInvariant(),
                RebuildCanvases));
        }
    }

    public ObservableCollection<VModelLinkToggleViewModel> LinkRelationToggles { get; } = [];

    public ObservableCollection<VModelLinkToggleViewModel> LinkStatusToggles { get; } = [];

    public ObservableCollection<VModelStationViewModel> Stations { get; } = [];
    public ObservableCollection<VModelCoverageOptionViewModel> CoverageOptions { get; } = [];
    public ObservableCollection<VModelMatrixColumnViewModel> MatrixColumns { get; } = [];
    public ObservableCollection<VModelMatrixRowViewModel> MatrixRows { get; } = [];
    public ObservableCollection<VModelDrillRowViewModel> DrillRows { get; } = [];
    public ObservableCollection<VModelLinkNodeViewModel> LinkNodes { get; } = [];
    public ObservableCollection<TraceKnowledgeNodeViewModel> GraphNodes { get; } = [];
    public ObservableCollection<TraceKnowledgeLaneViewModel> GraphLanes { get; } = [];
    public ObservableCollection<TraceKnowledgeNodeViewModel> GalaxyNodes { get; } = [];
    public ObservableCollection<TraceGalaxyClusterViewModel> GalaxyClusters { get; } = [];
    public ObservableCollection<TraceGalaxyTypeViewModel> GalaxyTypes { get; } = [];

    /// <summary>Items by process matrix, distinct from the process by evidence package matrix.</summary>
    public TraceMatrixViewModel TraceMatrix { get; }

    public string SummaryText
    {
        get => _summaryText;
        private set
        {
            if (SetProperty(ref _summaryText, value))
            {
                OnPropertyChanged(nameof(VModelFoldedSummary));
            }
        }
    }

    public string DocumentsText
    {
        get => _documentsText;
        private set => SetProperty(ref _documentsText, value);
    }

    public string CoverageHint
    {
        get => _coverageHint;
        private set => SetProperty(ref _coverageHint, value);
    }

    public bool HasCoverageHint => CoverageHint.Length > 0;

    public Geometry SpineGeometry
    {
        get => _spineGeometry;
        private set => SetProperty(ref _spineGeometry, value);
    }

    public Geometry StemGeometry
    {
        get => _stemGeometry;
        private set => SetProperty(ref _stemGeometry, value);
    }

    public Geometry PairsGeometry
    {
        get => _pairsGeometry;
        private set => SetProperty(ref _pairsGeometry, value);
    }

    public Geometry HotPairGeometry
    {
        get => _hotPairGeometry;
        private set => SetProperty(ref _hotPairGeometry, value);
    }

    public Geometry LinkSolidGeometry
    {
        get => _linkSolidGeometry;
        private set => SetProperty(ref _linkSolidGeometry, value);
    }

    public Geometry LinkDashedGeometry
    {
        get => _linkDashedGeometry;
        private set => SetProperty(ref _linkDashedGeometry, value);
    }

    public Geometry LinkDottedGeometry
    {
        get => _linkDottedGeometry;
        private set => SetProperty(ref _linkDottedGeometry, value);
    }

    /// <summary>Links that are suspect or retracted, drawn apart so they stand out.</summary>
    public Geometry LinkSuspectGeometry
    {
        get => _linkSuspectGeometry;
        private set => SetProperty(ref _linkSuspectGeometry, value);
    }

    /// <summary>Links that only exist because an item was removed since the baseline.</summary>
    public Geometry LinkRemovedGeometry
    {
        get => _linkRemovedGeometry;
        private set => SetProperty(ref _linkRemovedGeometry, value);
    }

    public bool HasImpactOverlay => _impactOverlay is not null;

    public string ImpactOverlayText => _impactOverlay is null
        ? string.Empty
        : $"{_impactOverlay.Summary} · {_impactOverlay.BaselineId}";

    /// <summary>
    /// The baseline-versus-current overlay on the link graph. It only recolours
    /// nodes and never changes the layout, so the map stays recognisable.
    /// </summary>
    public bool ShowImpactOverlay
    {
        get => _showImpactOverlay;
        set
        {
            if (SetProperty(ref _showImpactOverlay, value))
            {
                RebuildLinkMap();
            }
        }
    }

    public void SetImpactOverlay(TraceImpactOverlay? overlay)
    {
        _impactOverlay = overlay;
        _showImpactOverlay = overlay is not null;
        OnPropertyChanged(nameof(HasImpactOverlay));
        OnPropertyChanged(nameof(ShowImpactOverlay));
        OnPropertyChanged(nameof(ImpactOverlayText));
        RebuildLinkMap();
    }

    public string? LinkFocusId
    {
        get => _linkFocusId;
        private set
        {
            if (!SetProperty(ref _linkFocusId, value))
            {
                return;
            }

            OnPropertyChanged(nameof(HasLinkFocus));
            OnPropertyChanged(nameof(LinkFocusText));
        }
    }

    public bool HasLinkFocus => LinkFocusId is not null;

    public string LinkFocusText => LinkFocusId is null
        ? "All items"
        : $"{LinkFocusId} ±{_linkHops}";

    public int LinkHops => _linkHops;

    /// <summary>True while a large graph is drawn as the selected item's closure.</summary>
    public bool IsLinkAutoFocused => _linkAutoFocusId is not null;

    /// <summary>The "show everything" switch only appears when the graph is large.</summary>
    public bool ShowLinkScopeToggle => _graph.Nodes.Count > LinkAutoFocusThreshold;

    public string LinkScopeText
    {
        get => _linkScopeText;
        private set => SetProperty(ref _linkScopeText, value);
    }

    public bool ShowAllLinks
    {
        get => _showAllLinks;
        set
        {
            if (SetProperty(ref _showAllLinks, value))
            {
                RebuildLinkMap();
            }
        }
    }

    public bool IsLinkHops1 => _linkHops == 1;

    public bool IsLinkHops2 => _linkHops == 2;

    public bool IsLinkHops3 => _linkHops == 3;

    public string LinkCountText
    {
        get => _linkCountText;
        private set => SetProperty(ref _linkCountText, value);
    }

    public bool HasLinkEdges => _linkMap.Edges.Count > 0;

    public bool ShowLinkEmpty => HasStations && !HasLinkEdges;

    public double LinkZoom
    {
        get => _linkZoom;
        private set
        {
            var clamped = Math.Clamp(value, 0.5, 2.5);
            if (!SetProperty(ref _linkZoom, clamped))
            {
                return;
            }

            OnPropertyChanged(nameof(LinkZoomText));
        }
    }

    public string LinkZoomText => $"{LinkZoom * 100:0}%";

    public double LinkPanX
    {
        get => _linkPanX;
        private set => SetProperty(ref _linkPanX, value);
    }

    public double LinkPanY
    {
        get => _linkPanY;
        private set => SetProperty(ref _linkPanY, value);
    }

    public void ZoomLink(double factor)
    {
        var target = Math.Clamp(_linkZoom * factor, 0.5, 2.5);
        var applied = target / _linkZoom;
        if (Math.Abs(applied - 1) < 0.0001)
        {
            return;
        }

        // Keep the middle of the canvas in place while the scale changes.
        var centerX = Math.Max(_viewportWidth <= 0 ? 900 : _viewportWidth, VModelLinkLayout.MinimumWidth) / 2;
        var centerY = LinkCanvasHeight / 2;
        LinkPanX = centerX * (1 - applied) + LinkPanX * applied;
        LinkPanY = centerY * (1 - applied) + LinkPanY * applied;
        LinkZoom = target;
    }

    public void PanLink(double deltaX, double deltaY)
    {
        LinkPanX += deltaX;
        LinkPanY += deltaY;
    }

    [RelayCommand]
    private void ZoomLinkIn() => ZoomLink(1.2);

    [RelayCommand]
    private void ZoomLinkOut() => ZoomLink(1 / 1.2);

    [RelayCommand]
    private void ResetLinkView()
    {
        LinkZoom = 1;
        LinkPanX = 0;
        LinkPanY = 0;
    }

    /// <summary>Focuses the link graph on the item currently selected in the explorer.</summary>
    [RelayCommand]
    private void FocusSelectedLink()
    {
        var selected = _getSelectedItemId?.Invoke();
        if (string.IsNullOrWhiteSpace(selected))
        {
            return;
        }

        LinkFocusId = selected;
        RebuildLinkMap();
        ResetLinkView();
    }

    [RelayCommand]
    private void ClearLinkFocus()
    {
        LinkFocusId = null;
        // Clearing the focus on a large graph means "show everything", not
        // "fall back to the automatic closure".
        ShowAllLinks = ShowLinkScopeToggle;
        RebuildLinkMap();
        ResetLinkView();
    }

    [RelayCommand]
    private void SetLinkHops(string hops)
    {
        if (!int.TryParse(hops, out var value) || value < 1 || value > 3 || value == _linkHops)
        {
            return;
        }

        _linkHops = value;
        OnPropertyChanged(nameof(LinkHops));
        OnPropertyChanged(nameof(IsLinkHops1));
        OnPropertyChanged(nameof(IsLinkHops2));
        OnPropertyChanged(nameof(IsLinkHops3));
        OnPropertyChanged(nameof(LinkFocusText));
        RebuildLinkMap();
    }

    public Geometry LinkHotGeometry
    {
        get => _linkHotGeometry;
        private set => SetProperty(ref _linkHotGeometry, value);
    }

    public VModelStationViewModel? SelectedStation
    {
        get => _selectedStation;
        private set
        {
            if (!SetProperty(ref _selectedStation, value))
            {
                return;
            }

            RefreshSelectionDetail();
            OnPropertyChanged(nameof(HasSelectedStation));
        }
    }

    public bool HasSelectedStation => SelectedStation is not null;

    public ObservableCollection<VModelEvidenceViewModel> SelectedEvidence { get; } = [];

    public string SelectedTitle => SelectedStation is null
        ? "No process selected"
        : $"{SelectedStation.Process} · {SelectedStation.Title}";

    public string SelectedSubtitle => SelectedStation?.DetailSubtitle ?? string.Empty;

    public string SelectedNodesText => SelectedStation?.NodesText ?? "—";

    public string SelectedEvidenceText => SelectedStation?.EvidenceText ?? "—";

    public string SelectedSharedText => SelectedStation is { HasShared: true }
        ? $"shared ×{SelectedStation.SharedCount}"
        : "—";

    public string SelectedFindingsText => SelectedStation?.FindingsText ?? "—";

    public bool HasSelectedEvidence => SelectedEvidence.Count > 0;

    private void RefreshSelectionDetail()
    {
        SelectedEvidence.Clear();
        if (SelectedStation is not null)
        {
            foreach (var detail in SelectedStation.EvidenceDetails)
            {
                SelectedEvidence.Add(detail);
            }
        }

        OnPropertyChanged(nameof(SelectedTitle));
        OnPropertyChanged(nameof(SelectedSubtitle));
        OnPropertyChanged(nameof(SelectedNodesText));
        OnPropertyChanged(nameof(SelectedEvidenceText));
        OnPropertyChanged(nameof(SelectedSharedText));
        OnPropertyChanged(nameof(SelectedFindingsText));
        OnPropertyChanged(nameof(HasSelectedEvidence));
        OnPropertyChanged(nameof(ShowDetail));
    }

    public bool HasStations => Stations.Count > 0;

    public bool HasPackages => _packages.Count > 0;

    private bool _showOnlyIssues;

    public bool ShowOnlyIssues
    {
        get => _showOnlyIssues;
        set
        {
            if (SetProperty(ref _showOnlyIssues, value))
            {
                ApplyIssuesFilter();
            }
        }
    }

    public AssuranceViewMode Mode => _mode;

    public bool IsVModelMode => Mode == AssuranceViewMode.VModel;

    public bool IsMatrixMode => Mode == AssuranceViewMode.Matrix;

    public bool IsDrillMode => Mode == AssuranceViewMode.Drill;

    public bool IsLinkMode => Mode == AssuranceViewMode.Link;

    public bool IsGridMode => Mode == AssuranceViewMode.Grid;

    public bool IsTraceMatrixMode => Mode == AssuranceViewMode.TraceMatrix;

    public bool ShowVCanvas => IsVModelMode && !IsVModelFolded;

    public bool ShowVToolbar => IsVModelMode && !IsVModelFolded;

    public bool ShowFoldedSummary => IsVModelMode && IsVModelFolded;

    public bool IsVModelFolded
    {
        get => _isVModelFolded;
        private set
        {
            if (!SetProperty(ref _isVModelFolded, value))
            {
                return;
            }

            OnPropertyChanged(nameof(ShowVCanvas));
            OnPropertyChanged(nameof(ShowVToolbar));
            OnPropertyChanged(nameof(ShowFoldedSummary));
            OnPropertyChanged(nameof(VModelFoldButtonText));
        }
    }

    public string VModelFoldButtonText => IsVModelFolded ? "Unfold" : "Fold";

    public string VModelFoldedSummary =>
        $"V model · {VModelStations.All.Count} stations · {VModelStations.Pairs.Count} verification pairs · {SummaryText}";

    [RelayCommand]
    private void ToggleVModelFold() => IsVModelFolded = !IsVModelFolded;

    public double VCanvasWidth => _layout.Width;

    public double VCanvasDisplayWidth => VCanvasWidth * VModelZoom;

    public double VCanvasDisplayHeight => CanvasHeight * VModelZoom;

    public double VModelZoom
    {
        get => _vModelZoom;
        private set
        {
            if (!SetProperty(ref _vModelZoom, value))
            {
                return;
            }

            OnPropertyChanged(nameof(VModelZoomText));
            OnPropertyChanged(nameof(VCanvasDisplayWidth));
            OnPropertyChanged(nameof(VCanvasDisplayHeight));
        }
    }

    public string VModelZoomText => $"{VModelZoom * 100:0}%";

    public void SetVModelZoom(double value) =>
        VModelZoom = Math.Round(Math.Clamp(value, 0.5, 2), 2);

    [RelayCommand]
    private void ZoomVModelIn() => SetVModelZoom(VModelZoom + 0.1);

    [RelayCommand]
    private void ZoomVModelOut() => SetVModelZoom(VModelZoom - 0.1);

    [RelayCommand]
    private void ResetVModelZoom() => SetVModelZoom(1);

    public bool ShowDetail => HasSelectedStation && !IsGridMode && !IsTraceMatrixMode;

    public void SetMode(AssuranceViewMode mode)
    {
        if (_mode == mode)
        {
            return;
        }

        _mode = mode;
        OnPropertyChanged(nameof(Mode));
        OnPropertyChanged(nameof(IsVModelMode));
        OnPropertyChanged(nameof(IsMatrixMode));
        OnPropertyChanged(nameof(IsDrillMode));
        OnPropertyChanged(nameof(IsLinkMode));
        OnPropertyChanged(nameof(IsGridMode));
        OnPropertyChanged(nameof(IsTraceMatrixMode));
        OnPropertyChanged(nameof(IsGraphMode));
        OnPropertyChanged(nameof(IsGalaxyMode));
        OnPropertyChanged(nameof(ShowVCanvas));
        OnPropertyChanged(nameof(ShowVToolbar));
        OnPropertyChanged(nameof(ShowFoldedSummary));
        OnPropertyChanged(nameof(ShowDetail));

        if (mode == AssuranceViewMode.Graph)
        {
            // Pick up the current selection and the latest documents when the view opens.
            BuildGraphMap();
        }

        if (mode == AssuranceViewMode.Galaxy)
        {
            BuildGalaxyMap();
        }
    }

    public void Update(
        TraceAssuranceReport report,
        TraceGraph graph,
        IReadOnlyList<TraceEvidenceCatalogEntry> catalog,
        TraceBaseline? baseline,
        IReadOnlyList<SupDocument> documents)
    {
        ArgumentNullException.ThrowIfNull(report);
        ArgumentNullException.ThrowIfNull(graph);

        _report = report;
        _graph = graph;
        _baseline = baseline;
        _catalog = catalog ?? [];
        _documents = documents;
        _packages = [.. _catalog.Select(VModelEvidenceSummary.FromCatalogEntry)];
        var evidenceMap = VModelEvidenceMap.Build(_packages);
        var assessments = report.Processes.ToDictionary(process => process.Process, StringComparer.Ordinal);

        var previousSelection = SelectedStation?.Process;
        Stations.Clear();
        foreach (var station in VModelStations.All)
        {
            assessments.TryGetValue(station.Process, out var assessment);
            var evidence = evidenceMap[station.Process];
            var stationViewModel = new VModelStationViewModel(
                station,
                assessment,
                evidence,
                BuildEvidenceDetails(evidence),
                BuildDrillNodes(station.Process),
                SelectStation);
            Stations.Add(stationViewModel);
        }

        BuildCoverageOptions();
        BuildMatrix();
        BuildDrill(assessments);
        BuildLinkMap();
        BuildGraphMap();
        BuildGalaxyMap();
        TraceMatrix.Update(graph);
        ApplyLayout(_viewportWidth <= 0 ? 1100 : _viewportWidth);
        ApplyCoverage();
        ApplyIssuesFilter();

        var ready = Stations.Count(station => station.State == VModelStationState.Ready);
        var noEvidence = Stations.Count(station => station.State == VModelStationState.NoEvidence);
        var gaps = report.GapCount;
        var baselineText = _baseline?.BaselineId ??
                           _packages.Select(package => package.BaselineId)
                               .FirstOrDefault(value => !string.IsNullOrWhiteSpace(value)) ??
                           "no baseline";
        SummaryText = $"{ready}/{Stations.Count} ready · {gaps} gaps · {noEvidence} no evidence · {baselineText}";
        DocumentsText = documents.Count == 0
            ? "documents 0/0 approved"
            : $"documents {documents.Count(document => document.IsApproved)}/{documents.Count} approved";

        OnPropertyChanged(nameof(HasStations));
        OnPropertyChanged(nameof(HasPackages));
        OnPropertyChanged(nameof(ShowLinkScopeToggle));

        SelectedStation = Stations.FirstOrDefault(station => station.Process == previousSelection) ??
                          Stations.FirstOrDefault(station => station.State != VModelStationState.Ready) ??
                          Stations.FirstOrDefault();
        if (SelectedStation is not null)
        {
            SelectedStation.IsSelected = true;
        }

        ApplyIssuesFilter();
    }

    /// <summary>
    /// Called from the view whenever the viewport width changes. Narrow panels
    /// keep a 900 px canvas and expose the overflow through the view's scroll viewer.
    /// </summary>
    public void SetViewport(double width)
    {
        if (double.IsNaN(width) || double.IsInfinity(width) || width <= 0)
        {
            return;
        }

        _viewportWidth = width;
        ApplyLayout(width);
        ApplyLinkLayout(BuildLinkMapModel());
    }

    public void HoverStation(string? process)
    {
        foreach (var station in Stations)
        {
            var counterpart = station.Process == process ? station.PairProcess : null;
            station.IsHot = process is not null &&
                            (station.Process == process || station.Process == counterpart);
        }

        var pair = VModelStations.Pairs.FirstOrDefault(candidate =>
            process is not null &&
            (candidate.Process == process || candidate.Counterpart == process));
        HotPairGeometry = process is null ||
                          pair.Process is null ||
                          !_layout.Anchors.TryGetValue(pair.Process, out var from) ||
                          !_layout.Anchors.TryGetValue(pair.Counterpart, out var to)
            ? new StreamGeometry()
            : CreateLines([(from, to)]);
    }

    public void HoverLinkNode(string? id)
    {
        if (id is null)
        {
            LinkHotGeometry = new StreamGeometry();
        }
        else
        {
            var byId = _linkMap.Nodes.ToDictionary(node => node.Id, StringComparer.Ordinal);
            var hot = _linkMap.Edges
                .Where(edge => edge.From == id || edge.To == id)
                .Where(edge => byId.ContainsKey(edge.From) && byId.ContainsKey(edge.To))
                .Select(edge => (byId[edge.From], byId[edge.To]))
                .ToList();
            LinkHotGeometry = CreateEdges(hot);
        }

        foreach (var node in LinkNodes)
        {
            node.IsHot = node.Id == id;
        }
    }

    [RelayCommand]
    private void SelectStation(VModelStationViewModel station)
    {
        if (station is null || SelectedStation == station)
        {
            return;
        }

        if (SelectedStation is not null)
        {
            SelectedStation.IsSelected = false;
        }

        SelectedStation = station;
        station.IsSelected = true;
        OnPropertyChanged(nameof(ShowDetail));
        _selectProcess(station.Process);
    }

    [RelayCommand]
    private void SelectCoverage(VModelCoverageOptionViewModel option)
    {
        _selectedPackageId = option.PackageId;
        foreach (var candidate in CoverageOptions)
        {
            candidate.IsActive = ReferenceEquals(candidate, option);
        }

        ApplyCoverage();
        CoverageHint = _selectedPackageId is null
            ? string.Empty
            : Stations.Any(station => station.IsCovered)
                ? string.Empty
                : "This package does not cover any V process.";
        OnPropertyChanged(nameof(HasCoverageHint));
    }

    [RelayCommand]
    private void ExpandAll()
    {
        var expand = DrillRows.Any(row => !row.IsOpen);
        foreach (var row in DrillRows)
        {
            row.IsOpen = expand;
        }
    }

    public void ApplyIssuesFilter()
    {
        var onlyIssues = ShowOnlyIssues;
        foreach (var station in Stations)
        {
            station.IsDimmed = station.IsDimmedByCoverage ||
                               (onlyIssues && station.State == VModelStationState.Ready);
        }
    }

    private void ApplyLayout(double width)
    {
        _layout = VModelLayout.Build(Math.Max(width, VModelLayout.MinimumWidth), CanvasHeight);
        OnPropertyChanged(nameof(VCanvasWidth));
        OnPropertyChanged(nameof(VCanvasDisplayWidth));
        foreach (var station in Stations)
        {
            if (_layout.Cards.TryGetValue(station.Process, out var card))
            {
                station.X = card.X;
                station.Y = card.Y;
            }
        }

        SpineGeometry = CreatePolyline(_layout.Spine);
        StemGeometry = CreateLine(_layout.Stem.From, _layout.Stem.To);
        PairsGeometry = CreateLines(_layout.PairWires
            .Select(wire => (wire.From, wire.To)));
        HotPairGeometry = new StreamGeometry();
    }

    private void BuildCoverageOptions()
    {
        CoverageOptions.Clear();
        CoverageOptions.Add(new VModelCoverageOptionViewModel(null, "All evidence", SelectCoverage) { IsActive = true });
        foreach (var package in _packages)
        {
            CoverageOptions.Add(new VModelCoverageOptionViewModel(
                package.PackageId,
                ShortPackageId(package.PackageId),
                SelectCoverage));
        }

        _selectedPackageId = null;
        CoverageHint = string.Empty;
        OnPropertyChanged(nameof(HasCoverageHint));
    }

    private void ApplyCoverage()
    {
        foreach (var station in Stations)
        {
            station.IsCovered = _selectedPackageId is not null && station.PackageIds.Contains(_selectedPackageId, StringComparer.Ordinal);
            station.IsDimmedByCoverage = _selectedPackageId is not null && !station.IsCovered;
        }

        ApplyIssuesFilter();
    }

    private void BuildMatrix()
    {
        MatrixColumns.Clear();
        MatrixRows.Clear();
        foreach (var package in _packages)
        {
            MatrixColumns.Add(new VModelMatrixColumnViewModel(
                package.PackageId,
                ShortPackageId(package.PackageId),
                SelectCoverageByPackage));
        }

        foreach (var row in VModelMatrix.Build(_report.Processes, _packages))
        {
            MatrixRows.Add(new VModelMatrixRowViewModel(
                row,
                SelectStationByProcess,
                SelectCoverageByPackage));
        }
    }

    private void BuildDrill(IReadOnlyDictionary<string, TraceProcessAssessment> assessments)
    {
        DrillRows.Clear();
        foreach (var station in Stations)
        {
            assessments.TryGetValue(station.Process, out var assessment);
            var row = new VModelDrillRowViewModel(station, assessment);
            row.IsOpen = row.State != VModelStationState.Ready;
            DrillRows.Add(row);
        }
    }

    private void BuildLinkMap()
    {
        LinkNodes.Clear();
        ApplyLinkLayout(BuildLinkMapModel());
    }

    /// <summary>
    /// Draws the live graph, plus any removed baseline items and doomed links when
    /// the impact overlay is on. Removed items keep their baseline layer.
    /// </summary>
    private VModelLinkMap BuildLinkMapModel()
    {
        var width = Math.Max(_viewportWidth <= 0 ? 900 : _viewportWidth, VModelLinkLayout.MinimumWidth);
        var overlay = _showImpactOverlay ? _impactOverlay : null;
        var placeholders = overlay?.Nodes
            .Where(node => node.IsPlaceholder && node.Node is not null)
            .Select(node => node.Node!)
            .ToList();
        var currentKeys = new HashSet<(string From, string To, TraceRelationKind Kind)>(
            _graph.Relations.Select(relation => (
                TraceIdentity.CreateKey(relation.From),
                TraceIdentity.CreateKey(relation.To),
                relation.Kind)));
        var removedRelations = overlay?.Edges
            .Where(edge => edge.Removed)
            .Where(edge => !currentKeys.Contains((
                TraceIdentity.CreateKey(edge.Relation.From),
                TraceIdentity.CreateKey(edge.Relation.To),
                edge.Relation.Kind)))
            .Select(edge => edge.Relation)
            .ToList();

        var filter = CurrentLinkFilter;
        _linkAutoFocusId = null;
        if (filter.FocusId is null && !ShowAllLinks && _graph.Nodes.Count > LinkAutoFocusThreshold)
        {
            var selected = _getSelectedItemId?.Invoke();
            if (!string.IsNullOrWhiteSpace(selected))
            {
                filter = filter with { FocusId = selected, Hops = int.MaxValue };
                _linkAutoFocusId = selected;
            }
        }

        OnPropertyChanged(nameof(IsLinkAutoFocused));
        return VModelLinkLayout.Build(
            _graph,
            width,
            LinkCanvasHeight,
            filter,
            placeholders,
            removedRelations);
    }

    /// <summary>Filter state the link graph is currently drawn with.</summary>
    public VModelLinkFilter CurrentLinkFilter => new()
    {
        FocusId = LinkFocusId,
        Hops = _linkHops,
        Relations = LinkRelationToggles.Where(toggle => toggle.IsOn)
            .Select(toggle => (TraceRelationKind)toggle.Key)
            .ToHashSet(),
        Statuses = LinkStatusToggles.Where(toggle => toggle.IsOn)
            .Select(toggle => (TraceLinkStatus)toggle.Key)
            .ToHashSet()
    };

    private void RebuildLinkMap()
    {
        BuildLinkMap();
    }

    private void ApplyLinkLayout(VModelLinkMap map)
    {
        _linkMap = map;
        var stateByProcess = Stations.ToDictionary(station => station.Process, station => station.State, StringComparer.Ordinal);
        var overlay = _showImpactOverlay ? _impactOverlay : null;
        var impactByKey = overlay?.Nodes.ToDictionary(
            node => TraceIdentity.CreateKey(node.Id),
            node => node.State,
            StringComparer.Ordinal);
        LinkNodes.Clear();
        foreach (var node in map.Nodes)
        {
            var state = stateByProcess.TryGetValue(node.Process, out var value)
                ? value
                : VModelStationState.NoEvidence;
            var id = node.Id;
            var process = node.Process;
            var impact = impactByKey is not null &&
                         impactByKey.TryGetValue(TraceIdentity.CreateKey(id), out var impactState)
                ? impactState
                : TraceImpactNodeState.None;
            LinkNodes.Add(new VModelLinkNodeViewModel(
                node,
                state,
                () => SelectLinkNode(process, id),
                id == LinkFocusId,
                impact));
        }

        var claimed = map.Edges.Where(edge => edge.Status == TraceLinkStatus.Active).ToList();
        var byId = map.Nodes.ToDictionary(node => node.Id, StringComparer.Ordinal);
        LinkSolidGeometry = CreateEdges(claimed
            .Where(edge => edge.Kind is not (TraceRelationKind.VerifiedBy or TraceRelationKind.Refines))
            .Where(edge => byId.ContainsKey(edge.From) && byId.ContainsKey(edge.To))
            .Select(edge => (byId[edge.From], byId[edge.To])));
        LinkDashedGeometry = CreateEdges(claimed
            .Where(edge => edge.Kind == TraceRelationKind.VerifiedBy)
            .Where(edge => byId.ContainsKey(edge.From) && byId.ContainsKey(edge.To))
            .Select(edge => (byId[edge.From], byId[edge.To])));
        LinkDottedGeometry = CreateEdges(claimed
            .Where(edge => edge.Kind == TraceRelationKind.Refines)
            .Where(edge => byId.ContainsKey(edge.From) && byId.ContainsKey(edge.To))
            .Select(edge => (byId[edge.From], byId[edge.To])));
        LinkSuspectGeometry = CreateEdges(map.Edges
            .Where(edge => edge.Status == TraceLinkStatus.Suspect ||
                           (overlay is null && edge.Status == TraceLinkStatus.Retracted))
            .Where(edge => byId.ContainsKey(edge.From) && byId.ContainsKey(edge.To))
            .Select(edge => (byId[edge.From], byId[edge.To])));
        LinkRemovedGeometry = overlay is null
            ? new StreamGeometry()
            : CreateEdges(overlay.Edges
                .Where(edge => edge.Removed)
                .Where(edge => byId.ContainsKey(TraceIdentity.Normalize(edge.Relation.From)) &&
                               byId.ContainsKey(TraceIdentity.Normalize(edge.Relation.To)))
                .Select(edge => (
                    byId[TraceIdentity.Normalize(edge.Relation.From)],
                    byId[TraceIdentity.Normalize(edge.Relation.To)])));
        LinkHotGeometry = new StreamGeometry();
        LinkCountText = $"{map.Nodes.Count} item(s) · {map.Edges.Count} link(s)";
        LinkScopeText = IsLinkAutoFocused
            ? $"large graph · selected item and its closure · {map.Nodes.Count} of {_graph.Nodes.Count} item(s)"
            : ShowAllLinks && ShowLinkScopeToggle
                ? $"showing all {map.Nodes.Count} item(s)"
                : string.Empty;
        OnPropertyChanged(nameof(HasLinkEdges));
        OnPropertyChanged(nameof(ShowLinkEmpty));
    }

    /// <summary>
    /// A link node click selects the process for the drawer and the item itself so
    /// the tree, the items table and the document panel follow along.
    /// </summary>
    private void SelectLinkNode(string process, string id)
    {
        SelectStationByProcess(process);
        _selectItem?.Invoke(id);
    }

    public bool IsGraphMode => Mode == AssuranceViewMode.Graph;

    public bool IsGalaxyMode => Mode == AssuranceViewMode.Galaxy;

    /// <summary>The graph currently drawn, for the CSV export.</summary>
    public TraceKnowledgeMap GraphMap => _graphMap;

    public bool ShowGraphDocuments
    {
        get => _showGraphDocuments;
        set
        {
            if (SetProperty(ref _showGraphDocuments, value))
            {
                BuildGraphMap();
            }
        }
    }

    /// <summary>Keeps gap nodes and their neighbours; the rest is hidden, not solved.</summary>
    public bool FocusGraphGaps
    {
        get => _focusGraphGaps;
        set
        {
            if (SetProperty(ref _focusGraphGaps, value))
            {
                BuildGraphMap();
            }
        }
    }

    public double GraphWidth => _graphMap.Width;

    public double GraphHeight => _graphMap.Height;

    public string GraphCountText
    {
        get => _graphCountText;
        private set => SetProperty(ref _graphCountText, value);
    }

    public string GraphSummaryText
    {
        get => _graphSummaryText;
        private set => SetProperty(ref _graphSummaryText, value);
    }

    private string _graphStatusText = string.Empty;

    /// <summary>Result of the last graph export; the write itself lives in the explorer.</summary>
    public string GraphStatusText
    {
        get => _graphStatusText;
        private set => SetProperty(ref _graphStatusText, value);
    }

    [RelayCommand]
    private async Task ExportGraphAsync()
    {
        if (_exportGraph is null)
        {
            return;
        }

        GraphStatusText = await _exportGraph(_graphMap);
    }

    public bool HasGraphNodes => _graphMap.Nodes.Count > 0;

    public bool ShowGraphEmpty => HasStations && !HasGraphNodes;

    public Geometry GraphSolidGeometry
    {
        get => _graphSolidGeometry;
        private set => SetProperty(ref _graphSolidGeometry, value);
    }

    public Geometry GraphDashedGeometry
    {
        get => _graphDashedGeometry;
        private set => SetProperty(ref _graphDashedGeometry, value);
    }

    public Geometry GraphDottedGeometry
    {
        get => _graphDottedGeometry;
        private set => SetProperty(ref _graphDottedGeometry, value);
    }

    /// <summary>Document links, drawn apart so a document edge cannot be read as a trace relation.</summary>
    public Geometry GraphDocumentGeometry
    {
        get => _graphDocumentGeometry;
        private set => SetProperty(ref _graphDocumentGeometry, value);
    }

    public TraceKnowledgeFilter CurrentGraphFilter => new()
    {
        Relations = LinkRelationToggles.Where(toggle => toggle.IsOn)
            .Select(toggle => (TraceRelationKind)toggle.Key)
            .ToHashSet(),
        Statuses = LinkStatusToggles.Where(toggle => toggle.IsOn)
            .Select(toggle => (TraceLinkStatus)toggle.Key)
            .ToHashSet(),
        ShowDocuments = ShowGraphDocuments,
        FocusGaps = FocusGraphGaps
    };

    public void SetGraphViewport(double width)
    {
        if (double.IsNaN(width) || double.IsInfinity(width) || width <= 0)
        {
            return;
        }

        _graphViewportWidth = width;
        BuildGraphMap();
    }

    private void RebuildCanvases()
    {
        BuildLinkMap();
        BuildGraphMap();
        BuildGalaxyMap();
    }

    private void BuildGraphMap()
    {
        var width = Math.Max(
            _graphViewportWidth <= 0 ? 900 : _graphViewportWidth,
            TraceKnowledgeGraph.MinimumWidth);
        ApplyGraphMap(TraceKnowledgeGraph.Build(_graph, _documents, width, CurrentGraphFilter));
    }

    private void ApplyGraphMap(TraceKnowledgeMap map)
    {
        _graphMap = map;
        var selected = _getSelectedItemId?.Invoke();
        GraphNodes.Clear();
        foreach (var node in map.Nodes)
        {
            GraphNodes.Add(new TraceKnowledgeNodeViewModel(
                node,
                SelectGraphNode,
                selected is not null &&
                node.Type == TraceKnowledgeNodeType.Item &&
                TraceIdentity.IsSameId(node.Id, selected)));
        }

        GraphLanes.Clear();
        foreach (var lane in map.Lanes)
        {
            GraphLanes.Add(new TraceKnowledgeLaneViewModel(lane));
        }

        var byKey = map.Nodes.ToDictionary(node => node.Key, StringComparer.Ordinal);
        GraphSolidGeometry = CreateLines(map.Edges
            .Where(edge => !edge.IsDocumentLink)
            .Where(edge => edge.Relation is not (TraceRelationKind.VerifiedBy or TraceRelationKind.Refines))
            .Select(edge => (CenterOf(byKey, edge.From), CenterOf(byKey, edge.To))));
        GraphDashedGeometry = CreateLines(map.Edges
            .Where(edge => edge.Relation == TraceRelationKind.VerifiedBy)
            .Select(edge => (CenterOf(byKey, edge.From), CenterOf(byKey, edge.To))));
        GraphDottedGeometry = CreateLines(map.Edges
            .Where(edge => edge.Relation == TraceRelationKind.Refines)
            .Select(edge => (CenterOf(byKey, edge.From), CenterOf(byKey, edge.To))));
        GraphDocumentGeometry = CreateLines(map.Edges
            .Where(edge => edge.IsDocumentLink)
            .Select(edge => (CenterOf(byKey, edge.From), CenterOf(byKey, edge.To))));

        GraphCountText =
            $"{map.ItemCount} item(s) · {map.DocumentCount} document(s) · {map.GapCount} gap(s) · {map.Edges.Count} link(s)";
        GraphSummaryText = map.HiddenCount > 0
            ? $"{map.HiddenCount} node(s) hidden by the gap focus"
            : map.DocumentCount == 0
                ? "no controlled documents in this project"
                : string.Empty;
        OnPropertyChanged(nameof(GraphWidth));
        OnPropertyChanged(nameof(GraphHeight));
        OnPropertyChanged(nameof(HasGraphNodes));
        OnPropertyChanged(nameof(ShowGraphEmpty));
    }

    private static VModelPoint CenterOf(IReadOnlyDictionary<string, TraceKnowledgeNode> nodes, string key) =>
        nodes.TryGetValue(key, out var node)
            ? new VModelPoint(
                node.X + TraceKnowledgeGraph.NodeWidth / 2,
                node.Y + TraceKnowledgeGraph.NodeHeight / 2)
            : default;

    /// <summary>
    /// Selecting a graph node follows the same rule as the link graph for items, and
    /// opens the document panel for a document.
    /// </summary>
    private void SelectGraphNode(TraceKnowledgeNodeViewModel node)
    {
        foreach (var candidate in GraphNodes)
        {
            candidate.IsSelected = ReferenceEquals(candidate, node);
        }

        if (node.IsDocument)
        {
            _selectDocument?.Invoke(node.Id);
            return;
        }

        SelectLinkNode(node.Process, node.Id);
    }

    public TraceGalaxyMap GalaxyMap => _galaxyMap;

    public bool ShowGalaxyDocuments
    {
        get => _showGalaxyDocuments;
        set
        {
            if (SetProperty(ref _showGalaxyDocuments, value))
            {
                BuildGalaxyMap();
            }
        }
    }

    /// <summary>Keeps gap nodes and their neighbours, exactly like the swimlane graph.</summary>
    public bool FocusGalaxyGaps
    {
        get => _focusGalaxyGaps;
        set
        {
            if (SetProperty(ref _focusGalaxyGaps, value))
            {
                BuildGalaxyMap();
            }
        }
    }

    /// <summary>The type drawn alone; null keeps every type.</summary>
    public string? GalaxyTypeKey => _galaxyTypeKey;

    public bool IsGalaxyAllTypesActive => _galaxyTypeKey is null;

    public string GalaxyAllTypesText => $"All ({_galaxyMap.CandidateCount})";

    public double GalaxyWidth => _galaxyMap.Width;

    public double GalaxyHeight => _galaxyMap.Height;

    public string GalaxyCountText
    {
        get => _galaxyCountText;
        private set => SetProperty(ref _galaxyCountText, value);
    }

    public string GalaxySummaryText
    {
        get => _galaxySummaryText;
        private set => SetProperty(ref _galaxySummaryText, value);
    }

    public double GalaxyZoom
    {
        get => _galaxyZoom;
        set
        {
            if (SetProperty(ref _galaxyZoom, value))
            {
                OnPropertyChanged(nameof(GalaxyZoomText));
            }
        }
    }

    public string GalaxyZoomText => $"{GalaxyZoom * 100:0}%";

    public double GalaxyPanX
    {
        get => _galaxyPanX;
        private set => SetProperty(ref _galaxyPanX, value);
    }

    public double GalaxyPanY
    {
        get => _galaxyPanY;
        private set => SetProperty(ref _galaxyPanY, value);
    }

    public double GalaxyHubLeft
    {
        get => _galaxyHubLeft;
        private set => SetProperty(ref _galaxyHubLeft, value);
    }

    public double GalaxyHubTop
    {
        get => _galaxyHubTop;
        private set => SetProperty(ref _galaxyHubTop, value);
    }

    public double GalaxyHubSize => TraceKnowledgeGalaxy.HubRadius * 2;

    public string GalaxyHubLabel => TraceKnowledgeGalaxy.HubLabel;

    public bool HasGalaxyNodes => _galaxyMap.Nodes.Count > 0;

    public bool ShowGalaxyEmpty => HasStations && !HasGalaxyNodes;

    public Geometry GalaxySolidGeometry
    {
        get => _galaxySolidGeometry;
        private set => SetProperty(ref _galaxySolidGeometry, value);
    }

    public Geometry GalaxyDashedGeometry
    {
        get => _galaxyDashedGeometry;
        private set => SetProperty(ref _galaxyDashedGeometry, value);
    }

    public Geometry GalaxyDottedGeometry
    {
        get => _galaxyDottedGeometry;
        private set => SetProperty(ref _galaxyDottedGeometry, value);
    }

    /// <summary>Document links; drawn apart so they cannot be read as trace relations.</summary>
    public Geometry GalaxyDocumentGeometry
    {
        get => _galaxyDocumentGeometry;
        private set => SetProperty(ref _galaxyDocumentGeometry, value);
    }

    /// <summary>Faint hub spokes: one per type, no trace meaning.</summary>
    public Geometry GalaxySpokeGeometry
    {
        get => _galaxySpokeGeometry;
        private set => SetProperty(ref _galaxySpokeGeometry, value);
    }

    public void SetGalaxyZoom(double value) =>
        GalaxyZoom = Math.Round(Math.Clamp(value, 0.25, 2), 2);

    public void ZoomGalaxy(double factor)
    {
        if (double.IsFinite(factor) && factor > 0)
        {
            SetGalaxyZoom(GalaxyZoom * factor);
        }
    }

    public void PanGalaxy(double deltaX, double deltaY)
    {
        if (!double.IsFinite(deltaX) || !double.IsFinite(deltaY))
        {
            return;
        }

        GalaxyPanX += deltaX;
        GalaxyPanY += deltaY;
    }

    public void SetGalaxyViewport(double width, double height)
    {
        if (!double.IsFinite(width) || width <= 0 || !double.IsFinite(height) || height <= 0)
        {
            return;
        }

        if (Math.Abs(width - _galaxyViewportWidth) < 0.5 && Math.Abs(height - _galaxyViewportHeight) < 0.5)
        {
            return;
        }

        _galaxyViewportWidth = width;
        _galaxyViewportHeight = height;
        BuildGalaxyMap();
    }

    [RelayCommand]
    private void ShowAllGalaxyTypes() => SelectGalaxyType(null);

    [RelayCommand]
    private void ZoomGalaxyIn() => ZoomGalaxy(1.15);

    [RelayCommand]
    private void ZoomGalaxyOut() => ZoomGalaxy(1 / 1.15);

    [RelayCommand]
    private void ResetGalaxyView()
    {
        SetGalaxyZoom(1);
        GalaxyPanX = 0;
        GalaxyPanY = 0;
    }

    /// <summary>Fits the whole map into the last measured viewport.</summary>
    [RelayCommand]
    private void FitGalaxyView()
    {
        if (_galaxyMap.Width <= 0 ||
            _galaxyMap.Height <= 0 ||
            _galaxyViewportWidth <= 0 ||
            _galaxyViewportHeight <= 0)
        {
            return;
        }

        var scale = Math.Min(
            _galaxyViewportWidth / _galaxyMap.Width,
            _galaxyViewportHeight / _galaxyMap.Height);
        SetGalaxyZoom(scale);
        GalaxyPanX = 0;
        GalaxyPanY = 0;
    }

    private void SelectGalaxyType(string? key)
    {
        if (string.Equals(_galaxyTypeKey, key, StringComparison.Ordinal))
        {
            return;
        }

        _galaxyTypeKey = key;
        OnPropertyChanged(nameof(GalaxyTypeKey));
        OnPropertyChanged(nameof(IsGalaxyAllTypesActive));
        BuildGalaxyMap();
    }

    private void BuildGalaxyMap()
    {
        var width = Math.Max(
            _galaxyViewportWidth <= 0 ? 900 : _galaxyViewportWidth,
            TraceKnowledgeGalaxy.MinimumWidth);
        var filter = new TraceKnowledgeFilter
        {
            Relations = LinkRelationToggles.Where(toggle => toggle.IsOn)
                .Select(toggle => (TraceRelationKind)toggle.Key)
                .ToHashSet(),
            Statuses = LinkStatusToggles.Where(toggle => toggle.IsOn)
                .Select(toggle => (TraceLinkStatus)toggle.Key)
                .ToHashSet(),
            ShowDocuments = ShowGalaxyDocuments,
            FocusGaps = FocusGalaxyGaps
        };

        var types = TraceKnowledgeGalaxy.DescribeTypes(_graph, _documents, filter);
        if (_galaxyTypeKey is not null &&
            !types.Any(type => string.Equals(type.Key, _galaxyTypeKey, StringComparison.Ordinal)))
        {
            // The chosen type disappeared after a rescan; fall back to every type.
            _galaxyTypeKey = null;
            OnPropertyChanged(nameof(GalaxyTypeKey));
            OnPropertyChanged(nameof(IsGalaxyAllTypesActive));
        }

        IReadOnlySet<string>? selected = _galaxyTypeKey is null
            ? null
            : new HashSet<string>([_galaxyTypeKey], StringComparer.Ordinal);
        ApplyGalaxyMap(TraceKnowledgeGalaxy.Build(_graph, _documents, width, filter, selected), types);
    }

    private void ApplyGalaxyMap(TraceGalaxyMap map, IReadOnlyList<TraceGalaxyType> types)
    {
        _galaxyMap = map;
        var selected = _getSelectedItemId?.Invoke();

        GalaxyNodes.Clear();
        foreach (var node in map.Nodes)
        {
            GalaxyNodes.Add(new TraceKnowledgeNodeViewModel(
                node,
                SelectGalaxyNode,
                selected is not null &&
                node.Type == TraceKnowledgeNodeType.Item &&
                TraceIdentity.IsSameId(node.Id, selected)));
        }

        GalaxyClusters.Clear();
        foreach (var cluster in map.Clusters)
        {
            GalaxyClusters.Add(new TraceGalaxyClusterViewModel(cluster));
        }

        GalaxyTypes.Clear();
        foreach (var type in types)
        {
            GalaxyTypes.Add(new TraceGalaxyTypeViewModel(
                type,
                SelectGalaxyType,
                string.Equals(type.Key, _galaxyTypeKey, StringComparison.Ordinal)));
        }

        var byKey = map.Nodes.ToDictionary(node => node.Key, StringComparer.Ordinal);
        GalaxySolidGeometry = CreateLines(map.Edges
            .Where(edge => !edge.IsDocumentLink)
            .Where(edge => edge.Relation is not (TraceRelationKind.VerifiedBy or TraceRelationKind.Refines))
            .Select(edge => (GalaxyCenterOf(byKey, edge.From), GalaxyCenterOf(byKey, edge.To))));
        GalaxyDashedGeometry = CreateLines(map.Edges
            .Where(edge => edge.Relation == TraceRelationKind.VerifiedBy)
            .Select(edge => (GalaxyCenterOf(byKey, edge.From), GalaxyCenterOf(byKey, edge.To))));
        GalaxyDottedGeometry = CreateLines(map.Edges
            .Where(edge => edge.Relation == TraceRelationKind.Refines)
            .Select(edge => (GalaxyCenterOf(byKey, edge.From), GalaxyCenterOf(byKey, edge.To))));
        GalaxyDocumentGeometry = CreateLines(map.Edges
            .Where(edge => edge.IsDocumentLink)
            .Select(edge => (GalaxyCenterOf(byKey, edge.From), GalaxyCenterOf(byKey, edge.To))));
        GalaxySpokeGeometry = CreateLines(map.Clusters.Select(cluster => (
            new VModelPoint(map.HubX, map.HubY),
            new VModelPoint(cluster.CenterX, cluster.CenterY))));

        GalaxyHubLeft = map.HubX - map.HubRadius;
        GalaxyHubTop = map.HubY - map.HubRadius;
        GalaxyCountText =
            $"{map.ItemCount} item(s) · {map.DocumentCount} document(s) · {map.GapCount} gap(s) · " +
            $"{map.Clusters.Count} type(s) · {map.Edges.Count} link(s)";
        GalaxySummaryText = map.HiddenCount > 0
            ? $"{map.HiddenCount} node(s) hidden by the type filter"
            : map.DocumentCount == 0
                ? "no controlled documents in this project"
                : string.Empty;

        OnPropertyChanged(nameof(GalaxyWidth));
        OnPropertyChanged(nameof(GalaxyHeight));
        OnPropertyChanged(nameof(HasGalaxyNodes));
        OnPropertyChanged(nameof(ShowGalaxyEmpty));
        OnPropertyChanged(nameof(GalaxyAllTypesText));
    }

    private static VModelPoint GalaxyCenterOf(
        IReadOnlyDictionary<string, TraceKnowledgeNode> nodes,
        string key) =>
        nodes.TryGetValue(key, out var node)
            ? new VModelPoint(
                node.X + (TraceKnowledgeGalaxy.NodeWidth / 2),
                node.Y + (TraceKnowledgeGalaxy.NodeHeight / 2))
            : default;

    /// <summary>Items select like the swimlane graph; documents open the document panel.</summary>
    private void SelectGalaxyNode(TraceKnowledgeNodeViewModel node)
    {
        foreach (var candidate in GalaxyNodes)
        {
            candidate.IsSelected = ReferenceEquals(candidate, node);
        }

        if (node.IsDocument)
        {
            _selectDocument?.Invoke(node.Id);
            return;
        }

        SelectLinkNode(node.Process, node.Id);
    }

    private IReadOnlyList<VModelEvidenceViewModel> BuildEvidenceDetails(VModelStationEvidence evidence)
    {
        var details = new List<VModelEvidenceViewModel>();
        foreach (var packageId in evidence.PackageIds)
        {
            var entry = _catalog.FirstOrDefault(candidate =>
                string.Equals(candidate.Package.Manifest.PackageId, packageId, StringComparison.Ordinal));
            if (entry is null)
            {
                continue;
            }

            var summary = _packages.First(package =>
                string.Equals(package.PackageId, packageId, StringComparison.Ordinal));
            details.Add(new VModelEvidenceViewModel(summary, entry.Processes.Count));
        }

        return details;
    }

    private IReadOnlyList<VModelDrillNodeViewModel> BuildDrillNodes(string process) =>
        [.. _graph.Nodes
            .Where(node => TraceProcessRules.EffectiveProcesses(node)
                .Contains(process, StringComparer.Ordinal))
            .OrderBy(node => node.Kind)
            .ThenBy(node => node.Id, StringComparer.OrdinalIgnoreCase)
            .Select(node => new VModelDrillNodeViewModel(node))];

    private void SelectStationByProcess(string process)
    {
        var station = Stations.FirstOrDefault(candidate => candidate.Process == process);
        if (station is not null)
        {
            SelectStation(station);
        }
        else
        {
            _selectProcess(process);
        }
    }

    private void SelectCoverageByPackage(string packageId)
    {
        var option = CoverageOptions.FirstOrDefault(candidate =>
            string.Equals(candidate.PackageId, packageId, StringComparison.Ordinal));
        if (option is not null)
        {
            SelectCoverage(option);
        }
    }

    private static Geometry CreatePolyline(IReadOnlyList<VModelPoint> points)
    {
        var geometry = new StreamGeometry();
        if (points.Count == 0)
        {
            return geometry;
        }

        using var context = geometry.Open();
        context.BeginFigure(new Point(points[0].X, points[0].Y), isFilled: false);
        foreach (var point in points.Skip(1))
        {
            context.LineTo(new Point(point.X, point.Y));
        }

        context.EndFigure(isClosed: false);
        return geometry;
    }

    internal static Geometry CreateLine(VModelPoint from, VModelPoint to) =>
        CreatePolyline([from, to]);

    private static Geometry CreateLines(IEnumerable<(VModelPoint From, VModelPoint To)> lines)
    {
        var geometry = new StreamGeometry();
        using var context = geometry.Open();
        foreach (var (from, to) in lines)
        {
            context.BeginFigure(new Point(from.X, from.Y), isFilled: false);
            context.LineTo(new Point(to.X, to.Y));
            context.EndFigure(isClosed: false);
        }

        return geometry;
    }

    private static Geometry CreateEdges(IEnumerable<(VModelLinkNode From, VModelLinkNode To)> edges)
    {
        var geometry = new StreamGeometry();
        using var context = geometry.Open();
        foreach (var (from, to) in edges)
        {
            var distance = Math.Max(30, Math.Abs(to.X - from.X) * 0.45);
            context.BeginFigure(new Point(from.X, from.Y), isFilled: false);
            context.CubicBezierTo(
                new Point(from.X + distance, from.Y),
                new Point(to.X - distance, to.Y),
                new Point(to.X, to.Y));
            context.EndFigure(isClosed: false);
        }

        return geometry;
    }

    private static string ShortPackageId(string packageId)
    {
        var value = packageId.StartsWith("EP-", StringComparison.Ordinal) ? packageId[3..] : packageId;
        return value.Length <= 16 ? value : value[..16] + "…";
    }
}

public sealed partial class VModelStationViewModel : ObservableObject
{
    private bool _isSelected;
    private bool _isHot;
    private bool _isCovered;
    private bool _isDimmed;
    private bool _isDimmedByCoverage;
    private double _x;
    private double _y;

    public VModelStationViewModel(
        VModelStation station,
        TraceProcessAssessment? assessment,
        VModelStationEvidence evidence,
        IReadOnlyList<VModelEvidenceViewModel> evidenceDetails,
        IReadOnlyList<VModelDrillNodeViewModel> nodes,
        Action<VModelStationViewModel> select)
    {
        Process = station.Process;
        Title = station.Title;
        Arm = station.Arm;
        PairProcess = station.CounterpartProcess;
        PairText = PairProcess is null ? "no counterpart" : $"verified by {PairProcess}";
        NodeCount = assessment?.NodeCount ?? 0;
        GapCount = assessment?.GapCount ?? 0;
        SuspectCount = assessment?.SuspectCount ?? 0;
        ErrorCount = assessment?.ErrorCount ?? 0;
        HasEvidence = evidence.HasEvidence;
        PackageIds = evidence.PackageIds;
        SharedCount = evidence.SharedCount;
        BaselineBadge = ShortBaseline(evidence.BaselineId);
        EvidenceDetails = evidenceDetails;
        Nodes = nodes;
        Findings = assessment?.Findings ?? [];
        State = !evidence.HasEvidence
            ? VModelStationState.NoEvidence
            : assessment?.Status switch
            {
                TraceAssessmentStatus.Blocked => VModelStationState.Blocked,
                TraceAssessmentStatus.InProgress => VModelStationState.Attention,
                TraceAssessmentStatus.Ready => VModelStationState.Ready,
                _ => VModelStationState.NoEvidence
            };
        SelectCommand = new RelayCommand(() => select(this));
    }

    public string Process { get; }
    public string Title { get; }
    public VModelArm Arm { get; }
    public string? PairProcess { get; }
    public string PairText { get; }
    public int NodeCount { get; }
    public int GapCount { get; }
    public int SuspectCount { get; }
    public int ErrorCount { get; }
    public bool HasEvidence { get; }
    public IReadOnlyList<string> PackageIds { get; }
    public int SharedCount { get; }
    public string BaselineBadge { get; }
    public bool HasBaseline => BaselineBadge.Length > 0;
    public IReadOnlyList<VModelEvidenceViewModel> EvidenceDetails { get; }
    public IReadOnlyList<VModelDrillNodeViewModel> Nodes { get; }
    public IReadOnlyList<TraceDiagnostic> Findings { get; }
    public VModelStationState State { get; }
    public IRelayCommand SelectCommand { get; }

    public bool IsReady => State == VModelStationState.Ready;
    public bool IsAttention => State == VModelStationState.Attention;
    public bool IsBlocked => State == VModelStationState.Blocked;
    public bool IsNoEvidence => State == VModelStationState.NoEvidence;
    public string StatusText => State switch
    {
        VModelStationState.Ready => "Ready",
        VModelStationState.Attention => "Attention",
        VModelStationState.Blocked => "Blocked",
        _ => "No evidence"
    };

    public string ItemText => $"{NodeCount} item(s)";
    public bool HasGaps => GapCount > 0;
    public string GapText => GapCount > 0 ? $"gap {GapCount}" : string.Empty;
    public bool HasShared => SharedCount > 0;
    public string SharedText => SharedCount > 0 ? $"shared ×{SharedCount}" : string.Empty;
    public string EvidenceChip => HasEvidence
        ? $"{ShortId(PackageIds[0])}{(PackageIds.Count > 1 ? $" +{PackageIds.Count - 1}" : string.Empty)} · {EvidenceDetails.FirstOrDefault()?.FileCountText ?? "0 file(s)"}"
        : "no evidence";
    public string EvidenceTip => HasEvidence
        ? string.Join(
            Environment.NewLine,
            EvidenceDetails.Select(detail => $"{detail.PackageId} · {detail.BaselineText} · {detail.StatusText}"))
        : "No assessment evidence package covers this process.";
    public string SummaryLine => $"{Process} · {Title} · {ItemText}";
    public string DetailSubtitle =>
        $"{ItemText}{GapTextSuffix} · pair {PairProcess ?? "—"} · {StatusText}";
    public string NodesText => Nodes.Count == 0
        ? "—"
        : string.Join(" / ", Nodes.Select(node => $"{node.Id} · {node.KindText}"));
    public string EvidenceText => PackageIds.Count == 0 ? "—" : string.Join(", ", PackageIds);
    public string FindingsText => Findings.Count == 0
        ? "None"
        : string.Join(" / ", Findings.Select(finding => $"{finding.Code} · {finding.NodeId}"));

    public double X
    {
        get => _x;
        set => SetProperty(ref _x, value);
    }

    public double Y
    {
        get => _y;
        set => SetProperty(ref _y, value);
    }

    public bool IsSelected
    {
        get => _isSelected;
        set => SetProperty(ref _isSelected, value);
    }

    public bool IsHot
    {
        get => _isHot;
        set => SetProperty(ref _isHot, value);
    }

    public bool IsCovered
    {
        get => _isCovered;
        set => SetProperty(ref _isCovered, value);
    }

    public bool IsDimmed
    {
        get => _isDimmed;
        set => SetProperty(ref _isDimmed, value);
    }

    public bool IsDimmedByCoverage
    {
        get => _isDimmedByCoverage;
        set => SetProperty(ref _isDimmedByCoverage, value);
    }

    private string GapTextSuffix => GapCount > 0 ? $" · {GapCount} gap(s)" : string.Empty;

    private static string ShortBaseline(string? baselineId) =>
        string.IsNullOrWhiteSpace(baselineId)
            ? string.Empty
            : baselineId.Length <= 16
                ? baselineId
                : $"BL-…{baselineId[^8..]}";

    internal static string ShortId(string value)
    {
        var text = value.StartsWith("EP-", StringComparison.Ordinal) ? value[3..] : value;
        return text.Length <= 16 ? text : text[..16] + "…";
    }
}

public sealed partial class VModelCoverageOptionViewModel : ObservableObject
{
    private bool _isActive;

    public VModelCoverageOptionViewModel(
        string? packageId,
        string label,
        Action<VModelCoverageOptionViewModel> select)
    {
        PackageId = packageId;
        Label = label;
        SelectCommand = new RelayCommand(() => select(this));
    }

    public string? PackageId { get; }
    public string Label { get; }
    public IRelayCommand SelectCommand { get; }

    public bool IsActive
    {
        get => _isActive;
        set => SetProperty(ref _isActive, value);
    }
}

public sealed class VModelMatrixColumnViewModel
{
    public VModelMatrixColumnViewModel(string packageId, string label, Action<string> select)
    {
        PackageId = packageId;
        Label = label;
        SelectCommand = new RelayCommand(() => select(packageId));
    }

    public string PackageId { get; }
    public string Label { get; }
    public IRelayCommand SelectCommand { get; }
}

public sealed class VModelMatrixCellViewModel
{
    public VModelMatrixCellViewModel(VModelMatrixCell cell, Action<string> select)
    {
        IsCovered = cell.IsCovered;
        Text = cell.IsCovered ? "✓" : "—";
        SelectCommand = new RelayCommand(() => select(cell.PackageId));
    }

    public bool IsCovered { get; }
    public string Text { get; }
    public IRelayCommand SelectCommand { get; }
}

public sealed class VModelMatrixRowViewModel
{
    public VModelMatrixRowViewModel(
        VModelMatrixRow row,
        Action<string> selectProcess,
        Action<string> selectPackage)
    {
        Process = row.Process;
        ProcessText = $"{row.Process} · {row.Title}";
        var covered = row.Cells.Any(cell => cell.IsCovered);
        Status = !covered
            ? VModelStationState.NoEvidence
            : row.Status switch
            {
                TraceAssessmentStatus.Ready => VModelStationState.Ready,
                TraceAssessmentStatus.InProgress => VModelStationState.Attention,
                TraceAssessmentStatus.Blocked => VModelStationState.Blocked,
                _ => VModelStationState.NoEvidence
            };
        StatusText = Status switch
        {
            VModelStationState.Ready => "Ready",
            VModelStationState.Attention => "Attention",
            VModelStationState.Blocked => "Blocked",
            _ => "No evidence"
        };
        NodeCount = row.NodeCount;
        BaselineText = string.IsNullOrWhiteSpace(row.BaselineId)
            ? "—"
            : row.BaselineId.Length <= 16
                ? row.BaselineId
                : $"BL-…{row.BaselineId[^8..]}";
        GapText = row.GapCount > 0 ? row.GapCount.ToString() : "—";
        HasGaps = row.GapCount > 0;
        Cells = [.. row.Cells.Select(cell => new VModelMatrixCellViewModel(cell, selectPackage))];
        SelectCommand = new RelayCommand(() => selectProcess(row.Process));
    }

    public string Process { get; }
    public string ProcessText { get; }
    public VModelStationState Status { get; }
    public string StatusText { get; }
    public int NodeCount { get; }
    public string NodeText => NodeCount.ToString();
    public string BaselineText { get; }
    public string GapText { get; }
    public bool HasGaps { get; }
    public bool IsReady => Status == VModelStationState.Ready;
    public bool IsAttention => Status == VModelStationState.Attention;
    public bool IsBlocked => Status == VModelStationState.Blocked;
    public bool IsNoEvidence => Status == VModelStationState.NoEvidence;
    public IReadOnlyList<VModelMatrixCellViewModel> Cells { get; }
    public IRelayCommand SelectCommand { get; }
}

public sealed partial class VModelDrillRowViewModel : ObservableObject
{
    private bool _isOpen;

    public VModelDrillRowViewModel(VModelStationViewModel station, TraceProcessAssessment? assessment)
    {
        Process = station.Process;
        ProcessText = $"{station.Process} · {station.Title}";
        ItemText = station.ItemText;
        State = station.State;
        StatusText = station.StatusText;
        EvidenceText = station.EvidenceText;
        HasEvidence = station.HasEvidence;
        Nodes = station.Nodes;
        Evidence = station.EvidenceDetails;
        Findings = [.. station.Findings.Select(finding => new VModelFindingViewModel(
            $"{finding.Code} · {finding.NodeId ?? "unassigned"} · {finding.Message}"))];
        Reason = assessment?.Reason ?? "No assessment for this process.";
        ToggleCommand = new RelayCommand(() => IsOpen = !IsOpen);
    }

    public string Process { get; }
    public string ProcessText { get; }
    public string ItemText { get; }
    public VModelStationState State { get; }
    public string StatusText { get; }
    public string EvidenceText { get; }
    public bool HasEvidence { get; }
    public IReadOnlyList<VModelDrillNodeViewModel> Nodes { get; }
    public IReadOnlyList<VModelEvidenceViewModel> Evidence { get; }
    public IReadOnlyList<VModelFindingViewModel> Findings { get; }
    public bool HasFindings => Findings.Count > 0;
    public string Reason { get; }
    public IRelayCommand ToggleCommand { get; }
    public bool IsReady => State == VModelStationState.Ready;
    public bool IsAttention => State == VModelStationState.Attention;
    public bool IsBlocked => State == VModelStationState.Blocked;
    public bool IsNoEvidence => State == VModelStationState.NoEvidence;

    public bool IsOpen
    {
        get => _isOpen;
        set => SetProperty(ref _isOpen, value);
    }
}

public sealed class VModelDrillNodeViewModel
{
    public VModelDrillNodeViewModel(TraceNode node)
    {
        Id = node.Id;
        KindText = TraceNodeViewModel.FormatKind(node.Kind);
        Title = node.DisplayTitle;
        RevisionText = $"rev {TraceNodeViewModel.ShortRevision(node.Revision)}";
    }

    public string Id { get; }
    public string KindText { get; }
    public string Title { get; }
    public string RevisionText { get; }
}

public sealed class VModelFindingViewModel
{
    public VModelFindingViewModel(string text)
    {
        Text = text;
    }

    public string Text { get; }
}

public sealed class VModelEvidenceViewModel
{
    public VModelEvidenceViewModel(VModelEvidenceSummary summary, int processCount)
    {
        PackageId = summary.PackageId;
        CreatedText = summary.CreatedAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm");
        RevisionText = $"rev {TraceNodeViewModel.ShortRevision(summary.SourceRevision)}";
        BaselineText = summary.BaselineId ?? "no baseline";
        BaselineHashText = string.IsNullOrWhiteSpace(summary.BaselineHash)
            ? string.Empty
            : $"hash {summary.BaselineHash[..Math.Min(8, summary.BaselineHash.Length)]}";
        StatusText = summary.Status.ToString();
        ProcessCountText = $"{processCount} process(es)";
        FileText = summary.Files.Count == 0
            ? $"{summary.FileCount} file(s)"
            : string.Join(" · ", summary.Files.Select(file =>
                $"{file.Name} {file.Sha256[..Math.Min(12, file.Sha256.Length)]}"));
        FileCountText = $"{summary.FileCount} file(s)";
        Subtitle = $"{CreatedText} · {RevisionText} · {BaselineText} · {StatusText}";
    }

    public string PackageId { get; }
    public string CreatedText { get; }
    public string RevisionText { get; }
    public string BaselineText { get; }
    public string BaselineHashText { get; }
    public string StatusText { get; }
    public string ProcessCountText { get; }
    public string FileText { get; }
    public string FileCountText { get; }
    public string Subtitle { get; }
}

public sealed partial class VModelLinkNodeViewModel : ObservableObject
{
    private bool _isHot;

    public VModelLinkNodeViewModel(
        VModelLinkNode node,
        VModelStationState state,
        Action select,
        bool isFocused = false,
        TraceImpactNodeState impact = TraceImpactNodeState.None)
    {
        Id = node.Id;
        KindText = TraceNodeViewModel.FormatKind(node.Kind);
        Process = node.Process;
        X = node.X - VModelLinkLayout.NodeWidth / 2;
        Y = node.Y - VModelLinkLayout.NodeHeight / 2;
        State = state;
        IsFocused = isFocused;
        ImpactState = impact;
        SelectCommand = new RelayCommand(select);
    }

    public string Id { get; }
    public string KindText { get; }
    public string Process { get; }
    public double X { get; }
    public double Y { get; }
    public VModelStationState State { get; }
    public bool IsFocused { get; }
    public TraceImpactNodeState ImpactState { get; }
    public bool IsReady => State == VModelStationState.Ready;
    public bool IsAttention => State == VModelStationState.Attention;
    public bool IsBlocked => State == VModelStationState.Blocked;
    public bool IsNoEvidence => State == VModelStationState.NoEvidence;
    public bool IsImpacted => ImpactState != TraceImpactNodeState.None;
    public bool IsImpactChanged => ImpactState == TraceImpactNodeState.Changed;
    public bool IsImpactAdded => ImpactState == TraceImpactNodeState.Added;
    public bool IsImpactRemoved => ImpactState == TraceImpactNodeState.Removed;
    public bool IsImpactAffected => ImpactState == TraceImpactNodeState.Affected;
    public bool IsImpactSuspect => ImpactState == TraceImpactNodeState.Suspect;
    public string ImpactText => ImpactState == TraceImpactNodeState.None
        ? Process
        : $"{Process} · {ImpactState.ToString().ToLowerInvariant()}";
    public IRelayCommand SelectCommand { get; }

    public bool IsHot
    {
        get => _isHot;
        set => SetProperty(ref _isHot, value);
    }
}

/// <summary>One chip in the link graph toolbar: a relation kind or a link status.</summary>
public sealed partial class VModelLinkToggleViewModel : ObservableObject
{    private readonly Action _changed;
    private bool _isOn = true;

    public VModelLinkToggleViewModel(object key, string label, Action changed)
    {
        Key = key;
        Label = label;
        _changed = changed;
    }

    public object Key { get; }

    public string Label { get; }

    public bool IsOn
    {
        get => _isOn;
        set
        {
            if (SetProperty(ref _isOn, value))
            {
                _changed();
            }
        }
    }
}

/// <summary>
/// A work product or a controlled document on the knowledge graph. Gaps drive the
/// border colour; nothing is sorted into "good" and "bad" beyond the flags.
/// </summary>
public sealed partial class TraceKnowledgeNodeViewModel : ObservableObject
{
    private bool _isSelected;

    public TraceKnowledgeNodeViewModel(
        TraceKnowledgeNode node,
        Action<TraceKnowledgeNodeViewModel> select,
        bool isSelected = false)
    {
        Id = node.Id;
        Key = node.Key;
        Label = node.Label;
        Process = node.Process;
        X = node.X;
        Y = node.Y;
        IsDocument = node.Type == TraceKnowledgeNodeType.Document;
        KindText = IsDocument ? "document" : TraceNodeViewModel.FormatKind(node.ItemKind);
        HasGap = node.IsGap;
        GapText = node.GapText;
        Detail = $"{node.Process} · {KindText} · {node.Degree} link(s)" +
                 (node.IsGap ? $" · {node.GapText.Replace('_', ' ')}" : string.Empty);
        _isSelected = isSelected;
        SelectCommand = new RelayCommand(() => select(this));
    }

    public string Id { get; }
    public string Key { get; }
    public string Label { get; }
    public string Process { get; }
    public string KindText { get; }
    public string Detail { get; }
    public double X { get; }
    public double Y { get; }
    public bool IsDocument { get; }
    public bool HasGap { get; }
    public string GapText { get; }
    public IRelayCommand SelectCommand { get; }

    public bool IsSelected
    {
        get => _isSelected;
        set => SetProperty(ref _isSelected, value);
    }
}

/// <summary>A process swimlane: its label, vertical position and node count.</summary>
public sealed class TraceKnowledgeLaneViewModel
{
    public TraceKnowledgeLaneViewModel(TraceKnowledgeLane lane)
    {
        Process = lane.Process;
        Group = lane.Group;
        Y = lane.Y;
        Height = lane.Height;
        CountText = lane.NodeCount == 1 ? "1 node" : $"{lane.NodeCount} nodes";
        IsDocumentLane = lane.IsDocumentLane;
    }

    public string Process { get; }
    public string Group { get; }
    public double Y { get; }
    public double Height { get; }
    public string CountText { get; }
    public bool IsDocumentLane { get; }
}

/// <summary>One type bubble on the galaxy map: label, box and node count.</summary>
public sealed class TraceGalaxyClusterViewModel
{
    public TraceGalaxyClusterViewModel(TraceGalaxyCluster cluster)
    {
        Key = cluster.Key;
        Label = cluster.Label;
        X = cluster.X;
        Y = cluster.Y;
        Width = cluster.Width;
        Height = cluster.Height;
        Count = cluster.Count;
        CountText = cluster.CountText;
        IsDocument = cluster.IsDocument;
        Detail = $"{cluster.Label} · {cluster.CountText}";
    }

    public string Key { get; }
    public string Label { get; }
    public double X { get; }
    public double Y { get; }
    public double Width { get; }
    public double Height { get; }
    public int Count { get; }
    public string CountText { get; }
    public bool IsDocument { get; }
    public string Detail { get; }
}

/// <summary>
/// One type chip on the galaxy toolbar. Clicking a chip shows that type alone;
/// clicking it again goes back to every type.
/// </summary>
public sealed class TraceGalaxyTypeViewModel : ObservableObject
{
    private bool _isOn;

    public TraceGalaxyTypeViewModel(TraceGalaxyType type, Action<string?> select, bool isOn = false)
    {
        Key = type.Key;
        Label = type.Label;
        Text = $"{type.Label} ({type.Count})";
        Count = type.Count;
        IsDocument = type.IsDocument;
        _isOn = isOn;
        SelectCommand = new RelayCommand(() => select(_isOn ? null : Key));
    }

    public string Key { get; }
    public string Label { get; }
    public string Text { get; }
    public int Count { get; }
    public bool IsDocument { get; }
    public IRelayCommand SelectCommand { get; }

    public bool IsOn
    {
        get => _isOn;
        set => SetProperty(ref _isOn, value);
    }
}
