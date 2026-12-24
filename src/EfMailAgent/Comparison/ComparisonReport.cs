using System.Globalization;
using System.Net;
using System.Text;
using EfMailAgent.Configuration;

namespace EfMailAgent.Comparison;

/// <summary>The numbers of one provider. Shares are null when there is nothing to divide by.</summary>
public sealed record ModeSummary(ModeRun Run)
{
    private readonly IReadOnlyList<LetterScore> _scored = [.. Run.Letters.Select(l => l.Score).OfType<LetterScore>()];

    private IEnumerable<ItemScore> Items => _scored.SelectMany(s => s.Items);
    private IEnumerable<ItemScore> Expected => Items.Where(i => i.Item != ItemResult.Extra);

    /// <summary>Items of the letters without a usable answer count as missing: a failed letter must not improve the result.</summary>
    private int FailedItems => Run.Letters.Where(l => l.Score is null).Sum(l => l.Letter.ItemCount);

    public int Letters => Run.Letters.Count;
    public int Failed => Run.Letters.Count(l => l.Score is null);
    public int Perfect => _scored.Count(s => s.Perfect);
    public int ItemCount => Expected.Count() + FailedItems;
    public int ItemsRight => Expected.Count(i => i.Item == ItemResult.Right);
    public int ItemsForReview => Expected.Count(i => i.Item == ItemResult.LeftForReview);
    public int ItemsWrong => Expected.Count(i => i.Item == ItemResult.Wrong);
    public int ItemsMissing => Expected.Count(i => i.Item == ItemResult.Missing) + FailedItems;
    public int ItemsExtra => Items.Count(i => i.Item == ItemResult.Extra);
    public int QuantitiesRight => Expected.Count(i => i.QuantityRight);
    public int Partners => _scored.Count(s => s.Partner is not null) + Failed;
    public int PartnersRight => _scored.Count(s => s.Partner == ItemResult.Right);
    public int PartnersWrong => _scored.Count(s => s.Partner == ItemResult.Wrong);
    public int Silent => Items.Count(i => i.Silent);
    public int NeedlessReview => Items.Count(i => i.NeedlessReview);
    public int Repaired => Run.Letters.Count(l => l.Repaired);
    public double AverageSeconds => Letters == 0 ? 0 : Run.Letters.Average(l => l.Seconds);
    public double MaxSeconds => Letters == 0 ? 0 : Run.Letters.Max(l => l.Seconds);
    public double TotalSeconds => Run.Letters.Sum(l => l.Seconds);
    public int InputTokens => Run.Letters.Sum(l => l.Usage?.PromptTokens ?? 0);
    public int OutputTokens => Run.Letters.Sum(l => l.Usage?.OutputTokens ?? 0);

    /// <summary>Only the paid API has a price; a subscription or an own machine costs nothing per letter.</summary>
    public decimal? CostUsd => LlmProviders.PaidApis.Contains(Run.Provider) && Run.Letters.Any(l => l.Usage?.CostUsd is not null) ? Run.Letters.Sum(l => l.Usage?.CostUsd ?? 0) : null;
}

/// <summary>One self-contained HTML page. It quotes lines of the letters, so everything is encoded and nothing is loaded.</summary>
public static class ComparisonReport
{
    private static readonly CultureInfo Hu = CultureInfo.GetCultureInfo("hu-HU");

    public static string Name(string provider) => provider switch
    {
        LlmProviders.ClaudeCli => "Claude előfizetéssel",
        LlmProviders.ClaudeApi => "Claude API-kulccsal",
        LlmProviders.ZaiApi => "Z.AI (GLM)",
        LlmProviders.MistralApi => "Mistral (EU)",
        LlmProviders.AlibabaApi => "Alibaba (Qwen)",
        LlmProviders.Ollama => "Helyi modell (Ollama)",
        LlmProviders.OpenAiCompatible => "Helyi modell (OpenAI-kompatibilis)",
        _ => "Szimuláció (mock)",
    };

