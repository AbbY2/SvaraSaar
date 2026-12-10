using System.Text;
using System.Text.RegularExpressions;

namespace SvaraSaar.Core.Text;

/// <summary>
/// English meanings for common romanised Hindi office words, added next to the word before text is turned into a
/// meaning vector ("kharcha 5 lakh" → "kharcha (expense cost spending budget) 5 lakh"). The multilingual model understands
/// Devanagari Hindi and English, but not romanised Hindi words, which is how speech recognition often writes
/// Hinglish. Used for meaning search only: stored text is never changed.
/// </summary>
public static partial class HinglishGloss
{
    /// <summary>Changes when the glossary changes, so older vectors are made again.</summary>
    public const string Version = "hinglish-gloss-1";

    private static readonly Dictionary<string, string> Words = Build(
        ("kharcha kharche kharch lagat", "expense cost spending budget"), ("bajat", "budget"), ("paisa paise", "money payment funds"), ("bhugtan", "payment"),
        ("hisaab hisab", "accounts"), ("daam keemat kimat", "price"), ("mehenga mehnga mehngi", "expensive"), ("sasta sasti", "cheap"),
        ("nuksaan nuksan", "loss"), ("fayda faayda", "profit benefit"), ("kamai", "revenue earnings"), ("sauda", "deal"),
        ("kharid kharidna kharidenge", "buy purchase"), ("bech bechna bechenge", "sell"), ("grahak", "customer client"),
        ("chhutti chutti", "leave holiday"), ("naukri", "job"), ("tankhwah tankha", "salary"),
        ("jaldi turant fauran", "soon urgent quickly"), ("der", "delay late"), ("intezaar intazar", "wait"),
        ("kaam", "work task"), ("baat baatein", "discussion"), ("faisla", "decision decided"), ("tay", "agreed decided"),
        ("manzoor manjoor", "approved accepted"), ("mana manaa", "refused"), ("pakka", "confirmed"), ("shayad", "maybe"),
        ("vaada wada", "promise"), ("zaroori zaruri", "required important"), ("sawal", "question"), ("jawab", "answer"),
        ("masla dikkat dikkatein pareshani samasya", "problem issue trouble"), ("galti", "mistake error"), ("gadbad garbar", "error fault"),
        ("kharab", "broken"), ("theek thik", "fixed fine"), ("chalu", "running live"), ("shuru", "start"),
        ("khatam", "finished done"), ("band bandh", "closed stopped"), ("khul khulna", "open"),
        ("dheere dheema dheemi", "slow"), ("tez", "fast"), ("mushkil", "difficult"), ("asaan", "easy"),
        ("bhej bhejna bhejo bhejega bhejegi bhejunga bhejenge", "send"), ("dekh dekhna dekho dekhega dekhegi", "check look"),
        ("bata batana batao batayega", "tell inform"), ("jaanch janch", "test check"), ("sudhar sudharna", "improve fix"),
        ("bana banana banao", "build make"), ("hata hatana hatao", "remove delete"), ("jod jodna jodo", "add"),
        ("badal badalna badlo", "change"), ("bhool bhoola", "forgot"), ("yaad", "remember reminder"),
        ("hafta hafte", "week"), ("mahina mahine", "month"), ("saal", "year"), ("subah", "morning"), ("shaam", "evening"),
        ("naya nayi naye", "new"), ("purana purani", "old"), ("zyada jyada", "more"), ("kam", "less"));

    public static string Expand(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return text ?? "";
        }

        var sb = new StringBuilder(text.Length + 32);
        var last = 0;
        foreach (Match m in Word().Matches(text))
        {
            if (Words.TryGetValue(m.Value.ToLowerInvariant(), out var gloss))
            {
                sb.Append(text, last, m.Index + m.Length - last).Append(" (").Append(gloss).Append(')');
                last = m.Index + m.Length;
            }
        }

        return last == 0 ? text : sb.Append(text, last, text.Length - last).ToString();
    }

    private static Dictionary<string, string> Build(params (string Words, string Gloss)[] entries)
    {
        var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (words, gloss) in entries)
        {
            foreach (var w in words.Split(' '))
            {
                d[w] = gloss;
            }
        }

        return d;
    }

    [GeneratedRegex(@"(?<![\p{L}\p{N}])[A-Za-z]+(?![\p{L}\p{N}])", RegexOptions.CultureInvariant)]
    private static partial Regex Word();
}
