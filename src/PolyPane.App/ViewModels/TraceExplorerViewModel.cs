using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PolyPane.Core.Traceability;

namespace PolyPane.App.ViewModels;

public sealed partial class TraceExplorerViewModel : ObservableObject
{
    private static readonly HashSet<TraceDiagnosticCode> GapCodes =
    [
        TraceDiagnosticCode.MissingAllocation,
        TraceDiagnosticCode.MissingImplementation,
        TraceDiagnosticCode.MissingVerification,
        TraceDiagnosticCode.IsolatedNode
    ];

    private readonly Func<string> _getActivePath;
    private readonly Func<string, Task> _openSource;
    private readonly Action<string> _reportStatus;
    private readonly Dictionary<string, TraceNodeViewModel> _nodesById = new(StringComparer.Ordinal);
    private TraceGraph _graph = TraceGraph.Empty;
    private string _scannedRoot = string.Empty;
    private string _lastSavedRevision = string.Empty;
    private CancellationTokenSource? _scanCancellation;
    private TraceNodeViewModel? _selectedNode;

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

    public TraceExplorerViewModel(
        Func<string> getActivePath,
        Func<string, Task> openSource,
        Action<string> reportStatus)
    {
        _getActivePath = getActivePath;
        _openSource = openSource;
        _reportStatus = reportStatus;
    }

    public ObservableCollection<ProcessGroupViewModel> Groups { get; } = [];
    public ObservableCollection<TraceLinkViewModel> Upstream { get; } = [];
    public ObservableCollection<TraceLinkViewModel> Downstream { get; } = [];
    public ObservableCollection<TraceDiagnosticViewModel> SelectionGaps { get; } = [];
    public ObservableCollection<TraceDiagnosticViewModel> Diagnostics { get; } = [];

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
        previousCancellation?.Cancel();
        previousCancellation?.Dispose();
        IsScanning = true;
        StatusText = "Scanning...";

        try
        {
            ProjectPath = rootPath;
            var scan = await new MarkdownTraceScanner().ScanAsync(rootPath, cancellation.Token);
            cancellation.Token.ThrowIfCancellationRequested();

            var graph = TraceGraphBuilder.Build(scan);
            if (!_graph.IsEmpty && string.Equals(_scannedRoot, scan.RootPath, PathComparison))
            {
                graph = TraceReconciler.Reconcile(_graph, graph);
            }

            ApplyGraph(graph);
            _scannedRoot = scan.RootPath;
            RevisionText = $"Revision {TraceNodeViewModel.ShortRevision(scan.Revision)}";
            await SaveSnapshotAsync(graph, scan.Revision, cancellation.Token);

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
            }

