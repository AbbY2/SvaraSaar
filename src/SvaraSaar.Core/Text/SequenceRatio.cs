namespace SvaraSaar.Core.Text;

/// <summary>
/// Ratcliff/Obershelp similarity, the same measure as Python's <c>difflib.SequenceMatcher.ratio()</c>
/// (without its "autojunk" rule, which only applies to strings of 200+ characters). PA's thresholds
/// (0.6, 0.75, 0.8, 0.85) were tuned against this measure, so we keep it.
/// </summary>
public static class SequenceRatio
{
    public static double Ratio(string a, string b)
    {
        ArgumentNullException.ThrowIfNull(a);
        ArgumentNullException.ThrowIfNull(b);
        var total = a.Length + b.Length;
        return total == 0 ? 1.0 : 2.0 * MatchingCharacters(a, b) / total;
    }

    /// <summary>Total length of the matching blocks: longest common substring, then recurse left and right.</summary>
    public static int MatchingCharacters(string a, string b)
    {
        var matches = 0;
        var pending = new Stack<(int ALo, int AHi, int BLo, int BHi)>();
        pending.Push((0, a.Length, 0, b.Length));
        while (pending.Count > 0)
        {
            var (alo, ahi, blo, bhi) = pending.Pop();
            var (i, j, k) = LongestMatch(a, alo, ahi, b, blo, bhi);
            if (k == 0)
            {
                continue;
            }

            matches += k;
            if (alo < i && blo < j)
            {
                pending.Push((alo, i, blo, j));
            }

            if (i + k < ahi && j + k < bhi)
            {
                pending.Push((i + k, ahi, j + k, bhi));
            }
        }

        return matches;
    }

    /// <summary>Longest common block; ties go to the earliest start in a, then in b (as difflib).</summary>
    private static (int I, int J, int K) LongestMatch(string a, int alo, int ahi, string b, int blo, int bhi)
    {
        int bestI = alo, bestJ = blo, bestK = 0;
        var width = bhi - blo + 1;
        var prev = new int[width];
        var cur = new int[width];
        for (var i = alo; i < ahi; i++)
        {
            for (var j = blo; j < bhi; j++)
            {
                var col = j - blo + 1;
                if (a[i] == b[j])
                {
                    var k = prev[col - 1] + 1;
                    cur[col] = k;
                    if (k > bestK)
                    {
                        bestI = i - k + 1;
                        bestJ = j - k + 1;
                        bestK = k;
                    }
                }
                else
                {
                    cur[col] = 0;
                }
            }

            (prev, cur) = (cur, prev);
            Array.Clear(cur);
        }

        return (bestI, bestJ, bestK);
    }
}
