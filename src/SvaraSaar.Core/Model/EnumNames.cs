using System.Text;

namespace SvaraSaar.Core.Model;

/// <summary>Enum values as snake_case text, the form used in the database, JSON and prompts.</summary>
public static class EnumNames
{
    /// <summary>BugExplanation -> "bug_explanation".</summary>
    public static string ToText<T>(T value)
        where T : struct, Enum
    {
        var name = value.ToString();
        var sb = new StringBuilder(name.Length + 4);
        for (var i = 0; i < name.Length; i++)
        {
            if (char.IsUpper(name[i]) && i > 0)
            {
                sb.Append('_');
            }

            sb.Append(char.ToLowerInvariant(name[i]));
        }

        return sb.ToString();
    }

    /// <summary>"bug_explanation" -> BugExplanation; null when the text is not a defined value.</summary>
    public static T? Parse<T>(string? text)
        where T : struct, Enum =>
        !string.IsNullOrWhiteSpace(text) &&
        Enum.TryParse<T>(text.Replace("_", "", StringComparison.Ordinal), ignoreCase: true, out var v) &&
        Enum.IsDefined(v)
            ? v
            : null;
}
