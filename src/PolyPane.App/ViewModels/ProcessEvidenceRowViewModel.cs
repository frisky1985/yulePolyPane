using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PolyPane.Core.Traceability;

namespace PolyPane.App.ViewModels;

/// <summary>One process evidence slot as the Evidence mode renders it.</summary>
public sealed partial class ProcessEvidenceRowViewModel : ObservableObject
{
    private readonly Action<ProcessEvidenceRowViewModel>? _openSource;

    public ProcessEvidenceRowViewModel(
        TraceProcessEvidenceEntry entry,
        Action<ProcessEvidenceRowViewModel>? openSource = null)
    {
        Entry = entry;
        _openSource = openSource;
    }

    public TraceProcessEvidenceEntry Entry { get; }

    public string Process => Entry.Process;

    public string Slot => $"{Entry.SlotId} · {Entry.SlotTitle}";

    public string GpGroup => Entry.GpGroupText;

    public string Required => Entry.Required ? "required" : "optional";

    public string State => Entry.StateText;

    public string Owner => Entry.Owner.Length > 0 ? Entry.Owner : Entry.OwnerRole;

    public string Source => Entry.Source;

    public string Revision => Entry.Revision.Length > 0 ? Entry.Revision : "—";

    public string Approval => Entry.Approval.Length > 0 ? Entry.Approval : "—";

    public string Detail
    {
        get
        {
            var parts = new List<string>(4) { GpGroup, Required };
            if (Owner.Length > 0)
            {
                parts.Add(Owner);
            }

            if (Source.Length > 0)
            {
                parts.Add(Source);
            }

            if (Entry.IsGap || Entry.Rationale.Length > 0)
            {
                parts.Add(Entry.Rationale.Length > 0 ? Entry.Rationale : Entry.Reason);
            }

            return string.Join(" · ", parts);
        }
    }

    public bool IsAvailable => Entry.State == TraceProcessEvidenceState.Available;

    public bool IsGap => Entry.IsGap;

    public bool IsNotApplicable => Entry.State == TraceProcessEvidenceState.NotApplicable;

    public bool HasSource => Entry.SourcePath.Length > 0;

    public string AccessibilityText => $"{Process} {Slot}: {State}. {Detail}";

    [RelayCommand]
    private void OpenSource() => _openSource?.Invoke(this);
}
