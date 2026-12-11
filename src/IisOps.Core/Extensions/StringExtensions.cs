using System.Linq;

namespace System
{
    /// <summary>
    /// Provides extension methods for string operations.
    /// </summary>
    public static class StringExtensions
    {
        /// <summary>Determines whether two strings are equal, ignoring case differences.</summary>
        /// <param name="source">The source string.</param>
        /// <param name="value">The string to compare with.</param>
        /// <returns>
        /// <see langword="true"/> if the strings are equal, ignoring case; otherwise, <see langword="false"/>.
        /// </returns>
        public static bool EqualsIgnoreCase(this string? source, string value)
            => string.Equals(source, value, StringComparison.OrdinalIgnoreCase);

        /// <summary>Determines whether the source string matches any of the specified values, ignoring case differences.</summary>
        /// <param name="source">The source string.</param>
        /// <param name="values">The values to compare with.</param>
        /// <returns>
        /// <see langword="true"/> if the source string matches any of the specified values; otherwise, <see langword="false"/>.
        /// </returns>
        public static bool EqualsAnyIgnoreCase(this string? source, params string[] values)
            => values.Any(value => string.Equals(source, value, StringComparison.OrdinalIgnoreCase));

        /// <summary>Determines whether the source string contains any of the specified values, ignoring case differences.</summary>
        /// <param name="source">The source string.</param>
        /// <param name="values">The values to search for.</param>
        /// <returns>
        /// <see langword="true"/> if the source string contains any of the specified values; otherwise, <see langword="false"/>.
        /// </returns>
        public static bool ContainsAnyIgnoreCase(this string? source, params string[] values)
            => source != null && values.Any(value =>
                value != null && source.IndexOf(value, StringComparison.OrdinalIgnoreCase) >= 0);
    }
}
