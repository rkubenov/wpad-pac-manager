using System;
using System.Collections.Generic;

namespace WpadManager.Core.Storage
{
    // Line-by-line comparison of two texts: what restoring a version would change in the PAC.
    // Compares the generated text rather than the rules, because rule ids are new on every
    // import, and the text also covers order, the default action and preserved code.
    public static class LineDiff
    {
        private const int MaxCells = 4000000;   // cap on the comparison table (about 16 MB)

        public const string Gap = "...";

        // Only the differing lines: "- old line" / "+ new line", in order, with a Gap line
        // where unchanged lines were left out between them.
        public static List<string> Compare(string from, string to)
        {
            string[] a = Split(from), b = Split(to);
            int start = 0, endA = a.Length, endB = b.Length;
            while (start < endA && start < endB && a[start] == b[start]) start++;
            while (endA > start && endB > start && a[endA - 1] == b[endB - 1]) { endA--; endB--; }

            List<string> result = new List<string>();
            int n = endA - start, m = endB - start;
            int i = 0, j = 0;
            if ((long)n * m <= MaxCells)   // otherwise: everything in between as removed, then added
            {
                // common[x, y] = longest common subsequence of a[x..] and b[y..]
                int[,] common = new int[n + 1, m + 1];
                for (int x = n - 1; x >= 0; x--)
                    for (int y = m - 1; y >= 0; y--)
                        common[x, y] = a[start + x] == b[start + y]
                            ? common[x + 1, y + 1] + 1
                            : Math.Max(common[x + 1, y], common[x, y + 1]);
                while (i < n && j < m)
                {
                    if (a[start + i] == b[start + j])
                    {
                        i++; j++;
                        if (result.Count > 0 && result[result.Count - 1] != Gap) result.Add(Gap);
                    }
                    else if (common[i + 1, j] >= common[i, j + 1]) result.Add("- " + a[start + i++]);
                    else result.Add("+ " + b[start + j++]);
                }
            }
            while (i < n) result.Add("- " + a[start + i++]);
            while (j < m) result.Add("+ " + b[start + j++]);
            return result;
        }

        private static string[] Split(string s)
        {
            return (s ?? "").Replace("\r\n", "\n").Split('\n');
        }
    }
}
