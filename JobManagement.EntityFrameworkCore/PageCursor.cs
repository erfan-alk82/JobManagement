using System.Globalization;

namespace JobManagement.EntityFrameworkCore;

/// <summary>
///     Position of the last returned job in the (created descending, id ascending) order.
/// </summary>
internal sealed record PageCursor(DateTimeOffset CreatedAtUtc, Guid Id)
{
    /// <summary>
    ///     Reads a continuation token.
    /// </summary>
    /// <returns>The position.</returns>
    public static PageCursor Parse(string token)
    {
        string[] parts = token.Split('_');
        if (parts.Length == 2 &&
            long.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out long ticks) &&
            ticks <= DateTimeOffset.MaxValue.UtcTicks &&
            Guid.TryParseExact(parts[1], "N", out Guid id))
        {
            return new PageCursor(new DateTimeOffset(ticks, TimeSpan.Zero), id);
        }

        throw new ArgumentException("The continuation token is not valid for this store.", nameof(token));
    }

    /// <inheritdoc />
    public override string ToString()
    {
        return string.Create(CultureInfo.InvariantCulture, $"{CreatedAtUtc.UtcTicks}_{Id:N}");
    }
}