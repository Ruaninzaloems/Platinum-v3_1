using System.Data;
using System.Globalization;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Platinum.Leave.Application.Configuration.PublicHolidays;

namespace Platinum.Leave.Infrastructure.Persistence;

/// <summary>
/// Checks a description against dbo.Const_Holiday.HolidayDesc as the database actually defines it: the column type,
/// the code page of its collation and its maximum length are read from the catalog (not assumed), so characters the
/// column cannot hold are reported instead of being silently replaced by SQL Server.
/// </summary>
internal sealed class HolidayDescriptionStorage(PlatinumLeaveDbContext dbContext) : IHolidayDescriptionStorage
{
    private const string Sql =
        "SELECT t.name, CAST(c.max_length AS int), CAST(COLLATIONPROPERTY(c.collation_name, 'CodePage') AS int) " +
        "FROM sys.columns c JOIN sys.types t ON t.user_type_id = c.user_type_id " +
        "WHERE c.object_id = OBJECT_ID(N'dbo.Const_Holiday') AND c.name = N'HolidayDesc';";

    private ColumnDefinition? column;

    public async Task<TextStorageCheck> CheckAsync(string text, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(text);
        column ??= await ReadColumnAsync(cancellationToken);
        return CodePageText.Check(text, column);
    }

    private async Task<ColumnDefinition> ReadColumnAsync(CancellationToken cancellationToken)
    {
        var connection = dbContext.Database.GetDbConnection();
        var opened = connection.State != ConnectionState.Open;
        if (opened)
        {
            await dbContext.Database.OpenConnectionAsync(cancellationToken);
        }

        try
        {
            await using var command = connection.CreateCommand();
            command.Transaction = dbContext.Database.CurrentTransaction?.GetDbTransaction();
            command.CommandText = Sql;
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            if (!await reader.ReadAsync(cancellationToken))
            {
                throw new InvalidOperationException("Column dbo.Const_Holiday.HolidayDesc was not found.");
            }

            return new ColumnDefinition(
                reader.GetString(0),
                reader.GetInt32(1),
                reader.IsDBNull(2) ? 0 : reader.GetInt32(2));
        }
        finally
        {
            if (opened)
            {
                await dbContext.Database.CloseConnectionAsync();
            }
        }
    }
}

/// <param name="TypeName">SQL type name, e.g. "varchar" or "nvarchar".</param>
/// <param name="MaxLength">sys.columns.max_length in bytes (-1 for max).</param>
/// <param name="CodePage">Code page of the collation (0 when none applies).</param>
internal sealed record ColumnDefinition(string TypeName, int MaxLength, int CodePage);

/// <summary>Pure check of text against a column definition (unit tested without a database).</summary>
internal static class CodePageText
{
    private const int Utf8CodePage = 65001;

    static CodePageText() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    public static TextStorageCheck Check(string text, ColumnDefinition column)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(column);

        var unicodeType = column.TypeName is "nvarchar" or "nchar" or "ntext";
        var max = column.MaxLength < 0 ? int.MaxValue : column.MaxLength;

        // nvarchar stores UTF-16 code units (2 bytes each); any string fits character-wise.
        if (unicodeType)
        {
            return new TextStorageCheck([], text.Length, column.MaxLength < 0 ? int.MaxValue : max / 2, "Unicode");
        }

        var encoding = Encoding.GetEncoding(column.CodePage, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
        var label = column.CodePage == Utf8CodePage
            ? "UTF-8"
            : $"code page {column.CodePage.ToString(CultureInfo.InvariantCulture)}";

        var unsupported = new List<string>();
        var bytes = 0;
        foreach (var rune in text.EnumerateRunes())
        {
            var value = rune.ToString();
            try
            {
                bytes += encoding.GetByteCount(value);
            }
            catch (EncoderFallbackException)
            {
                if (!unsupported.Contains(value, StringComparer.Ordinal))
                {
                    unsupported.Add(value);
                }
            }
        }

        return new TextStorageCheck(unsupported, bytes, max, label);
    }
}
