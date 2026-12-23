namespace PolyPane.Core.Traceability;

public readonly record struct VModelPoint(double X, double Y);

public readonly record struct VModelRect(double X, double Y, double Width, double Height)
{
    public double Right => X + Width;

    public double Bottom => Y + Height;

    public bool Intersects(VModelRect other) =>
        X < other.Right - 0.01 &&
        other.X < Right - 0.01 &&
        Y < other.Bottom - 0.01 &&
        other.Y < Bottom - 0.01;
}

public sealed record VModelWire(VModelPoint From, VModelPoint To);

public sealed record VModelPairWire(
    string Process,
    string CounterpartProcess,
    VModelPoint From,
    VModelPoint To);

public sealed record VModelLayoutResult
{
    public required double Width { get; init; }
    public required double Height { get; init; }
    public required bool UseGridFallback { get; init; }
    public required IReadOnlyDictionary<string, VModelRect> Cards { get; init; }
    public required IReadOnlyDictionary<string, VModelPoint> Anchors { get; init; }
    public required IReadOnlyList<VModelPoint> Spine { get; init; }
    public required VModelWire Stem { get; init; }
    public required IReadOnlyList<VModelPairWire> PairWires { get; init; }
}

/// <summary>
/// Pure geometry for the V canvas. Cards sit outside the spine on the left and
/// right arms and centred below the vertex, so the drawing stays readable when
/// the panel is narrower than the prototype.
/// </summary>
public static class VModelLayout
{
    public const double MinimumWidth = 900;
    public const double MinimumHeight = 400;
    public const double DefaultHeight = 440;
    public const double CardWidth = 170;
    public const double CardHeight = 58;
    public const double CardGap = 14;
    public const double SideOffset = 22;
    public const double StartY = 30;
    public const double VertexLift = 82;
    public const double BaseLift = 12;

    public static VModelLayoutResult Build(double width, double height)
    {
        var safeWidth = Math.Max(width, 0);
        var safeHeight = Math.Max(height, 0);
        var fallback = safeWidth < MinimumWidth || safeHeight < MinimumHeight;
        if (fallback)
        {
            return new VModelLayoutResult
            {
                Width = safeWidth,
                Height = safeHeight,
                UseGridFallback = true,
                Cards = new Dictionary<string, VModelRect>(StringComparer.Ordinal),
                Anchors = new Dictionary<string, VModelPoint>(StringComparer.Ordinal),
                Spine = [],
                Stem = new VModelWire(default, default),
                PairWires = []
            };
        }

        var side = CardWidth + CardGap + SideOffset;
        var leftStart = new VModelPoint(side, StartY);
        var rightEnd = new VModelPoint(safeWidth - side, StartY);
        var vertex = new VModelPoint(safeWidth / 2, safeHeight - VertexLift);

        var cards = new Dictionary<string, VModelRect>(StringComparer.Ordinal);
        var anchors = new Dictionary<string, VModelPoint>(StringComparer.Ordinal);

        var left = VModelStations.All.Where(station => station.Arm == VModelArm.Left).ToList();
        var right = VModelStations.All.Where(station => station.Arm == VModelArm.Right).ToList();

        for (var index = 0; index < left.Count; index++)
        {
            var t = 0.05 + (index / (double)(left.Count - 1)) * 0.8;
            var anchor = new VModelPoint(
                leftStart.X + (vertex.X - leftStart.X) * t,
                leftStart.Y + (vertex.Y - leftStart.Y) * t);
            anchors[left[index].Process] = anchor;
            cards[left[index].Process] = new VModelRect(
                anchor.X - CardWidth - CardGap,
                anchor.Y - CardHeight / 2,
                CardWidth,
                CardHeight);
        }

        for (var index = 0; index < right.Count; index++)
        {
            var t = 0.08 + (index / (double)(right.Count - 1)) * 0.84;
            var anchor = new VModelPoint(
                vertex.X + (rightEnd.X - vertex.X) * t,
                vertex.Y + (rightEnd.Y - vertex.Y) * t);
            anchors[right[index].Process] = anchor;
            cards[right[index].Process] = new VModelRect(
                anchor.X + CardGap,
                anchor.Y - CardHeight / 2,
                CardWidth,
                CardHeight);
        }

        var baseStation = VModelStations.All.First(station => station.Arm == VModelArm.Base);
        var baseTop = safeHeight - CardHeight - BaseLift;
        anchors[baseStation.Process] = new VModelPoint(vertex.X, baseTop);
        cards[baseStation.Process] = new VModelRect(
            vertex.X - CardWidth / 2,
            baseTop,
            CardWidth,
            CardHeight);

        var pairWires = VModelStations.Pairs
            .Select(pair => new VModelPairWire(
                pair.Process,
                pair.Counterpart,
                anchors[pair.Process],
                anchors[pair.Counterpart]))
            .ToList();

        return new VModelLayoutResult
        {
            Width = safeWidth,
            Height = safeHeight,
            UseGridFallback = false,
            Cards = cards,
            Anchors = anchors,
            Spine = [leftStart, vertex, rightEnd],
            Stem = new VModelWire(vertex, new VModelPoint(vertex.X, baseTop)),
            PairWires = pairWires
        };
    }
}
