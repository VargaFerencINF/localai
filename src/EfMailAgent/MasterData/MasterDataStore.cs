using System.Text;

namespace EfMailAgent.MasterData;

public sealed record MasterItem(string Code, string Name, string? Unit);

public sealed record MasterPartner(string Code, string Name, string? Email);

/// <summary>One loaded list with its search index. Error is set when the file exists but cannot be used.</summary>
public sealed class MasterList<T>(IReadOnlyList<T> rows, Func<T, string> code, Func<T, string> name, string? error, DateTimeOffset? changedAt)
{
    private readonly Dictionary<string, int> _codes = rows.Select((r, i) => (Key: MasterText.ExactCode(code(r)), i)).GroupBy(p => p.Key).ToDictionary(g => g.Key, g => g.First().i);
    private readonly ILookup<string, int> _looseCodes = rows.Select((r, i) => (Key: MasterText.Code(code(r)), i)).ToLookup(p => p.Key, p => p.i);

    public IReadOnlyList<T> Rows { get; } = rows;
    public NameIndex Names { get; } = new(rows.Select(name));
    public string? Error { get; } = error;
    public DateTimeOffset? ChangedAt { get; } = changedAt;

    /// <summary>False: there is no such file, so the lookup is simply off.</summary>
    public bool Exists => ChangedAt is not null;

    /// <summary>The code as written, or with other punctuation when only one item can be meant.</summary>
    public int? IndexOfCode(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;
        if (_codes.TryGetValue(MasterText.ExactCode(text), out var exact))
            return exact;
        var similar = _looseCodes[MasterText.Code(text)].Where(i => MasterText.SameDigitGroups(text, code(Rows[i]))).Take(2).ToList();
        return similar.Count == 1 ? similar[0] : null;
    }
}

/// <summary>
/// Item and partner list from the "torzs" folder of the data directory: cikkek.csv (cikkszam;megnevezes;egyseg) and
/// partnerek.csv (partnerkod;nev;email). A changed file is noticed at the next use, no restart needed.
/// </summary>
public sealed class MasterDataStore(string folder)
{
    public const string ItemsFile = "cikkek.csv";
    public const string PartnersFile = "partnerek.csv";

    private static readonly string[] CodeNames = ["cikkszam", "cikkkod", "kod", "partnerkod", "vevokod", "azonosito"];
    private static readonly string[] NameNames = ["megnevezes", "nev", "cikknev", "partnernev", "leiras"];
    private static readonly string[] UnitNames = ["egyseg", "mennyisegiegyseg", "me"];
    private static readonly string[] EmailNames = ["email", "emailcim"];

    private readonly object _lock = new();
    private (DateTime Stamp, long Length, MasterList<MasterItem> List)? _items;
    private (DateTime Stamp, long Length, MasterList<MasterPartner> List)? _partners;

    public string Folder { get; } = folder;

    public MasterList<MasterItem> Items
    {
        get
        {
            lock (_lock)
                return Load(ItemsFile, ref _items, c => new MasterItem(c.Code, c.Name, c.Unit), i => i.Code, i => i.Name);
        }
    }

    public MasterList<MasterPartner> Partners
    {
        get
        {
            lock (_lock)
                return Load(PartnersFile, ref _partners, c => new MasterPartner(c.Code, c.Name, c.Email), p => p.Code, p => MasterText.WithoutLegalForm(p.Name));
        }
    }

    /// <summary>Checks the content and replaces the file; the previous one stays as .bak. Returns the error or null.</summary>
    public string? Replace(string file, byte[] content)
    {
        if (file is not (ItemsFile or PartnersFile))
            return "Ismeretlen törzsfájl.";
        try
        {
            Parse(content);
        }
        catch (FormatException ex)
        {
            return ex.Message;
        }
        lock (_lock)
        {
            Directory.CreateDirectory(Folder);
            var path = Path.Combine(Folder, file);
            File.WriteAllBytes(path + ".tmp", content);
            if (File.Exists(path))
                File.Copy(path, path + ".bak", overwrite: true);
            File.Move(path + ".tmp", path, overwrite: true);
            _items = file == ItemsFile ? null : _items;
            _partners = file == PartnersFile ? null : _partners;
        }
        return null;
    }

