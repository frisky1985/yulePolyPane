namespace PolyPane.Core.Models;

public sealed class AppSettings
{
    public int Layout { get; set; } = 4;
    public string Theme { get; set; } = "System";
    public bool ShowHidden { get; set; }
    public bool ConfirmDelete { get; set; } = true;
    public bool ProcessView { get; set; }
    public string AssuranceView { get; set; } = "VModel";
    public string ProcessRoot { get; set; } = string.Empty;
    public double TwoPaneColumnRatio { get; set; } = 0.5;
    public double FourPaneColumnRatio { get; set; } = 0.5;
    public double FourPaneRowRatio { get; set; } = 0.5;
    public double TraceSplitRatio { get; set; } = 0.38;
    public bool AiPanelPinned { get; set; }

    /// <summary>Process groups the user left open in the Processes panel.</summary>
    public List<string> ExpandedProcessGroups { get; set; } = [];
    public List<FavoriteItem> Favorites { get; set; } = [];
    public List<PaneSettings> Panes { get; set; } = [];
}

public sealed class PaneSettings
{
    public List<TabSettings> Tabs { get; set; } = [];
    public int SelectedTabIndex { get; set; }
    public string SortBy { get; set; } = "Name";
    public bool SortDescending { get; set; }
}

public sealed class TabSettings
{
    public string Path { get; set; } = string.Empty;
}

public sealed record FavoriteItem(string Name, string Path);
