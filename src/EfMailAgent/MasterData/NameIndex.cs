namespace EfMailAgent.MasterData;

/// <summary>
/// Complete: every word of the text is in the name, and the name has no "nélküli" that the text does not say.
/// Whole: also the other way round, the name says nothing that the text does not.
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

    /// <summary>Searched as written and, if it differs, as the list spells its compounds; every entry keeps its better result.</summary>
    public IReadOnlyList<NameHit> Find(NameParts query, int limit = 10)
    {
        var respelled = Respell(query.Words);
        IEnumerable<NameHit> hits = FindAsWritten(query);
        if (!respelled.SequenceEqual(query.Words))
        {
            hits = hits.Concat(FindAsWritten(query with { Words = respelled })).GroupBy(h => h.Index)
                .Select(g => g.OrderByDescending(h => h.Whole).ThenByDescending(h => h.Complete).ThenByDescending(h => h.Score).First());
        }
        return [.. hits.OrderByDescending(h => h.Score).ThenBy(h => h.Index).Take(limit)];
    }

    private List<NameHit> FindAsWritten(NameParts query)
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
                    complete && _wordIds[i].All(id => similarities.Any(s => s[id] >= MasterText.SameWord))
                             && _entries[i].Measures.All(m => query.Measures.Any(m.Fits)) && _entries[i].Sizes.All(query.Sizes.Contains)));
        }
        return hits;
    }

    /// <summary>
    /// Compounds are written together or apart as people like: "gyors kapocs" becomes "gyorskapocs" and "feederhorog" becomes
    /// "feeder horog" when the list knows it that way. "horgász" says nothing about an item.
    /// </summary>
    private IReadOnlyList<string> Respell(IReadOnlyList<string> words)
    {
        bool Known(string word) => _vocabulary.Contains(word, StringComparer.Ordinal);
        var result = new List<string>();
        for (var i = 0; i < words.Count; i++)
        {
            var word = words[i];
            if (i + 1 < words.Count && Known(word + words[i + 1]))
            {
                result.Add(word + words[++i]);
                continue;
            }
            if (Known(word))
            {
                result.Add(word);
                continue;
            }
            if (word == Generic)
                continue;
            var cut = Enumerable.Range(3, Math.Max(0, word.Length - 5))
                .FirstOrDefault(at => Known(word[at..]) && (word[..at] == Generic || Known(word[..at])));
            if (cut == 0)
                result.Add(word);
            else if (word[..cut] == Generic)
                result.Add(word[cut..]);
            else
                result.AddRange([word[..cut], word[cut..]]);
        }
        return result.Count > 0 ? result : words;
    }

    private const string Generic = "horgasz";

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
            return known && v != word && !related ? Math.Min(similarity, MasterText.Hint) : similarity;
        })];
    }

    /// <summary>
    /// True when the text describes something else than the entry (used to check a code): another measure, nothing in common,
    /// or a word (colour, flavour, kind) that the entry lacks while another entry has it together with all the rest. A word
    /// that fits no such entry is only a loose description: "feeder orsó" for a reel, when no feeder reel is sold.
    /// </summary>
    public bool Contradicts(int index, NameParts query)
    {
        var respelled = Respell(query.Words);
        return ContradictsAsWritten(index, query)
               && (respelled.SequenceEqual(query.Words) || ContradictsAsWritten(index, query with { Words = respelled }));
    }

    private bool ContradictsAsWritten(int index, NameParts query)
    {
        var entry = _entries[index];
        // A number of a kind that the name does not mention (breaking strength, weight) is extra information, unless another
        // entry fits the whole text with it.
        var odd = query.Measures.Where(m => !MeasureFits(m, entry)).ToList();
        if (odd.Any(m => m.Unit.Length == 0 ? entry.Measures.Count > 0 : entry.Measures.Any(e => e.Unit == m.Unit || e.Unit.Length == 0)))
            return true;
        if (query.Sizes.Any(s => !entry.Sizes.Contains(s)) && entry.Sizes.Count > 0)
            return true;
        if (query.Words.Count == 0)
            return false;
        if ((odd.Count > 0 || query.Sizes.Any(s => !entry.Sizes.Contains(s))) && Find(query, _entries.Length).Any(h => h.Complete && h.Index != index))
            return true;
        query = query with { Measures = [.. query.Measures.Except(odd)], Sizes = [.. query.Sizes.Where(entry.Sizes.Contains)] };

        var similarities = query.Words.Distinct().Select(Similarities).ToList();
        bool Has(int e, double[] word, double least = MasterText.SameWord) => _wordIds[e].Any(id => word[id] >= least);

        if (!similarities.Any(word => Has(index, word, MasterText.Hint)))
            return true;
        var matched = similarities.Where(word => Has(index, word)).ToList();
        foreach (var missing in similarities.Where(word => !Has(index, word)))
        {
            if (Enumerable.Range(0, _entries.Length).Any(e => e != index && Has(e, missing) && matched.All(word => Has(e, word)) && MeasuresFit(query, _entries[e])))
                return true;
        }
        var hits = Find(query, _entries.Length);
        var own = hits.FirstOrDefault(h => h.Index == index);
        return own is not { Complete: true } && hits.Count > 0 && hits[0].Complete && hits[0].Score > (own?.Score ?? 0) + 0.0001;
    }

    private static bool MeasuresFit(NameParts query, NameParts entry) =>
        query.Measures.All(m => MeasureFits(m, entry)) && query.Sizes.All(entry.Sizes.Contains);

    private static bool MeasureFits(Measure m, NameParts entry)
    {
        // A pack count in the text may be the ordered quantity, so it only matters when the name has one too.
        if (m.IsCount && entry.Measures.All(e => e.Unit != m.Unit))
            return true;
        // "10-es horog" is compared with the size in the name ("4-es"), not with any other number there ("10 cm").
        var sameKind = m.Unit.Length == 0 ? entry.Measures.Where(e => e.Unit.Length == 0).ToList() : [];
        return (sameKind.Count > 0 ? sameKind : entry.Measures).Any(m.Fits);
    }
}