    private MasterList<T> Load<T>(string file, ref (DateTime Stamp, long Length, MasterList<T> List)? cache, Func<Columns, T> create, Func<T, string> code, Func<T, string> name)
    {
        var info = new FileInfo(Path.Combine(Folder, file));
        if (!info.Exists)
        {
            cache = null;
            return new MasterList<T>([], code, name, null, null);
        }
        if (cache is { } c && c.Stamp == info.LastWriteTimeUtc && c.Length == info.Length)
            return c.List;

        MasterList<T> list;
        try
        {
            list = new MasterList<T>([.. Parse(File.ReadAllBytes(info.FullName)).Select(create)], code, name, null, info.LastWriteTimeUtc);
        }
        catch (Exception ex) when (ex is FormatException or IOException or UnauthorizedAccessException)
        {
            return new MasterList<T>([], code, name, $"{file}: {ex.Message}", info.LastWriteTimeUtc); // not cached: tried again next time
        }
        cache = (info.LastWriteTimeUtc, info.Length, list);
        return list;
    }

    private sealed record Columns(string Code, string Name, string? Unit, string? Email);

    private static List<Columns> Parse(byte[] content)
    {
        var rows = ReadCsv(Decode(content));
        if (rows.Count == 0)
            throw new FormatException("A fájl üres.");
        var header = rows[0].Select(h => string.Concat(MasterText.Fold(h).Where(char.IsAsciiLetter))).ToList();
        int Column(string[] names) => header.FindIndex(names.Contains);
        var (code, name, unit, email) = (Column(CodeNames), Column(NameNames), Column(UnitNames), Column(EmailNames));
        if (code < 0 || name < 0)
            throw new FormatException("Az első sorban nincs kód és megnevezés oszlop (pl. cikkszam;megnevezes;egyseg vagy partnerkod;nev;email).");

        var result = new List<Columns>();
        var seen = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var i = 1; i < rows.Count; i++)
        {
            string? Cell(int column) => column >= 0 && column < rows[i].Count && rows[i][column].Trim() is { Length: > 0 } text ? text : null;
            if (rows[i].All(string.IsNullOrWhiteSpace))
                continue;
            if (Cell(code) is not { } codeText || Cell(name) is not { } nameText)
                throw new FormatException($"A(z) {i + 1}. sorban hiányzik a kód vagy a megnevezés.");
            if (!seen.TryAdd(MasterText.ExactCode(codeText), i + 1))
                throw new FormatException($"A(z) {i + 1}. sor kódja már szerepel a(z) {seen[MasterText.ExactCode(codeText)]}. sorban: {codeText}");
            result.Add(new Columns(codeText, nameText, Cell(unit), Cell(email)));
        }
        return result.Count > 0 ? result : throw new FormatException("A fájlban csak fejléc van.");
    }

    /// <summary>UTF-8, or the Hungarian Windows code page that Excel uses for plain CSV.</summary>
    private static string Decode(byte[] content)
    {
        try
        {
            return new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(content).TrimStart('\uFEFF');
        }
        catch (DecoderFallbackException)
        {
            return CodePagesEncodingProvider.Instance.GetEncoding(1250)!.GetString(content);
        }
    }

    private static List<List<string>> ReadCsv(string text)
    {
        var firstLine = text.Split('\n')[0];
        var delimiter = new[] { ';', '\t', ',' }.MaxBy(d => firstLine.Count(c => c == d));
        var rows = new List<List<string>>();
        var row = new List<string>();
        var cell = new StringBuilder();
        var quoted = false;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (quoted)
            {
                if (c != '"')
                    cell.Append(c);
                else if (i + 1 < text.Length && text[i + 1] == '"')
                    cell.Append(text[i++]);
                else
                    quoted = false;
            }
            else if (c == '"' && cell.Length == 0)
                quoted = true;
            else if (c == delimiter)
                EndCell();
            else if (c == '\n')
                EndRow();
            else if (c != '\r')
                cell.Append(c);
        }
        if (cell.Length > 0 || row.Count > 0)
            EndRow();
        return rows;

        void EndCell()
        {
            row.Add(cell.ToString());
            cell.Clear();
        }

        void EndRow()
        {
            EndCell();
            rows.Add(row);
            row = [];
        }
    }
}
