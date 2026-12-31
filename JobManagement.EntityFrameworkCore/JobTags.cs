namespace JobManagement.EntityFrameworkCore;

/// <summary>
///     Packs tags into one searchable column. Escaping removes the separators from names and values, so looking for
///     <c>&amp;name=value&amp;</c> finds exactly that tag.
/// </summary>
internal static class JobTags
{
    /// <summary>
    ///     Packs all tags of a job; null if there are none.
    /// </summary>
    /// <returns>The column value.</returns>
    public static string? Encode(IReadOnlyDictionary<string, string> tags)
    {
        return tags.Count == 0 ? null : $"&{string.Join('&', tags.Select(EncodePair))}&";
    }

    /// <summary>
    ///     Builds the text to look for in the column to find one tag.
    /// </summary>
    /// <returns>The text to look for.</returns>
    public static string EncodeFilter(KeyValuePair<string, string> tag)
    {
        return $"&{EncodePair(tag)}&";
    }

    private static string EncodePair(KeyValuePair<string, string> tag)
    {
        return $"{Uri.EscapeDataString(tag.Key)}={Uri.EscapeDataString(tag.Value)}";
    }
}