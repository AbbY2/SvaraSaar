using System.Text.RegularExpressions;

namespace SvaraSaar.Core.Text;

/// <summary>
/// Masks personal identifiers in transcript text before it is stored: card numbers (Luhn-checked), Aadhaar
/// numbers, PAN, phone numbers, email addresses and spoken OTPs. Digits read out as words are not caught;
/// the note-maker's own rule ("never write down secrets") is the second line of defence.
/// </summary>
public static partial class Redactor
{
    public static string Redact(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return text ?? "";
        }

        var t = Email().Replace(text, "[email]");
        t = Otp().Replace(t, m => m.Groups["lead"].Value + "[OTP]");
        t = CardLike().Replace(t, m => Luhn(Digits(m.Value)) ? "[card]" : m.Value);
        t = Aadhaar().Replace(t, "[Aadhaar]");
        t = Pan().Replace(t, "[PAN]");
        t = Phone().Replace(t, "[phone]");
        return t;
    }

    private static string Digits(string s) => new([.. s.Where(char.IsAsciiDigit)]);

    private static bool Luhn(string digits)
    {
        if (digits.Length is < 13 or > 19)
        {
            return false;
        }

        var sum = 0;
        for (var i = 0; i < digits.Length; i++)
        {
            var d = digits[digits.Length - 1 - i] - '0';
            if (i % 2 == 1)
            {
                d *= 2;
                if (d > 9)
                {
                    d -= 9;
                }
            }

            sum += d;
        }

        return sum % 10 == 0;
    }

    [GeneratedRegex(@"[\w.+-]+@[\w-]+\.[\w.-]+", RegexOptions.CultureInvariant)]
    private static partial Regex Email();

    // "OTP is 482913", "OTP 4829", "code hai 123456"
    [GeneratedRegex(@"(?<lead>\b(?:otp|o\.t\.p\.?|verification code|code)\b\W{0,3}(?:is|hai|:)?\W{0,3})\d{4,8}\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Otp();

    [GeneratedRegex(@"\b(?:\d[ -]?){12,18}\d\b", RegexOptions.CultureInvariant)]
    private static partial Regex CardLike();

    // 12 digits, first 2-9, often read in groups of four.
    [GeneratedRegex(@"\b[2-9]\d{3}[ -]?\d{4}[ -]?\d{4}\b", RegexOptions.CultureInvariant)]
    private static partial Regex Aadhaar();

    // ABCDE1234F
    [GeneratedRegex(@"\b[A-Z]{5}\d{4}[A-Z]\b", RegexOptions.CultureInvariant)]
    private static partial Regex Pan();

    // +91 98765 43210, 098765-43210, 9876543210, and other 10+ digit numbers with an optional country code.
    [GeneratedRegex(@"(?<![\w])(?:\+?\d{1,3}[ -]?)?(?:0)?[6-9]\d{4}[ -]?\d{5}(?![\w])|(?<![\w])\+\d{1,3}[ -]?\d{3,4}[ -]?\d{3,4}[ -]?\d{3,4}(?![\w])", RegexOptions.CultureInvariant)]
    private static partial Regex Phone();
}
