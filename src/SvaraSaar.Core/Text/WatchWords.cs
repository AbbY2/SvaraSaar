using System.Text.RegularExpressions;

namespace SvaraSaar.Core.Text;

/// <summary>
/// "Someone said your name": the words to listen for in what others say during a live call (your name, first name
/// and the extra words you choose), matched as whole words in any script, case-insensitive. Each word alerts at most
/// once per <see cref="Quiet"/>, so a discussion about you does not become a stream of notifications.
/// </summary>
public sealed class WatchWords
{
    public static readonly TimeSpan Quiet = TimeSpan.FromMinutes(1);

    private readonly Dictionary<string, DateTimeOffset> _lastAlert = new(StringComparer.OrdinalIgnoreCase);
    private readonly (string Word, Regex Pattern)[] _words;

    public WatchWords(IEnumerable<string> words)
    {
        ArgumentNullException.ThrowIfNull(words);
        _words = [.. words.Select(w => w.Trim()).Where(w => w.Length >= 2).Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(w => (w, new Regex($@"(?<![\p{{L}}\p{{M}}\p{{N}}]){Regex.Escape(w).Replace("\\ ", @"\s+")}(?![\p{{L}}\p{{M}}\p{{N}}])",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(200))))];
    }

    public IReadOnlyList<string> Words => [.. _words.Select(w => w.Word)];

    /// <summary>Your full name and first name (not "me"), then the extra words, comma separated.</summary>
    public static IReadOnlyList<string> From(string myName, bool onMyName, string extraWords)
    {
        var words = new List<string>();
        var name = (myName ?? "").Trim();
        if (onMyName && name.Length > 0 && !name.Equals("me", StringComparison.OrdinalIgnoreCase))
        {
            words.Add(name);
            var first = name.Split(' ', StringSplitOptions.RemoveEmptyEntries)[0];
            if (!first.Equals(name, StringComparison.OrdinalIgnoreCase))
            {
                words.Add(first);
            }
        }

        words.AddRange((extraWords ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        return words;
    }

    /// <summary>The first watched word in <paramref name="text"/>, or null.</summary>
    public string? Find(string text)
    {
        foreach (var (word, pattern) in _words)
        {
            try
            {
                if (pattern.IsMatch(text ?? ""))
                {
                    return word;
                }
            }
            catch (RegexMatchTimeoutException)
            {
            }
        }

        return null;
    }

    /// <summary>The word to alert about for this line now, or null (no match, or that word alerted under a minute ago).</summary>
    public string? Alert(string text, DateTimeOffset now)
    {
        if (Find(text) is not { } word)
        {
            return null;
        }

        if (_lastAlert.TryGetValue(word, out var last) && now - last < Quiet)
        {
            return null;
        }

        _lastAlert[word] = now;
        return word;
    }
}
