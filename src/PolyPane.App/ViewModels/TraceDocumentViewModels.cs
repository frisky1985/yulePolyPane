using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PolyPane.Core.Traceability;

namespace PolyPane.App.ViewModels;

/// <summary>
/// One end of a body-text reference, shown in the selected item panel. Incoming
/// entries point at the prose owner, outgoing entries point at the referenced item.
/// </summary>
public sealed class TraceReferenceViewModel
{
    public TraceReferenceViewModel(
        TraceInlineReference reference,
        bool incoming,
        Action<string>? select,
        Action<TraceReferenceViewModel>? remove = null)
    {
        Reference = reference;
        Direction = incoming ? "referenced by" : "refers to";
        var counterpart = incoming ? reference.OwnerId : reference.TargetId;
        CounterpartId = counterpart ?? "document";
        Label = reference.Label;
        SourceText = reference.Source.DisplayName;
        IsNavigable = counterpart is not null;
        if (counterpart is not null && select is not null)
        {
            SelectCommand = new RelayCommand(() => select(counterpart));
        }

        if (remove is not null)
        {
            RemoveCommand = new RelayCommand(() => remove(this));
        }
    }

    public TraceInlineReference Reference { get; }
    public string Direction { get; }
    public string CounterpartId { get; }
    public string Label { get; }
    public string SourceText { get; }
    public bool IsNavigable { get; }
    public IRelayCommand? SelectCommand { get; }
    public IRelayCommand? RemoveCommand { get; }
}

/// <summary>A run of plain text or a clickable reference inside one document line.</summary>
public sealed class DocumentSegmentViewModel
{
    public DocumentSegmentViewModel(string text, string? targetId, Action<string>? select)
    {
        Text = text;
        TargetId = targetId;
        IsReference = targetId is not null;
        if (targetId is not null && select is not null)
        {
            SelectCommand = new RelayCommand(() => select(targetId));
        }
    }

    public string Text { get; }
    public string? TargetId { get; }
    public bool IsReference { get; }
    public IRelayCommand? SelectCommand { get; }
}

public sealed class TraceImportItemViewModel
{
    public TraceImportItemViewModel(TraceImportItem item)
    {
        Id = item.Id;
        Title = item.Title.Length > 0 ? item.Title : item.Id;
        KindText = TraceNodeViewModel.FormatKind(item.Kind);
    }

    public string Id { get; }
    public string Title { get; }
    public string KindText { get; }
}

/// <summary>One review note from a Word import, labelled for the checklist panel.</summary>
public sealed class TraceImportChecklistEntryViewModel
{
    public TraceImportChecklistEntryViewModel(TraceImportChecklistEntry entry)
    {
        CodeText = entry.Code switch
        {
            TraceImportChecklistCode.UnmappedParagraph => "UNMAPPED",
            TraceImportChecklistCode.LostNumbering => "NUMBERING",
            TraceImportChecklistCode.DuplicateIdentifier => "DUPLICATE ID",
            TraceImportChecklistCode.MissingIdentifier => "MISSING ID",
            TraceImportChecklistCode.UnknownKind => "KIND",
            TraceImportChecklistCode.UnknownStatus => "STATUS",
            TraceImportChecklistCode.UnknownVerification => "VERIFY METHOD",
            TraceImportChecklistCode.UnknownResult => "TEST RESULT",
            TraceImportChecklistCode.SkippedImage => "IMAGE",
            TraceImportChecklistCode.SkippedEmptyParagraph => "EMPTY",
            TraceImportChecklistCode.SkippedEmptyRow => "EMPTY ROW",
            TraceImportChecklistCode.UnsupportedTable => "TABLE",
            TraceImportChecklistCode.FlattenedMergedCells => "MERGED",
            TraceImportChecklistCode.SkippedMetadataRow => "METADATA",
            TraceImportChecklistCode.UnknownLinkTarget => "LINK TARGET",
            TraceImportChecklistCode.UnmappedLinkRelation => "LINK RULE",
            TraceImportChecklistCode.ExportedCopy => "EXPORT COPY",
            TraceImportChecklistCode.DiffAdded => "DIFF NEW",
            TraceImportChecklistCode.DiffChanged => "DIFF CHANGE",
            TraceImportChecklistCode.DiffMissing => "DIFF MISSING",
            TraceImportChecklistCode.DiffLinkAdded => "DIFF LINK +",
            TraceImportChecklistCode.DiffLinkRemoved => "DIFF LINK −",
            _ => "NOTE"
        };
        Message = entry.Message;
        Location = entry.Location;
    }

