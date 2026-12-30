using System.Globalization;

namespace CleanDeck;

/// <summary>Sorts a page's rows by the column whose header was clicked. Rows with nothing in that column stay at the end, either way.</summary>
internal static class RowSort
{
    /// <summary>Ignores case and reads numbers as numbers (version 1.10 comes after 1.9).</summary>
    private static readonly StringComparer Words = StringComparer.Create(CultureInfo.CurrentCulture, CompareOptions.IgnoreCase | CompareOptions.NumericOrdering);

    /// <summary>The columns that show the biggest or newest first at the first click.</summary>
    public static bool StartsDown(string column) => column is "Size" or "Found" or "Installed" or "When";

    public static IEnumerable<Row> Sort(IEnumerable<Row> rows, string column, bool down) => column switch
    {
        "Size" => By(rows, r => r.Size, r => r.Size == 0, down),
        "Found" => By(rows, r => r.Junk?.Files.Count ?? 0, r => r.Junk is not { Files.Count: > 0 }, down),
        "Installed" or "When" => By(rows, r => r.Date ?? default, r => r.Date is null, down),
        "Publisher" => ByText(rows, r => r.Publisher, down),
        "Version" => ByText(rows, r => r.Version, down),
        "Where" or "Starts" => ByText(rows, r => r.Where, down),
        "Status" => ByText(rows, r => r.Status, down),
        "Command" => ByText(rows, r => r.Command, down),
        _ => ByText(rows, r => r.Name, down)
    };

    /// <summary>Keeps the versions of a program together, newest first; the programs come in the order of their first row.</summary>
    public static IEnumerable<Row> KeepFamilies(IEnumerable<Row> sorted) =>
        sorted.GroupBy(r => r.Versions?.Family ?? "", StringComparer.CurrentCultureIgnoreCase).SelectMany(g => g.OrderBy(r => r.Versions?.Order));

    private static IOrderedEnumerable<Row> ByText(IEnumerable<Row> rows, Func<Row, string> text, bool down) =>
        By(rows, text, r => text(r).Length == 0, down, Words);

    private static IOrderedEnumerable<Row> By<T>(IEnumerable<Row> rows, Func<Row, T> key, Func<Row, bool> blank, bool down, IComparer<T>? order = null)
    {
        var filled = rows.OrderBy(blank);
        return (down ? filled.ThenByDescending(key, order) : filled.ThenBy(key, order)).ThenBy(r => r.Name, Words);
    }
}
