namespace PolyPane.Core.Traceability;

public enum VModelArm
{
    Left,
    Base,
    Right
}

public sealed record VModelStation(
    string Process,
    string Title,
    VModelArm Arm,
    int Index,
    string? CounterpartProcess);

/// <summary>
/// The fixed V shape: SYS.1 to SWE.2 descend on the left, SWE.3 sits at the
/// bottom, SWE.4 to SYS.5 climb on the right. Pairings follow the verification
/// direction of the process reference model.
/// </summary>
public static class VModelStations
{
    public static readonly IReadOnlyList<VModelStation> All =
    [
        new("SYS.1", "Stakeholder requirements", VModelArm.Left, 0, null),
        new("SYS.2", "System requirements", VModelArm.Left, 1, "SYS.5"),
        new("SYS.3", "System architecture", VModelArm.Left, 2, "SYS.4"),
        new("SWE.1", "Software requirements", VModelArm.Left, 3, "SWE.6"),
        new("SWE.2", "Software architecture", VModelArm.Left, 4, "SWE.5"),
        new("SWE.3", "Detailed design & unit", VModelArm.Base, 0, "SWE.4"),
        new("SWE.4", "Unit verification", VModelArm.Right, 0, "SWE.3"),
        new("SWE.5", "Software integration test", VModelArm.Right, 1, "SWE.2"),
        new("SWE.6", "Software qualification test", VModelArm.Right, 2, "SWE.1"),
        new("SYS.4", "System integration test", VModelArm.Right, 3, "SYS.3"),
        new("SYS.5", "System qualification test", VModelArm.Right, 4, "SYS.2")
    ];

    private static readonly IReadOnlyDictionary<string, VModelStation> Map =
        All.ToDictionary(station => station.Process, StringComparer.Ordinal);

    public static IReadOnlyList<(string Process, string Counterpart)> Pairs { get; } =
    [
        ("SYS.2", "SYS.5"),
        ("SYS.3", "SYS.4"),
        ("SWE.1", "SWE.6"),
        ("SWE.2", "SWE.5"),
        ("SWE.3", "SWE.4")
    ];

    public static VModelStation? Find(string process) =>
        !string.IsNullOrWhiteSpace(process) && Map.TryGetValue(process, out var station) ? station : null;

    public static bool Contains(string process) => Find(process) is not null;

    public static string TitleOf(string process) => Find(process)?.Title ?? process;

    public static int VOrderOf(string process)
    {
        for (var index = 0; index < All.Count; index++)
        {
            if (string.Equals(All[index].Process, process, StringComparison.Ordinal))
            {
                return index;
            }
        }

        return All.Count;
    }
}
