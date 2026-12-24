using System.Collections.ObjectModel;

namespace PolyPane.Core.Traceability;

public enum TraceRowOperationKind
{
    Remove,
    Insert,
    Move,
    Reset
}

/// <summary>
/// One step of an incremental table refresh. <see cref="TraceRowOperation.Index"/> is the
/// collection index the step acts on; <see cref="TraceRowOperation.TargetIndex"/> is the
/// target row position (inserts) or the destination index (moves).
/// </summary>
public readonly record struct TraceRowOperation(TraceRowOperationKind Kind, int Index, int TargetIndex);

public sealed record TraceRowSyncReport
{
    public int Added { get; init; }
    public int Removed { get; init; }
    public int Moved { get; init; }
    public int Reused { get; init; }
    public bool Reset { get; init; }
}

/// <summary>
/// Keeps the observable item table in sync with a filtered, sorted projection.
/// Unchanged rows keep their view model instance so selection state, commands, and
/// realized containers survive filtering and sorting.
/// </summary>
public static class TraceTableSync
{
    /// <summary>
    /// A reorder that needs more moves than this is applied as a single reset: one
    /// collection notification is cheaper than thousands of move notifications.
    /// </summary>
    public const int MaxMoveOperations = 1024;

    public static TraceRowSyncReport Apply<T>(
        ObservableCollection<T> rows,
        IReadOnlyList<TraceTableRow> target,
        Func<T, string> keyOf,
        Func<TraceTableRow, T> create,
        Action<T, TraceTableRow>? update = null)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(rows);
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(keyOf);
        ArgumentNullException.ThrowIfNull(create);

        var currentKeys = new string[rows.Count];
        var byKey = new Dictionary<string, T>(rows.Count, StringComparer.Ordinal);
        for (var index = 0; index < rows.Count; index++)
        {
            var key = keyOf(rows[index]);
            currentKeys[index] = key;
            byKey.TryAdd(key, rows[index]);
        }

        var targetKeys = new string[target.Count];
        for (var index = 0; index < target.Count; index++)
        {
            targetKeys[index] = target[index].Key;
        }

        var previousKeys = new HashSet<string>(currentKeys, StringComparer.Ordinal);
        var updatedKeys = new HashSet<string>(StringComparer.Ordinal);
        var added = 0;
        var removed = 0;
        var moved = 0;
        var reset = false;

        void Refresh(T item, TraceTableRow row)
        {
            if (updatedKeys.Add(row.Key))
            {
                update?.Invoke(item, row);
            }
        }

        foreach (var operation in Plan(currentKeys, targetKeys))
        {
            switch (operation.Kind)
            {
                case TraceRowOperationKind.Reset:
                {
                    reset = true;
                    var previous = new Dictionary<string, T>(byKey, StringComparer.Ordinal);
                    rows.Clear();
                    byKey.Clear();
                    for (var index = 0; index < target.Count; index++)
                    {
                        var row = target[index];
                        if (byKey.ContainsKey(row.Key))
                        {
                            continue;
                        }

                        if (previous.TryGetValue(row.Key, out var existing))
                        {
                            Refresh(existing, row);
                            byKey[row.Key] = existing;
                            rows.Add(existing);
                            continue;
                        }

                        var created = create(row);
                        byKey[row.Key] = created;
                        rows.Add(created);
                        added++;
                    }

                    break;
                }

                case TraceRowOperationKind.Remove:
                {
                    removed++;
                    byKey.Remove(keyOf(rows[operation.Index]));
                    rows.RemoveAt(operation.Index);
                    break;
                }

                case TraceRowOperationKind.Insert:
                {
                    var row = target[operation.TargetIndex];
                    if (byKey.TryGetValue(row.Key, out var existing))
                    {
                        Refresh(existing, row);
                        continue;
                    }

                    var created = create(row);
                    byKey[row.Key] = created;
                    rows.Insert(operation.Index, created);
                    added++;
                    break;
                }

                case TraceRowOperationKind.Move:
                {
                    rows.Move(operation.Index, operation.TargetIndex);
                    moved++;
                    break;
                }
            }
        }

