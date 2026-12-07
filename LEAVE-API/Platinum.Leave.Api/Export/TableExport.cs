namespace Platinum.Leave.Api.Export;

/// <summary>
/// A titled table to export. <see cref="ColumnWeights"/> sets the relative PDF column widths (and Excel widths).
/// <see cref="NumericColumns"/> (zero-based) are written to Excel as numbers when their text is an invariant number.
/// </summary>
internal sealed record TableExport(
    string Title,
    IReadOnlyList<string> Subtitles,
    IReadOnlyList<string> Headers,
    IReadOnlyList<double> ColumnWeights,
    IReadOnlyList<IReadOnlyList<string>> Rows,
    IReadOnlySet<int>? NumericColumns = null)
{
    /// <summary>Text with XML/PDF-unsafe control characters removed (tabs and line breaks become spaces).</summary>
    public static string Clean(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return string.Empty;
        }

        return string.Create(value.Length, value, static (span, source) =>
        {
            for (var i = 0; i < source.Length; i++)
            {
                var c = source[i];
                span[i] = char.IsControl(c) ? ' ' : c;
            }
        });
    }
}