            cancellation.Dispose();
        }
    }

    [RelayCommand]
    private Task RescanAsync() => ScanAsync(_getActivePath());

    [RelayCommand]
    private async Task SyncFeishuAsync()
    {
        var root = _scannedRoot.Length > 0 ? _scannedRoot : _getActivePath();
        if (string.IsNullOrWhiteSpace(root))
        {
            _reportStatus("Open a folder before syncing Feishu.");
            return;
        }

        var configPath = FeishuProjectConfigStore.GetConfigPath(root);
        if (!File.Exists(configPath))
        {
            StatusText = $"No Feishu config at {configPath}.";
            _reportStatus(StatusText);
            return;
        }

        IsScanning = true;
        StatusText = "Syncing Feishu...";
        try
        {
            var config = await FeishuProjectConfigStore.LoadAsync(configPath);
            IFeishuSecretStore secrets;
            if (OperatingSystem.IsWindows())
            {
                secrets = new DpapiFeishuSecretStore();
            }
            else
            {
                secrets = new UnsupportedFeishuSecretStore();
            }

            using var client = FeishuApiClient.CreateDefault();
            var importer = new FeishuTraceImporter(client, secrets);
            var result = await importer.ImportAsync(config);
            var remote = TraceGraphBuilder.Build(result.Scan);
            ApplyGraph(_graph.IsEmpty ? remote : TraceGraphMerger.Merge(_graph, remote));
            StatusText = $"Feishu sync: {remote.Nodes.Count} item(s), {remote.Relations.Count} link(s) from {result.TableCount} table(s).";
            _reportStatus(StatusText);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
                                             or InvalidOperationException or PlatformNotSupportedException
                                             or System.Text.Json.JsonException or FeishuApiException)
        {
            StatusText = $"Feishu sync failed: {exception.Message}";
            _reportStatus(StatusText);
        }
        finally
        {
            IsScanning = false;
        }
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

    private void SelectDiagnostic(TraceDiagnosticViewModel diagnostic)
    {
        if (diagnostic?.NodeId is not null && _nodesById.TryGetValue(TraceIdentity.CreateKey(diagnostic.NodeId), out var node))
        {
            SelectNode(node);
        }
    }

    private void ApplyGraph(TraceGraph graph)
    {
        var previousSelectionId = _selectedNode?.Id;
        _graph = graph;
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
                var viewModel = new TraceNodeViewModel(node, SelectNode, gaps);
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
                byProcess[process] = members;
            }
        }

        var unassigned = nodes
            .Where(node => node.Node.Processes.Count == 0)
            .OrderBy(node => node.Node.Kind)
            .ThenBy(node => node.Id, StringComparer.OrdinalIgnoreCase)
            .ToList();

        foreach (var process in TraceProcessValues.All)
        {
            if (byProcess.TryGetValue(process, out var members))
            {
                Groups.Add(new ProcessGroupViewModel(process, members));
            }
        }

        if (unassigned.Count > 0)
        {
            Groups.Add(new ProcessGroupViewModel("Unassigned", unassigned));
        }

        var gapTotal = graph.Diagnostics.Count(diagnostic => IsGap(diagnostic.Code));
        var suspectTotal = graph.Diagnostics.Count(diagnostic => diagnostic.Code == TraceDiagnosticCode.SuspectRelation);
        var dataIssues = graph.Diagnostics.Count(diagnostic =>
            diagnostic.Severity == TraceDiagnosticSeverity.Error && !IsGap(diagnostic.Code));
        SummaryText = graph.IsEmpty
            ? "No trace items in this folder."
            : $"{graph.Nodes.Count} items · {graph.Relations.Count} links · {gapTotal} gaps · {suspectTotal} suspect · {dataIssues} data issue(s)";
        IsEmpty = graph.IsEmpty;
        OnPropertyChanged(nameof(HasNodes));

        LoadDiagnostics(graph);

        TraceNodeViewModel? selection = null;
        if (previousSelectionId is not null)
        {
            _nodesById.TryGetValue(TraceIdentity.CreateKey(previousSelectionId), out selection);
        }

        selection ??= Groups.SelectMany(group => group.Nodes).FirstOrDefault();
        SelectNode(selection);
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

    private void SelectNode(TraceNodeViewModel? node)
    {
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
            OnPropertyChanged(nameof(SelectedNode));
            OpenSourceCommand.NotifyCanExecuteChanged();
            return;
        }

        if (_selectedNode is not null && !ReferenceEquals(_selectedNode, node))
        {
            _selectedNode.IsSelected = false;
        }

        _selectedNode = node;
        node.IsSelected = true;
        HasSelection = true;
        SelectionTitle = $"{node.Id} · {node.Title}";
        SelectionKind = $"{node.KindText} · {node.ProcessText}";
        SelectionDetails = $"{node.SourceText} · revision {node.RevisionText}";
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
        OnPropertyChanged(nameof(SelectedNode));
        OpenSourceCommand.NotifyCanExecuteChanged();
    }

    private void FillLinks(ObservableCollection<TraceLinkViewModel> target, IReadOnlyList<TracePath> paths, bool upstream)
    {
        target.Clear();
        foreach (var path in paths)
        {
            var node = upstream ? path.Start : path.End;
            if (_nodesById.TryGetValue(TraceIdentity.CreateKey(node.Id), out var viewModel))
            {
                target.Add(new TraceLinkViewModel(path, viewModel, SelectNode));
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

    private static bool IsGap(TraceDiagnosticCode code) => GapCodes.Contains(code);

    private static StringComparison PathComparison => OperatingSystem.IsWindows()
        ? StringComparison.OrdinalIgnoreCase
        : StringComparison.Ordinal;
}

public sealed class ProcessGroupViewModel
{
    public ProcessGroupViewModel(string name, IReadOnlyList<TraceNodeViewModel> nodes)
    {
        Name = name;
        Nodes = [.. nodes];
        GapCount = nodes.Sum(node => node.GapCount);
    }

    public string Name { get; }
    public IReadOnlyList<TraceNodeViewModel> Nodes { get; }
    public int GapCount { get; }
    public bool HasGaps => GapCount > 0;
    public string Header => HasGaps ? $"{Name}  ({Nodes.Count}) · {GapCount} gap(s)" : $"{Name}  ({Nodes.Count})";
}

public sealed partial class TraceNodeViewModel : ObservableObject
{
    private readonly Action<TraceNodeViewModel> _select;
    private bool _isSelected;

    public TraceNodeViewModel(TraceNode node, Action<TraceNodeViewModel> select, int gapCount)
    {
        Node = node;
        _select = select;
        GapCount = gapCount;
        SelectCommand = new RelayCommand(() => _select(this));
    }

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

public sealed class TraceLinkViewModel
{
    public TraceLinkViewModel(TracePath path, TraceNodeViewModel target, Action<TraceNodeViewModel> select)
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
        PathText = path.Describe();
    }

    public TracePath Path { get; }
    public TraceNodeViewModel Target { get; }
    public string LinkText { get; }
    public string TargetId => Target.Id;
    public string TargetTitle => Target.Title;
    public string StatusText { get; }
    public bool IsSuspect { get; }
    public string PathText { get; }
    public IRelayCommand SelectCommand { get; }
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
