using System.Windows.Input;

namespace PolyPane.App.ViewModels;

/// <summary>One step of the first-run card, bound to an existing command.</summary>
public sealed record WelcomeStepViewModel(string Number, string Title, string Detail, ICommand Command);

/// <summary>One term of the built-in glossary.</summary>
public sealed record TraceGlossaryEntry(string Term, string Meaning);

/// <summary>
/// Plain-language definitions for the vocabulary the workbench uses. This lives in the
/// App layer because it is UI copy, not domain data: Core keeps the rules, the window
/// explains them.
/// </summary>
public static class TraceGlossary
{
    public static IReadOnlyList<TraceGlossaryEntry> Entries { get; } =
    [
        new("polypane", "Fenced Markdown block that carries one trace item as JSON."),
        new("kind", "Work-product type: requirement, architecture, detailed design, test or code unit."),
        new("process", "Automotive SPICE process such as SYS.2. It groups items and drives the gap rules."),
        new("SYS.1", "Stakeholder requirements: what the customer asks for, before system language."),
        new("SYS.2", "System requirements: the agreed behaviour of the system as a whole."),
        new("SYS.3", "System architecture: system elements and how requirements are allocated to them."),
        new("SYS.4", "System integration test: verifies that combined system elements work together."),
        new("SYS.5", "System qualification test: verifies the integrated system against SYS.2."),
        new("SWE.1", "Software requirements: what the software must do."),
        new("SWE.2", "Software architecture: software elements and their allocation."),
        new("SWE.3", "Software detailed design and unit construction."),
        new("SWE.4", "Software unit verification: unit tests against the detailed design."),
        new("SWE.5", "Software integration test: verifies combined software elements."),
        new("SWE.6", "Software qualification test: verifies the software against SWE.1."),
        new("HWE.1", "Hardware requirements: what the hardware must do."),
        new("HWE.2", "Hardware architecture: hardware elements and their allocation."),
        new("HWE.3", "Hardware detailed design: schematics, parts and construction."),
        new("HWE.4", "Hardware qualification test: verifies hardware against HWE.1 and HWE.2."),
        new("gap", "A link the rules expect but the graph does not have."),
        new("suspect", "A link whose endpoints changed after it was written, so it needs a decision."),
        new("Ready", "Every rule for that process is satisfied. The item count is shown next to it."),
        new("baseline", "Frozen snapshot of the graph. Review packages are exported from it."),
        new("evidence package", "Exported JSON and manifest listing sources, hashes and scope for auditors."),
        new("tailoring", "Project-level switch that downgrades or drops built-in rules."),
        new("reconciliation", "Comparison between an external sync (Feishu, GitLab) and the local graph."),
        new("scope", "Which of the 21 assessed processes actually have item rules in this project."),
        new("verification", "How an item is verified: analysis, inspection, test or demonstration."),
        new("result", "Outcome of the verification: pass, fail, blocked or not run."),
        new("ReqIF", "Standard exchange format (ReqIF 1.2) for moving requirements to another tool.")
    ];
}
