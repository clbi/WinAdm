using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace WinAdm.Core.Onboarding;

/// <summary>
/// Expands name formats such as <c>{first}.{last}</c> or <c>{f}{last:5}</c>.
/// Tokens: <c>{first}</c>, <c>{last}</c>, <c>{f}</c> and <c>{l}</c> (initials), and <c>{first:N}</c> / <c>{last:N}</c> (first N letters).
/// <para>
/// In identifiers (UPN, SAM, mail) tokens are lower-cased, accents are removed (å→a, ö→o, ß→ss) and characters
/// that are not allowed are dropped. In display names a capitalised token (<c>{First}</c>) keeps the name as typed.
/// </para>
/// </summary>
public static partial class NameFormatter
{
    [GeneratedRegex(@"\{(?<name>[A-Za-z]+)(?::(?<len>\d+))?\}")]
    private static partial Regex TokenPattern();

    [GeneratedRegex(@"[^a-z0-9._\-]")]
    private static partial Regex NotAllowedInIdentifier();

    [GeneratedRegex(@"\.{2,}")]
    private static partial Regex RepeatedDots();

    private static readonly Dictionary<char, string> Transliterations = new()
    {
        ['æ'] = "ae", ['ø'] = "o", ['ß'] = "ss", ['þ'] = "th", ['đ'] = "d", ['ł'] = "l", ['œ'] = "oe",
    };

    /// <summary>Returns why the format is invalid, or null if it is fine.</summary>
    public static string? FindError(string format)
    {
        var stripped = TokenPattern().Replace(format, match =>
        {
            var name = match.Groups["name"].Value.ToLowerInvariant();
            return name is "first" or "last" or "f" or "l" ? string.Empty : "\0" + match.Value;
        });

        var unknown = stripped.IndexOf('\0');
        if (unknown >= 0)
        {
            var token = stripped[(unknown + 1)..];
            return $"Unknown token {token[..(token.IndexOf('}') + 1)]}. Use {{first}}, {{last}}, {{f}}, {{l}}, {{first:N}} or {{last:N}}.";
        }

        if (stripped.Contains('{') || stripped.Contains('}'))
        {
            return "Unmatched { or }.";
        }

        return format.Contains("{first", StringComparison.OrdinalIgnoreCase) || format.Contains("{last", StringComparison.OrdinalIgnoreCase)
               || format.Contains("{f}", StringComparison.OrdinalIgnoreCase) || format.Contains("{l}", StringComparison.OrdinalIgnoreCase)
            ? null
            : "Use at least one name token, such as {first} or {last}.";
    }

    /// <summary>Expands a display name format. Capitalised tokens keep the name's casing; lower-case tokens lower-case it.</summary>
    public static string FormatDisplayName(string format, string firstName, string lastName) =>
        Collapse(Expand(format, firstName.Trim(), lastName.Trim(), identifier: false));

    /// <summary>Expands an identifier format (the part before the @, or a SAM name) and cleans the result.</summary>
    public static string FormatIdentifier(string format, string firstName, string lastName) =>
        CleanIdentifier(Expand(format, Normalize(firstName), Normalize(lastName), identifier: true));

    /// <summary>Expands an address format like <c>{f}{last}@contoso.com</c>. Only the part before the @ is cleaned.</summary>
    public static string FormatAddress(string format, string firstName, string lastName)
    {
        var at = format.LastIndexOf('@');
        return at < 0
            ? FormatIdentifier(format, firstName, lastName)
            : FormatIdentifier(format[..at], firstName, lastName) + "@" + format[(at + 1)..].Trim().ToLowerInvariant();
    }

    /// <summary>Lower-cases and strips accents: "Åsa-Märta Øberg" → "asa-marta oberg".</summary>
    public static string Normalize(string value)
    {
        var lower = value.Trim().ToLowerInvariant();
        var builder = new StringBuilder(lower.Length);
        foreach (var c in lower.Normalize(NormalizationForm.FormD))
        {
            if (Transliterations.TryGetValue(c, out var replacement))
            {
                builder.Append(replacement);
            }
            else if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
            {
                builder.Append(c);
            }
        }

        return builder.ToString().Normalize(NormalizationForm.FormC);
    }

    private static string Expand(string format, string first, string last, bool identifier)
    {
        return TokenPattern().Replace(format, match =>
        {
            var name = match.Groups["name"].Value;
            var value = name.ToLowerInvariant() switch
            {
                "first" => first,
                "last" => last,
                "f" => Initial(first),
                "l" => Initial(last),
                _ => match.Value,
            };

            if (match.Groups["len"].Success && int.TryParse(match.Groups["len"].Value, out var len))
            {
                // Count letters, not separators, so {last:3} of "af Klint" is "afk" in identifiers.
                var source = identifier ? NotAllowedInIdentifier().Replace(value.Replace(" ", "").Replace("-", ""), "") : value;
                value = source[..Math.Min(len, source.Length)];
            }

            if (!identifier && char.IsLower(name[0]))
            {
                value = value.ToLowerInvariant();
            }

            return value;
        });
    }

    private static string Initial(string name) => name.Length == 0 ? string.Empty : name[..1];

    /// <summary>Lower-cases, strips accents and drops characters that are not allowed in UPNs, SAM names or mail.</summary>
    public static string CleanIdentifier(string value)
    {
        var cleaned = NotAllowedInIdentifier().Replace(Normalize(value).Replace(" ", string.Empty), string.Empty);
        cleaned = RepeatedDots().Replace(cleaned, ".");
        return cleaned.Trim('.', '-', '_');
    }

    private static string Collapse(string value) => string.Join(' ', value.Split(' ', StringSplitOptions.RemoveEmptyEntries));
}