        var reused = 0;
        for (var index = 0; index < target.Count; index++)
        {
            var row = target[index];
            if (!previousKeys.Contains(row.Key))
            {
                continue;
            }

            if (byKey.TryGetValue(row.Key, out var existing))
            {
                Refresh(existing, row);
                reused++;
            }
        }

        return new TraceRowSyncReport
        {
            Added = added,
            Removed = removed,
            Moved = moved,
            Reused = reused,
            Reset = reset
        };
    }

    /// <summary>
    /// Computes the operations that turn <paramref name="currentKeys"/> into
    /// <paramref name="targetKeys"/>. Keys must be unique; duplicates in the current
    /// list are removed.
    /// </summary>
    public static IReadOnlyList<TraceRowOperation> Plan(
        IReadOnlyList<string> currentKeys,
        IReadOnlyList<string> targetKeys)
    {
        ArgumentNullException.ThrowIfNull(currentKeys);
        ArgumentNullException.ThrowIfNull(targetKeys);

        var operations = new List<TraceRowOperation>();
        if (targetKeys.Count == 0)
        {
            if (currentKeys.Count > 0)
            {
                operations.Add(new TraceRowOperation(TraceRowOperationKind.Reset, 0, -1));
            }

            return operations;
        }

        if (currentKeys.Count == 0)
        {
            for (var index = 0; index < targetKeys.Count; index++)
            {
                operations.Add(new TraceRowOperation(TraceRowOperationKind.Insert, index, index));
            }

            return operations;
        }

        // Rebuilding the whole list costs one notification; removing or inserting
        // thousands of rows one by one does not pay off past a 2x size change.
        if (targetKeys.Count * 2 <= currentKeys.Count || currentKeys.Count * 2 <= targetKeys.Count)
        {
            return [new TraceRowOperation(TraceRowOperationKind.Reset, 0, -1)];
        }

        var targetIndexByKey = new Dictionary<string, int>(targetKeys.Count, StringComparer.Ordinal);
        for (var index = 0; index < targetKeys.Count; index++)
        {
            targetIndexByKey.TryAdd(targetKeys[index], index);
        }

        var stale = new bool[currentKeys.Count];
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (var index = 0; index < currentKeys.Count; index++)
        {
            if (!targetIndexByKey.ContainsKey(currentKeys[index]) || !seen.Add(currentKeys[index]))
            {
                stale[index] = true;
            }
        }

        var removeIndices = new List<int>();
        for (var index = 0; index < currentKeys.Count; index++)
        {
            if (stale[index])
            {
                removeIndices.Add(index);
            }
        }

        // Simulate the surviving rows as target positions so the placement steps can
        // be expressed in plain indices.
        var work = new List<int>(currentKeys.Count - removeIndices.Count);
        for (var index = 0; index < currentKeys.Count; index++)
        {
            if (!stale[index])
            {
                work.Add(targetIndexByKey[currentKeys[index]]);
            }
        }

        var position = new int[targetKeys.Count];
        Array.Fill(position, -1);
        for (var index = 0; index < work.Count; index++)
        {
            position[work[index]] = index;
        }

        var placements = new List<TraceRowOperation>();
        var moves = 0;
        for (var target = 0; target < targetKeys.Count; target++)
        {
            var from = position[target];
            if (from < 0)
            {
                placements.Add(new TraceRowOperation(TraceRowOperationKind.Insert, target, target));
                work.Insert(target, target);
                for (var index = target; index < work.Count; index++)
                {
                    position[work[index]] = index;
                }

                continue;
            }

            if (from == target)
            {
                continue;
            }

            moves++;
            placements.Add(new TraceRowOperation(TraceRowOperationKind.Move, from, target));
            for (var index = from; index > target; index--)
            {
                position[work[index - 1]] = index;
                work[index] = work[index - 1];
            }

            work[target] = target;
            position[target] = target;
        }

        if (moves > MaxMoveOperations)
        {
            return [new TraceRowOperation(TraceRowOperationKind.Reset, 0, -1)];
        }

        // Removals run last-to-first so the remaining indices stay valid.
        for (var index = removeIndices.Count - 1; index >= 0; index--)
        {
            operations.Add(new TraceRowOperation(TraceRowOperationKind.Remove, removeIndices[index], -1));
        }

        operations.AddRange(placements);
        return operations;
    }
}