    /// <summary>Label, value of one provider, explanation.</summary>
    public static IReadOnlyList<(string Label, Func<ModeSummary, string> Value, string Note)> Lines { get; } =
    [
        ("Lefutott levél", s => $"{s.Letters}{(s.Failed > 0 ? $", ebből {s.Failed} hibás" : "")}", "Hibás: nem jött használható válasz. A tételei hiányzónak számítanak."),
        ("Hibátlan levél", s => Share(s.Perfect, s.Letters), "Jó a partner, minden cikk és mennyiség, nincs hiányzó vagy fölösleges tétel."),
        ("Partner", s => Share(s.PartnersRight, s.Partners), "A partnerkód a várt. A tétel nélküli levél nem számít bele."),
        ("Cikk", s => Share(s.ItemsRight, s.ItemCount), "A cikkszám a várt, vagy szándékosan üres, mert a levél nem egyértelmű."),
        ("Mennyiség", s => Share(s.QuantitiesRight, s.ItemCount), "A mennyiség a várt, vagy szándékosan üres."),
        ("Rossz cikkszám", s => Number(s.ItemsWrong), "Másik cikk kódja került a sorba."),
        ("Emberre hagyott cikk", s => Number(s.ItemsForReview), "Lett volna egyértelmű cikkszám, de üres maradt, és ellenőrzendő."),
        ("Hiányzó tétel", s => Number(s.ItemsMissing), "A levélben benne van, az eredményben nincs."),
        ("Fölösleges tétel", s => Number(s.ItemsExtra), "Az eredményben van, a levél nem kéri."),
        ("Észrevétlen hiba", s => Number(s.Silent), "Hibás tétel „ok” jelöléssel, vagy hiányzó tétel. Ezt senki nem venné észre."),
        ("Fölösleges ellenőrzés", s => Number(s.NeedlessReview), "Jó sor, mégis ellenőrzendőnek jelölve."),
        ("Átlagos idő", s => $"{s.AverageSeconds.ToString("0.0", Hu)} mp", "Egy levél."),
        ("Leglassabb levél", s => $"{s.MaxSeconds.ToString("0.0", Hu)} mp", ""),
        ("Teljes idő", s => TimeSpan.FromSeconds(s.TotalSeconds).ToString(@"h\:mm\:ss", Hu), ""),
        ("Javító hívás", s => Number(s.Repaired), "Az első válasz formailag hibás volt."),
        ("Token (be, ki)", s => $"{Number(s.InputTokens)}, {Number(s.OutputTokens)}", ""),
        ("Költség", Cost, "Becslés a beállított árakból. Csak az API-nál van levelenkénti ár."),
        ("Költség 1000 levélre", s => s.CostUsd is { } cost && s.Letters > 0 ? $"{(cost / s.Letters * 1000).ToString("0.00", Hu)} USD" : "–", ""),
    ];

    public static string Share(int part, int whole) => whole == 0 ? "–" : $"{part}/{whole} ({(100.0 * part / whole).ToString("0.0", Hu)}%)";

    private static string Number(int value) => value.ToString("N0", Hu);

    private static string Cost(ModeSummary s) =>
        s.CostUsd is { } cost ? $"{cost.ToString("0.0000", Hu)} USD" : LlmProviders.PaidApis.Contains(s.Run.Provider) ? "ismeretlen ár" : s.Run.Provider == LlmProviders.ClaudeCli ? "az előfizetés keretéből" : "nincs";

