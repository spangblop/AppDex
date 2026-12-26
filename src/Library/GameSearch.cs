using System;
using System.Linq;
using System.Text.RegularExpressions;

namespace GameShelf
{
    internal static class GameSearch
    {
        private static readonly Regex Words = new Regex(@"[\p{L}\p{Nd}]+", RegexOptions.Compiled);

        private const int MaxFuzzyLength = 32;
        private const int MaxEdits = 2;

        internal static string[] Tokens(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return Array.Empty<string>();
            return Words.Matches(text).Cast<Match>().Select(match => match.Value.ToUpperInvariant()).ToArray();
        }

        internal static int Score(string[] terms, string[] words)
        {
            int score = 0;
            foreach (string term in terms)
            {
                int best = 0;
                int limit = term.Length >= 7 ? MaxEdits : 1;
                bool? fuzzy = null;
                foreach (string word in words)
                {
                    if (word == term) { best = 5; break; }
                    if (best == 4) continue;
                    int at = word.IndexOf(term, StringComparison.Ordinal);
                    if (at == 0) best = 4;
                    else if (at > 0) best = 3;
                    else if (best == 0 && term.Length >= 4 && term.Length <= MaxFuzzyLength &&
                        Math.Abs(term.Length - word.Length) <= limit)
                    {
                        if (!fuzzy.HasValue) fuzzy = term.Any(char.IsLetter);
                        if (fuzzy.Value && Near(term, word, limit)) best = 1;
                    }
                }
                if (best == 0) return -1;
                score += best;
            }
            return score;
        }

        // Transpositions need the previous two rows.
        [ThreadStatic] private static int[] rows;

        private static bool Near(string term, string word, int limit)
        {
            const int stride = MaxFuzzyLength + MaxEdits + 1;
            var distance = rows ?? (rows = new int[stride * 3]);
            int older = 2 * stride, previous = 0, current = stride;
            for (int j = 0; j <= word.Length; j++) distance[j] = j;
            for (int i = 1; i <= term.Length; i++)
            {
                int minimum = distance[current] = i;
                // A match within the edit limit cannot leave this diagonal band.
                // Set guards explicitly because the three rows are reused across searches.
                int first = Math.Max(1, i - limit);
                int last = Math.Min(word.Length, i + limit);
                if (first > 1) distance[current + first - 1] = limit + 1;
                if (last < word.Length) distance[current + last + 1] = limit + 1;
                for (int j = first; j <= last; j++)
                {
                    int change = term[i - 1] == word[j - 1] ? 0 : 1;
                    int edits = Math.Min(distance[previous + j] + 1,
                        Math.Min(distance[current + j - 1] + 1, distance[previous + j - 1] + change));
                    if (i > 1 && j > 1 && term[i - 1] == word[j - 2] && term[i - 2] == word[j - 1])
                        edits = Math.Min(edits, distance[older + j - 2] + 1);
                    distance[current + j] = edits;
                    minimum = Math.Min(minimum, edits);
                }
                if (minimum > limit) return false;
                int spare = older;
                older = previous;
                previous = current;
                current = spare;
            }
            return distance[previous + word.Length] <= limit;
        }
    }
}
