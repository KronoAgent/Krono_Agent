using System.Text.RegularExpressions;

namespace Krono_Agent;

// Extractive TextRank, trained on the first prompt only. Keep source word order and identifiers.
internal static class LocalTitleModel
{
    static readonly HashSet<string> Common = new(
        "a an the and or of in to is for on with this that i you can could would please me my want need help how do it יש אני את אתה לי של על עם זה בבקשה צריך רוצה איך אפשר".Split(' '),
        StringComparer.OrdinalIgnoreCase);

    internal static string Summarize(string prompt)
    {
        var text = Regex.Replace(prompt[..Math.Min(prompt.Length, 4096)],
            @"^(?:(?:hello|hi|please|can you|could you|i want you to|help me|שלום|היי|בבקשה|אני רוצה שת|תוכל)[, ]+)+", "", RegexOptions.IgnoreCase);
        var words = Regex.Matches(text, @"[\p{L}\p{N}_]+(?:[.\-][\p{L}\p{N}_]+)*[+#]*").Cast<Match>().Take(180).ToArray();
        if (words.Length == 0) return prompt;
        if (words.Length <= 7 && text.Length <= 56) return char.ToUpperInvariant(text[0]) + text[1..];
        var ids = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var tokens = words.Select(w => {
            if (Common.Contains(w.Value)) return -1;
            ids.TryAdd(w.Value, ids.Count);
            return ids[w.Value];
        }).ToArray();
        var edges = ids.Values.Select(_ => new List<int>()).ToArray();
        for (int i = 0; i < tokens.Length; ++i)
            for (int j = i + 1; j < Math.Min(tokens.Length, i + 4); ++j) {
                int a = tokens[i], b = tokens[j];
                if (a < 0 || b < 0 || a == b) continue;
                edges[a].Add(b);
                edges[b].Add(a);
            }
        var rank = ids.Values.Select(_ => 1d).ToArray();
        for (int step = 0; step < 10; step++)
            rank = edges.Select(neighbors => .15 + .85 * neighbors.Sum(v => rank[v] / edges[v].Count)).ToArray();

        double best = 0;
        string title = text;
        for (int i = 0; i < words.Length; i++) {
            if (tokens[i] < 0) continue;
            var seen = new HashSet<int>();
            double score = 0;
            for (int j = i; j < Math.Min(i + 7, words.Length); j++) {
                int end = words[j].Index + words[j].Length;
                if (end - words[i].Index > 56 || j > i && words[j].Index > words[j-1].Index + words[j-1].Length + 1) break;
                if (tokens[j] < 0 || !seen.Add(tokens[j])) continue;
                score += rank[tokens[j]] + .5;
                var weight = score / (1 + .18 * i);
                if (weight <= best) continue;
                best = weight;
                title = text[words[i].Index..end];
            }
        }
        return title.Length == 0 ? prompt : char.ToUpperInvariant(title[0]) + title[1..];
    }
}
