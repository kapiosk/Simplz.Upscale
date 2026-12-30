using System.Globalization;
using System.Text.RegularExpressions;

namespace Simplz.Upscale.Web;

/// <summary>What a title says about when a video was filmed and what it is about, so that the owner has less to fill in.</summary>
public static partial class TitleHints
{
    public sealed record Hints(string? Taken, List<string> Albums, List<string> People);

    // The first word is the album's name when the owner has none that means the same.
    private static readonly string[][] Occasions =
    [
        ["Christmas", "xmas", "χριστουγεννα"], ["Birthdays", "birthday", "bday", "γενεθλια"], ["Baptisms", "baptism", "christening", "βαπτιση", "βαφτιση", "βαφτισια"],
        ["Weddings", "wedding", "γαμοσ"], ["Easter", "πασχα"], ["Travel", "trip", "ταξιδι"], ["Holidays", "holiday", "vacation", "διακοπεσ"]
    ];

    [GeneratedRegex(@"(?<!\d)(?<y>(?:19|20)\d\d)(?<s>[-_.]?)(?<m>\d\d)\k<s>(?<d>\d\d)(?!\d)")] private static partial Regex YearFirst { get; }
    [GeneratedRegex(@"(?<!\d)(?<d>\d{1,2})(?<s>[-_./])(?<m>\d{1,2})\k<s>(?<y>(?:19|20)\d\d)(?!\d)")] private static partial Regex DayFirst { get; }
    [GeneratedRegex(@"(?<!\d)(?<y>(?:19|20)\d\d)[-_.](?<m>\d\d)(?!\d)")] private static partial Regex YearMonth { get; }
    [GeneratedRegex(@"(?<!\d|\dx)(?<y>(?:19|20)\d\d)(?!\d|p\b|x\d)", RegexOptions.IgnoreCase)] private static partial Regex Year { get; }

    /// <param name="albums">The owner's albums so far; these are used before new ones.</param>
    /// <param name="people">People the owner has named before. No others are added.</param>
    public static Hints Read(string title, IReadOnlyCollection<string> albums, IReadOnlyCollection<string> people, DateOnly today)
    {
        var words = Words(title);
        bool Has(string text) => Words(text) is { Length: > 1 } wanted && words.Contains(wanted, StringComparison.Ordinal);

        var found = albums.Where(Has).ToList();
        var taken = Date(title, today);
        foreach (var occasion in Occasions.Where(o => o.Any(Has)))
        {
            if (!found.Any(f => Means(f, occasion))) found.Add(albums.FirstOrDefault(a => Means(a, occasion)) ?? occasion[0]);
            if (occasion[0] == "Christmas" && taken is { Length: 4 } && string.CompareOrdinal($"{taken}-12", $"{today:yyyy-MM}") <= 0) taken += "-12";
        }
        return new Hints(taken, found, [.. people.Where(Has)]);
    }

    private static bool Means(string album, string[] occasion) => occasion.Any(o => Words(o) == Words(album));

    /// <summary>The words between single spaces, without accents, capitals or punctuation, so that whole words can be compared.</summary>
    private static string Words(string text)
    {
        var plain = string.Concat(Library.Plain(text).Select(c => char.IsLetterOrDigit(c) ? c : ' ')).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return plain.Length == 0 ? "" : $" {string.Join(' ', plain)} ";
    }

    private static string? Date(string title, DateOnly today)
    {
        foreach (var pattern in (Regex[])[YearFirst, DayFirst, YearMonth, Year])
            foreach (Match match in pattern.Matches(title))
            {
                var text = string.Join('-', new[] { match.Groups["y"], match.Groups["m"], match.Groups["d"] }.Where(g => g.Success).Select(g => g.Value.PadLeft(2, '0')));
                if (DateOnly.TryParseExact(text, ["yyyy", "yyyy-MM", "yyyy-MM-dd"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) && date <= today) return text;
            }
        return null;
    }
}
