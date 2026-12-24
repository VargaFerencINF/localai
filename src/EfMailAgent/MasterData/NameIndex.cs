namespace EfMailAgent.MasterData;

/// <summary>
/// Complete: every word of the text is in the name, and the name has no "nélküli" that the text does not say.
/// Whole: also the other way round, the text has every word of the name.
/// </summary>
public sealed record NameHit(int Index, double Score, bool Complete, bool Whole);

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
            similarities[w] = Similarities(words[w]);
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
                complete &= best >= MasterText.SameWord;
            }
            var score = sum / total;
            if (score >= MinScore && MeasuresFit(query, _entries[i]))
                hits.Add(new NameHit(i, score, complete && (!_entries[i].Words.Contains(Negation) || words.Contains(Negation)),
                    complete && _wordIds[i].All(id => similarities.Any(s => s[id] >= MasterText.SameWord))));
        }
        return [.. hits.OrderByDescending(h => h.Score).ThenBy(h => h.Index).Take(limit)];
    }

    /// <summary>
    /// How much a word is like each known word. A word that is known itself is not taken for the typo of another one
    /// ("sárga" is never "sárgi"), so different known words stay hints at most, apart from endings and compounds.
    /// </summary>
    private double[] Similarities(string word)
    {
        var known = _vocabulary.Contains(word, StringComparer.Ordinal);
        return [.. _vocabulary.Select(v =>
        {
            var similarity = MasterText.Similarity(word, v);
            var related = v.StartsWith(word, StringComparison.Ordinal) || word.StartsWith(v, StringComparison.Ordinal) || v.EndsWith(word, StringComparison.Ordinal) || word.EndsWith(v, StringComparison.Ordinal);
            return known && v != word && !related ? Math.Min(similarity, 0.6) : similarity;
        })];
    }

    /// <summary>
    /// True when the text describes something else than the entry (used to check a code): another measure, a word that the
    /// entry lacks but other entries have (colour, flavour, kind), or another entry that fits the text better.
    /// </summary>
    public bool Contradicts(int index, NameParts query)
    {
        if (!MeasuresFit(query, _entries[index]))
            return true;
        if (query.Words.Count == 0)
            return false;
        var similarities = query.Words.Distinct().Select(Similarities).ToList();
        if (similarities.Any(s => s.Any(v => v >= MasterText.SameWord) && !_wordIds[index].Any(id => s[id] >= MasterText.SameWord)))
            return true;
        if (!similarities.Any(s => _wordIds[index].Any(id => s[id] >= MasterText.SameWord)))
            return true;
        var hits = Find(query, _entries.Length);
        var own = hits.FirstOrDefault(h => h.Index == index);
        return hits.Count > 0 && hits[0].Complete && hits[0].Score > (own?.Score ?? 0) + 0.0001;
    }

    private static bool MeasuresFit(NameParts query, NameParts entry) =>
        // A pack count in the text may be the ordered quantity, so it only matters when the name has one too.
        query.Measures.All(m => m.Unit == Measure.Pack && entry.Measures.All(e => e.Unit != Measure.Pack) || entry.Measures.Any(m.Fits))
        && query.Sizes.All(entry.Sizes.Contains);
}