    public string CodeText { get; }
    public string Message { get; }
    public string Location { get; }
}

/// <summary>What one module row stands for.</summary>
public enum DocumentModuleRowKind
{
    Heading,
    Item,
    Document
}

/// <summary>
/// One entry of the module view: a heading, a declared item or the controlled
/// document block, listed in source order for the file in the DOCUMENT panel.
/// Items and documents can be renamed in place; headings only navigate.
/// </summary>
public sealed partial class DocumentModuleRowViewModel : ObservableObject
{
    private readonly Action<DocumentModuleRowViewModel> _navigate;
    private readonly Func<DocumentModuleRowViewModel, string, Task<string?>> _saveTitle;

    public DocumentModuleRowViewModel(
        DocumentModuleRowKind kind,
        string label,
        string title,
        string detail,
        int line,
        bool isSelected,
        Action<DocumentModuleRowViewModel> navigate,
        Func<DocumentModuleRowViewModel, string, Task<string?>> saveTitle)
    {
        Kind = kind;
        Label = label;
        Title = title;
        Detail = detail;
        Line = line;
        IsSelected = isSelected;
        _navigate = navigate;
        _saveTitle = saveTitle;
        NavigateCommand = new RelayCommand(() => _navigate(this));
        BeginEditCommand = new RelayCommand(BeginEdit);
        CancelEditCommand = new RelayCommand(CancelEdit);
        SaveEditCommand = new AsyncRelayCommand(SaveAsync);
    }

    public DocumentModuleRowKind Kind { get; }
    public string Label { get; }
    public string Title { get; }
    public string Detail { get; }
    public int Line { get; }
    public string LineText => Line.ToString();
    public bool CanEditTitle => Kind != DocumentModuleRowKind.Heading;
    public string ToolTip => Kind switch
    {
        DocumentModuleRowKind.Heading => $"{Label} · jump to this heading",
        DocumentModuleRowKind.Document => $"{Label} · controlled document",
        _ => $"{Label} · select this item"
    };

    public IRelayCommand NavigateCommand { get; }
    public IRelayCommand BeginEditCommand { get; }
    public IRelayCommand CancelEditCommand { get; }
    public IAsyncRelayCommand SaveEditCommand { get; }

    [ObservableProperty]
    private bool _isSelected;

    [ObservableProperty]
    private bool _isEditing;

    [ObservableProperty]
    private string _draftTitle = string.Empty;

    [ObservableProperty]
    private string _editStatus = string.Empty;

    public void BeginEdit()
    {
        if (!CanEditTitle)
        {
            return;
        }

        DraftTitle = Title;
        EditStatus = string.Empty;
        IsEditing = true;
    }

    public void CancelEdit()
    {
        IsEditing = false;
        EditStatus = string.Empty;
    }

    private async Task SaveAsync()
    {
        if (!IsEditing)
        {
            return;
        }

        EditStatus = string.Empty;
        var message = await _saveTitle(this, DraftTitle);
        if (message is null)
        {
            IsEditing = false;
            return;
        }

        EditStatus = message;
    }
}

public sealed class DocumentLineViewModel
{
    private DocumentLineViewModel(int number, IReadOnlyList<DocumentSegmentViewModel> segments, bool isFocus)
    {
        Number = number;
        Segments = segments;
        IsFocus = isFocus;
    }

    public int Number { get; }
    public string NumberText => Number.ToString();
    public IReadOnlyList<DocumentSegmentViewModel> Segments { get; }
    public bool IsFocus { get; }
    public bool IsBlank => Segments.Count == 0;

    public static DocumentLineViewModel Create(
        int number,
        string text,
        IReadOnlyList<TraceInlineReference> references,
        bool isFocus,
        Action<string>? select)
    {
        var segments = new List<DocumentSegmentViewModel>();
        var cursor = 0;
        foreach (var reference in references)
        {
            var raw = reference.RawText.Length > 0 ? reference.RawText : $"[[{reference.TargetId}]]";
            var index = text.IndexOf(raw, cursor, StringComparison.Ordinal);
            if (index < 0)
            {
                continue;
            }

            if (index > cursor)
            {
                segments.Add(new DocumentSegmentViewModel(text[cursor..index], null, null));
            }

            segments.Add(new DocumentSegmentViewModel(reference.DisplayLabel, reference.TargetId, select));
            cursor = index + raw.Length;
        }

        if (cursor < text.Length)
        {
            segments.Add(new DocumentSegmentViewModel(text[cursor..], null, null));
        }

        return new DocumentLineViewModel(number, segments, isFocus);
    }
}