    public static string Html(IReadOnlyList<ModeRun> runs, IReadOnlyList<SampleLetter> letters, string folder, DateTime madeAt)
    {
        var summaries = runs.Select(r => new ModeSummary(r)).ToList();
        var html = new StringBuilder($$"""
            <!DOCTYPE html>
            <html lang="hu"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width">
            <meta http-equiv="Content-Security-Policy" content="default-src 'none'; style-src 'unsafe-inline'">
            <title>Összehasonlító riport</title>
            <style>
            :root { color-scheme: light dark; --line: light-dark(#cfd9d9, #38484c); --soft: light-dark(#f2f6f6, #1b272a); --good: light-dark(#1c6b33, #8fd6a2); --bad: light-dark(#a3262a, #ff9d97); --mid: light-dark(#8a4b00, #f0bd70); }
            body { font: 16px/1.5 "Segoe UI", system-ui, sans-serif; margin: 0 auto; max-width: 1100px; padding: 28px 20px 60px; background: light-dark(#fff, #121b1d); color: light-dark(#142225, #e6eeee); }
            h1 { font-size: 1.8rem; margin: 0 0 4px; } h2 { font-size: 1.25rem; margin: 40px 0 10px; } h3 { font-size: 1rem; margin: 24px 0 8px; }
            .scroll { overflow-x: auto; } table { border-collapse: collapse; width: 100%; } th, td { text-align: left; vertical-align: top; padding: 8px 10px; border-bottom: 1px solid var(--line); }
            thead th { background: var(--soft); } td.n { font-variant-numeric: tabular-nums; white-space: nowrap; } .note { color: light-dark(#53676b, #a3b5b8); font-size: .88rem; }
            .good { color: var(--good); } .bad { color: var(--bad); font-weight: 600; } .mid { color: var(--mid); }
            </style></head><body>
            <h1>Összehasonlító riport</h1>
            <p class="note">{{E(madeAt.ToString("yyyy. MMMM d. HH:mm", Hu))}}, {{letters.Count}} levél, {{letters.Sum(l => l.ItemCount)}} elvárt tétel. Mappa: {{E(folder)}}</p>
            """);

        foreach (var run in runs.Where(r => r.Stopped is not null))
            html.Append($"<p class=\"bad\">{E(Title(run))}: {run.Letters.Count} levél után leállt. {E(run.Stopped!)}</p>");
        if (runs.Select(r => r.Letters.Count).Distinct().Count() > 1)
            html.Append("<p class=\"mid\">A módok nem ugyanannyi levelet futottak le, ezért az arányaik nem vethetők össze közvetlenül.</p>");

        html.Append("<h2>Összesítés</h2><div class=\"scroll\"><table><thead><tr><th>Mérőszám</th>");
        foreach (var run in runs)
            html.Append($"<th>{E(Name(run.Provider))}<br><span class=\"note\">{E(run.Model)}</span></th>");
        html.Append("</tr></thead><tbody>");
        foreach (var (label, value, note) in Lines)
        {
            html.Append($"<tr><td>{E(label)}{(note.Length > 0 ? $"<div class=\"note\">{E(note)}</div>" : "")}</td>");
            foreach (var summary in summaries)
                html.Append($"<td class=\"n\">{E(value(summary))}</td>");
            html.Append("</tr>");
        }
        html.Append("</tbody></table></div><h2>Levelenként</h2><div class=\"scroll\"><table><thead><tr><th>Levél</th><th>Fajta</th><th>Tétel</th>");
        foreach (var run in runs)
            html.Append($"<th>{E(Name(run.Provider))}<br><span class=\"note\">{E(run.Model)}</span></th>");
        html.Append("</tr></thead><tbody>");
        foreach (var letter in letters)
        {
            html.Append($"<tr><td>{E(letter.Name)}</td><td>{E(letter.Category.Replace('_', ' '))}</td><td class=\"n\">{letter.ItemCount}</td>");
            foreach (var run in runs)
                html.Append(Cell(run.Letters.FirstOrDefault(l => l.Letter.Name == letter.Name)));
            html.Append("</tr>");
        }
        html.Append("</tbody></table></div><h2>Eltérések</h2>");
        foreach (var run in runs)
            Differences(html, run);
        return html.Append("</body></html>").ToString();
    }

    private static string Cell(LetterRun? run)
    {
        if (run is null)
            return "<td class=\"note\">nem futott le</td>";
        var time = $"<div class=\"note\">{run.Seconds.ToString("0.0", Hu)} mp</div>";
        if (run.Score is not { } score)
            return $"<td class=\"bad\">hiba{time}</td>";
        var differences = score.Items.Count(i => i.Item != ItemResult.Right || !i.QuantityRight) + (score.Partner is null or ItemResult.Right ? 0 : 1);
        return score.Perfect ? $"<td class=\"good\">hibátlan{time}</td>"
            : $"<td class=\"{(score.Items.Any(i => i.Silent) ? "bad" : "mid")}\">{differences} eltérés{time}</td>";
    }

    private static void Differences(StringBuilder html, ModeRun run)
    {
        html.Append($"<h3>{E(Title(run))}</h3>");
        var rows = new StringBuilder();
        foreach (var letter in run.Letters)
        {
            void Row(string what, string text, string wanted, string got, bool silent) =>
                rows.Append($"<tr><td>{E(letter.Letter.Name)}</td><td>{E(what)}</td><td>{E(text)}</td><td>{E(wanted)}</td><td>{E(got)}</td><td class=\"{(silent ? "bad" : "mid")}\">{(silent ? "nem" : "igen")}</td></tr>");

            if (letter.Score is not { } score)
            {
                Row("nincs eredmény", letter.Error ?? "", "", "", false);
                continue;
            }
            if (score.Partner is not (null or ItemResult.Right))
                Row("partner", "", score.ExpectedPartner ?? "üres", score.ActualPartner ?? "üres", score.Items.Any(i => i.Silent));
            foreach (var item in score.Items)
            {
                if (item.Item is ItemResult.Missing or ItemResult.Extra)
                    Row(item.Item == ItemResult.Missing ? "hiányzó tétel" : "fölösleges tétel", item.Text, item.ExpectedCode ?? "–", item.ActualCode ?? "–", item.Silent);
                else if (item.Item != ItemResult.Right)
                    Row(item.Item == ItemResult.Wrong ? "rossz cikkszám" : "üres cikkszám", item.Text, item.ExpectedCode ?? "üres", item.ActualCode ?? "üres", item.Silent);
                if (!item.QuantityRight && item.Item is not (ItemResult.Missing or ItemResult.Extra))
                    Row("mennyiség", item.Text, Quantity(item.ExpectedQuantity), Quantity(item.ActualQuantity), item.Silent);
            }
        }
        html.Append(rows.Length == 0 ? "<p>Nincs eltérés.</p>"
            : $"<div class=\"scroll\"><table><thead><tr><th>Levél</th><th>Mi tér el</th><th>A levél szövege</th><th>Elvárt</th><th>Kapott</th><th>Jelezte a program?</th></tr></thead><tbody>{rows}</tbody></table></div>");
    }

    private static string Quantity(double? value) => value?.ToString("0.###", Hu) ?? "üres";

    public static string Title(ModeRun run) => $"{Name(run.Provider)}, {run.Model}";

    private static string E(string text) => WebUtility.HtmlEncode(text);
}
