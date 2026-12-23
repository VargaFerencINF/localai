namespace EfMailAgent.MasterData;

/// <summary>Complete: every word of the text is in the name, and the name has no "nélküli" that the text does not say.</summary>
public sealed record NameHit(int Index, double Score, bool Complete);

/// <summary>
/// Finds the entries whose name fits a text. Measures and letter sizes are strict: an entry that lacks one of the text is
/// out. Words are weighted by how rare they are. Everything that is equally good comes back, so the caller sees ambiguity.
/// </summary>
public sealed class NameIndex
{
    public const double MinScore = 0.55;
    private const double UnknownWordWeight = 2;
    private const string Negation = "nelkuli";

    private readonly NameParts[] _entries;
    private readonly int[][] _wordIds;
    private readonly string[] _vocabulary;
    private readonly double[] _weights;

    public NameIndex(IEnumerable<string> names)
    {
        _entries = [.. names.Select(MasterText.Split)];
        var ids = new Dictionary<string, int>(StringComparer.Ordinal);
        var counts = new List<int>();
        _wordIds = new int[_entries.Length][];
        for (var i = 0; i < _entries.Length; i++)
        {
            _wordIds[i] = [.. _entries[i].Words.Distinct().Select(word =>
            {
                if (!ids.TryGetValue(word, out var id))
                {
                    ids[word] = id = counts.Count;
                    counts.Add(0);
                }
                counts[id]++;
                return id;
            })];
        }
        _vocabulary = [.. ids.OrderBy(p => p.Value).Select(p => p.Key)];
        _weights = [.. counts.Select(c => Math.Min(5, Math.Log(1 + (double)_entries.Length / c)))];
    }

    public IReadOnlyList<NameHit> Find(string text, int limit = 10) => Find(MasterText.Split(text), limit);

    public IReadOnlyList<NameHit> Find(NameParts query, int limit = 10)
    {
        var words = query.Words.Distinct().ToArray();
        if (words.Length == 0)
            return [];

        // Each word is compared with the vocabulary once; the entries then only look the result up.
        var similarities = new double[words.Length][];
        var weights = new double[words.Length];
        for (var w = 0; w < words.Length; w++)
        {
            similarities[w] = [.. _vocabulary.Select(v => MasterText.Similarity(words[w], v))];
            var best = similarities[w].DefaultIfEmpty(0).Max();
            weights[w] = best == 0 ? UnknownWordWeight : _weights.Where((_, i) => similarities[w][i] == best).Max();
        }
        var total = weights.Sum();

        var hits = new List<NameHit>();
        for (var i = 0; i < _entries.Length; i++)
        {
            var sum = 0d;
            var complete = true;
            for (var w = 0; w < words.Length; w++)
            {
                var best = 0d;
                foreach (var id in _wordIds[i])
                    best = Math.Max(best, similarities[w][id]);
                sum += best * weights[w];
                complete &= best > 0;
            }
            var score = sum / total;
            if (score >= MinScore && MeasuresFit(query, _entries[i]))
                hits.Add(new NameHit(i, score, complete && (!_entries[i].Words.Contains(Negation) || words.Contains(Negation))));
        }
        return [.. hits.OrderByDescending(h => h.Score).ThenBy(h => h.Index).Take(limit)];
    }

    /// <summary>True when the text says nothing that the entry contradicts (used to check a code against its description).</summary>
    public bool Contradicts(int index, NameParts query)
    {
        if (!MeasuresFit(query, _entries[index]))
            return true;
        return query.Words.Count > 0
               && !query.Words.Any(w => _wordIds[index].Any(id => MasterText.Similarity(w, _vocabulary[id]) > 0));
    }

    private static bool MeasuresFit(NameParts query, NameParts entry) =>
        query.Measures.All(m => entry.Measures.Any(m.Fits)) && query.Sizes.All(entry.Sizes.Contains);
}
