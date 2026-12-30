using System.ComponentModel;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using PolyPane.App.Models;
using PolyPane.App.ViewModels;

namespace PolyPane.App.Views;

public sealed partial class FilePaneView : UserControl
{
    private static readonly DataFormat<string> PaneDragFormat = DataFormat.CreateStringApplicationFormat("PolyPane.PanePaths");
    private FilePaneViewModel? _viewModel;
    private TabViewModel? _observedTab;
    private FileItemViewModel? _dragCandidate;
    private PointerPressedEventArgs? _dragPress;
    private Point _dragStart;
    private bool _dragging;

    public FilePaneView()
    {
        InitializeComponent();
        AddHandler(PointerPressedEvent, OnPanePointerPressed, RoutingStrategies.Tunnel);
        DataContextChanged += OnDataContextChanged;
    }

    public void FocusAddress()
    {
        AddressBox.Focus();
        AddressBox.SelectAll();
    }

    public void FocusFilter()
    {
        FilterBox.Focus();
        FilterBox.SelectAll();
    }

    public void FocusFiles() => FileGrid.Focus();

    public async Task CopySelectedPathsAsync()
    {
        if (_viewModel is null)
        {
            return;
        }

        var paths = _viewModel.SelectedTab.SelectedPaths;
        if (paths.Count == 0)
        {
            _viewModel.Workspace.ReportStatus("Nothing selected to copy.");
            return;
        }

        if (TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard)
        {
            var text = new DataTransfer();
            text.Add(DataTransferItem.CreateText(string.Join(Environment.NewLine, paths)));
            await clipboard.SetDataAsync(text);
            _viewModel.Workspace.ReportStatus($"Copied {paths.Count} path(s).");
        }
    }

    private async void OnCopyPathsClick(object? sender, RoutedEventArgs e) => await CopySelectedPathsAsync();

