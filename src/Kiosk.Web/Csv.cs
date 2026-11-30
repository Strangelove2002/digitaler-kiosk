using System.Globalization;
using System.Text;

namespace Kiosk.Web;

/// <summary>
/// CSV-Export für Excel (deutsch): Semikolon als Trenner, Komma als Dezimalzeichen, UTF-8 mit BOM.
/// Textzellen, die mit = + - @ beginnen, werden entschärft (Schutz vor Formel-Injection in Excel).
/// </summary>
internal static class Csv
{
    private static readonly CultureInfo De = CultureInfo.GetCultureInfo("de-DE");

    public static IResult File(string fileName, IEnumerable<object?[]> rows)
    {
        var sb = new StringBuilder();
        foreach (var row in rows) sb.Append(string.Join(';', row.Select(Cell))).Append("\r\n");
        var bytes = Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(sb.ToString())).ToArray();
        return Results.File(bytes, "text/csv; charset=utf-8", fileName);
    }

    public static string Stamp() => DateTime.Now.ToString("yyyy-MM-dd");

    private static string Cell(object? v) => v switch
    {
        null => "",
        decimal d => d.ToString("0.00", De),
        int i => i.ToString(CultureInfo.InvariantCulture),
        bool b => b ? "ja" : "nein",
        DateTime t => DateTime.SpecifyKind(t, DateTimeKind.Utc).ToLocalTime().ToString("dd.MM.yyyy HH:mm", De),
        _ => Text(v.ToString() ?? "")
    };

    private static string Text(string s)
    {
        if (s.Length > 0 && "=+-@\t\r".Contains(s[0])) s = "'" + s;
        return s.IndexOfAny(new[] { ';', '"', '\n', '\r' }) >= 0 ? "\"" + s.Replace("\"", "\"\"") + "\"" : s;
    }
}
