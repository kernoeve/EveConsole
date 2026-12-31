using System.Collections.ObjectModel;

namespace EveConsole.ViewModels;

/// <summary>For a table whose rows are of several kinds, open and shut.</summary>
internal static class GridRowSync
{
    /// <summary>
    /// Brings the rows a table shows to <paramref name="desired"/> with the fewest possible changes.
    ///
    /// <para>Clearing and refilling would be simpler, but a collection reset sends the DataGrid's
    /// scroll position back to the top — so adding one item to a group near the bottom of a long
    /// list threw the reader back to the first row every time. Individual inserts and removes
    /// leave the viewport where it was.</para>
    /// </summary>
    public static void BringTo(this ObservableCollection<object> rows, List<object> desired)
    {
        var wanted = new HashSet<object>(desired, ReferenceEqualityComparer.Instance);
        for (var i = rows.Count - 1; i >= 0; i--)
            if (!wanted.Contains(rows[i]))
                rows.RemoveAt(i);

        for (var i = 0; i < desired.Count; i++)
        {
            if (i < rows.Count && ReferenceEquals(rows[i], desired[i])) continue;

            var at = IndexOfRow(rows, desired[i], i);
            if (at >= 0) rows.Move(at, i);
            else         rows.Insert(i, desired[i]);
        }

        while (rows.Count > desired.Count)
            rows.RemoveAt(rows.Count - 1);
    }

    /// <summary>
    /// Reference-identity search, because rows are view models without value equality and
    /// <see cref="ObservableCollection{T}.IndexOf"/> would fall back to <c>Equals</c>.
    /// </summary>
    private static int IndexOfRow(ObservableCollection<object> rows, object row, int from)
    {
        for (var i = from; i < rows.Count; i++)
            if (ReferenceEquals(rows[i], row)) return i;
        return -1;
    }
}