    private void OnFilterKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape || _viewModel is null)
        {
            return;
        }

        _viewModel.SelectedTab.FilterText = string.Empty;
        FileGrid.Focus();
        e.Handled = true;
    }

    private void OnDataContextChanged(object? sender, EventArgs e)
    {
        if (_viewModel is not null)
        {
            _viewModel.PropertyChanged -= OnPanePropertyChanged;
        }

        ObserveTab(null);
        _viewModel = DataContext as FilePaneViewModel;
        if (FileGrid.ContextMenu is not null)
        {
            FileGrid.ContextMenu.DataContext = DataContext;
        }

        if (_viewModel is not null)
        {
            _viewModel.PropertyChanged += OnPanePropertyChanged;
            ObserveTab(_viewModel.SelectedTab);
        }

        UpdateColumns();
    }

    private void OnPanePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(FilePaneViewModel.SelectedTab))
        {
            ObserveTab(_viewModel?.SelectedTab);
            UpdateColumns();
        }
    }

    private void ObserveTab(TabViewModel? tab)
    {
        if (_observedTab is not null)
        {
            _observedTab.PropertyChanged -= OnTabPropertyChanged;
            _observedTab.SelectionRequested -= OnSelectionRequested;
        }

        _observedTab = tab;
        if (_observedTab is not null)
        {
            _observedTab.PropertyChanged += OnTabPropertyChanged;
            _observedTab.SelectionRequested += OnSelectionRequested;
        }
    }

    private void OnTabPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(TabViewModel.IsSearchResults) or nameof(TabViewModel.SortBy) or nameof(TabViewModel.SortDescending))
        {
            UpdateColumns();
        }
    }

    private void UpdateColumns()
    {
        var tab = _viewModel?.SelectedTab;
        FileGrid.Columns[0].Header = HeaderWithSort("Name", "Name", tab);
        FileGrid.Columns[1].Header = HeaderWithSort("Size", "Size", tab);
        FileGrid.Columns[2].Header = HeaderWithSort("Modified", "Modified", tab);
        FileGrid.Columns[3].Header = HeaderWithSort("Type", "Type", tab);
        FileGrid.Columns[4].IsVisible = tab?.IsSearchResults == true;
    }

    private void OnFileGridSizeChanged(object? sender, SizeChangedEventArgs e)
    {
        FileGrid.Columns[3].IsVisible = e.NewSize.Width >= 560;
        FileGrid.Columns[2].IsVisible = e.NewSize.Width >= 430;
    }

    private static string HeaderWithSort(string title, string sortBy, TabViewModel? tab) =>
        tab?.SortBy == sortBy ? $"{title} {(tab.SortDescending ? "▼" : "▲")}" : title;

    private void OnSelectionRequested(IReadOnlyList<FileItemViewModel> items)
    {
        FileGrid.SelectedItems.Clear();
        foreach (var item in items)
        {
            FileGrid.SelectedItems.Add(item);
        }

        if (items.Count > 0)
        {
            FileGrid.ScrollIntoView(items[0], FileGrid.Columns[0]);
        }
    }

    private void OnSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        _viewModel?.SelectedTab.SetSelection(FileGrid.SelectedItems.Cast<FileItemViewModel>());
    }

    private void OnDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (_viewModel is null || FindItem(e.Source as Visual) is not { } item)
        {
            return;
        }

        e.Handled = true;
        _ = _viewModel.SelectedTab.OpenAsync(item);
    }

    private void OnSorting(object? sender, DataGridColumnEventArgs e)
    {
        var sortBy = e.Column.SortMemberPath switch
        {
            "Name" => "Name",
            "Size" => "Size",
            "Modified" => "Modified",
            "TypeText" => "Type",
            _ => null
        };
        if (_viewModel is null || sortBy is null)
        {
            e.Handled = true;
            return;
        }

        e.Handled = true;
        _viewModel.SelectedTab.SetSort(sortBy);
        UpdateColumns();
    }

    private void OnAddressKeyDown(object? sender, KeyEventArgs e)
    {
        if (_viewModel is null)
        {
            return;
        }

        if (e.Key == Key.Enter)
        {
            _ = _viewModel.NavigateFromAddressCommand.ExecuteAsync(null);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            _viewModel.SelectedTab.AddressBarText = _viewModel.SelectedTab.CurrentPath;
            FileGrid.Focus();
            e.Handled = true;
        }
    }

    private void OnPanePointerPressed(object? sender, PointerPressedEventArgs e)
    {
        _viewModel?.ActivateCommand.Execute(null);
    }

    private void OnFileGridPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        _viewModel?.ActivateCommand.Execute(null);
        _dragCandidate = FindItem(e.Source as Visual);
        if (_viewModel is not null && _dragCandidate is not null &&
            e.GetCurrentPoint(FileGrid).Properties.IsRightButtonPressed &&
            !_viewModel.SelectedTab.SelectedItems.Contains(_dragCandidate))
        {
            FileGrid.SelectedItems.Clear();
            FileGrid.SelectedItems.Add(_dragCandidate);
        }

        _dragStart = e.GetPosition(FileGrid);
        _dragPress = e;
    }

    private async void OnFileGridPointerMoved(object? sender, PointerEventArgs e)
    {
        if (_viewModel is null || _dragging || _dragCandidate is null || _dragPress is null)
        {
            return;
        }

        var point = e.GetCurrentPoint(FileGrid);
        if (!point.Properties.IsLeftButtonPressed)
        {
            _dragCandidate = null;
            _dragPress = null;
            return;
        }

        var delta = point.Position - _dragStart;
        if (Math.Abs(delta.X) < 5 && Math.Abs(delta.Y) < 5)
        {
            return;
        }

        if (!_viewModel.SelectedTab.SelectedItems.Contains(_dragCandidate))
        {
            _dragCandidate = null;
            return;
        }

        var payload = _viewModel.CreateDragPayload();
        if (payload.Paths.Count == 0)
        {
            return;
        }

        _dragging = true;
        try
        {
            var data = new DataTransfer();
            data.Add(DataTransferItem.Create(PaneDragFormat, JsonSerializer.Serialize(payload)));
            await DragDrop.DoDragDropAsync(_dragPress, data, DragDropEffects.Copy | DragDropEffects.Move);
        }
        catch (Exception ex)
        {
            _viewModel.Workspace.ReportError($"Drag and drop could not be started: {ex.Message}");
        }
        finally
        {
            _dragging = false;
            _dragCandidate = null;
            _dragPress = null;
        }
    }

    private void OnDragOver(object? sender, DragEventArgs e)
    {
        if (e.DataTransfer.Contains(PaneDragFormat))
        {
            e.DragEffects = e.KeyModifiers.HasFlag(KeyModifiers.Control) ? DragDropEffects.Copy : DragDropEffects.Move;
        }
        else if (e.DataTransfer.Contains(DataFormat.File))
        {
            e.DragEffects = DragDropEffects.Copy;
        }
        else
        {
            e.DragEffects = DragDropEffects.None;
        }

        e.Handled = true;
    }

    private async void OnDrop(object? sender, DragEventArgs e)
    {
        if (_viewModel is null)
        {
            return;
        }

        _viewModel.ActivateCommand.Execute(null);
        e.Handled = true;
        try
        {
            var serializedPayload = e.DataTransfer.TryGetValue(PaneDragFormat);
            if (serializedPayload is not null)
            {
                var payload = JsonSerializer.Deserialize<PaneDragPayload>(serializedPayload);
                if (payload is not null)
                {
                    var copy = e.KeyModifiers.HasFlag(KeyModifiers.Control);
                    await _viewModel.AcceptPaneDropAsync(payload, copy);
                }

                return;
            }

            var paths = e.DataTransfer.TryGetFiles()?
                .Select(item => item.Path)
                .Where(path => path.IsFile)
                .Select(path => path.LocalPath)
                .Where(path => !string.IsNullOrWhiteSpace(path))
                .Distinct()
                .ToArray() ?? [];
            await _viewModel.ImportFilesAsync(paths);
        }
        catch (Exception ex)
        {
            _viewModel.Workspace.ReportError($"Dropped items could not be processed: {ex.Message}");
        }
    }

    private static FileItemViewModel? FindItem(Visual? visual)
    {
        for (var current = visual; current is not null; current = current.GetVisualParent())
        {
            if (current is DataGridRow row)
            {
                return row.DataContext as FileItemViewModel;
            }
        }

        return null;
    }
}
