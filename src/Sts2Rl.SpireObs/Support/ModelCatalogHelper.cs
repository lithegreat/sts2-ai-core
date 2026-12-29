using System;
using System.Collections.Generic;
using System.Text;
using MegaCrit.Sts2.Core.Localization;
using MegaCrit.Sts2.Core.Models;
using SpireAdvisor.Decisions;
using SpireHost.Obs.Vocab;
using Sts2Rl.Inference;

namespace Sts2Rl.SpireObs;

public readonly record struct CatalogItemEntry(
    BlacklistItemKind Kind,
    string Id,
    string DisplayName,
    bool IsModded);

/// <summary>
/// Safely enumerates all loaded vanilla and third-party modded cards and relics from <see cref="ModelDb.All"/>
/// for the in-game Settings / Blacklist search UI.
/// </summary>
public static class ModelCatalogHelper
{
    public static List<CatalogItemEntry> CollectAll(VocabSet? vocab = null)
    {
        var seen = new HashSet<(BlacklistItemKind, string)>();
        var items = new List<CatalogItemEntry>(512);
        try
        {
            foreach (AbstractModel? m in ModelDb.All)
            {
                if (m == null)
                {
                    continue;
                }
                try
                {
                    ModelId? id = m.Id;
                    string entry = id?.Entry ?? string.Empty;
                    if (string.IsNullOrWhiteSpace(entry) || VocabExport.IsMock(m))
                    {
                        continue;
                    }

                    if (m is RelicModel relic)
                    {
                        string norm = AcquisitionBlacklist.NormalizeId(entry);
                        if (!seen.Add((BlacklistItemKind.Relic, norm)))
                        {
                            continue;
                        }
                        string title = FormatRelicTitle(relic);
                        bool isModded = vocab != null && vocab.Has("relic") && !vocab["relic"].Index.ContainsKey(entry);
                        items.Add(new CatalogItemEntry(BlacklistItemKind.Relic, norm, title, isModded));
                    }
                    else if (m is CardModel card)
                    {
                        string norm = AcquisitionBlacklist.NormalizeId(entry);
                        if (!seen.Add((BlacklistItemKind.Card, norm)))
                        {
                            continue;
                        }
                        string title = Labels.Card(card);
                        if (string.IsNullOrWhiteSpace(title) || title == "?")
                        {
                            title = norm;
                        }
                        bool isModded = vocab != null && vocab.Has("card") && !vocab["card"].Index.ContainsKey(entry);
                        items.Add(new CatalogItemEntry(BlacklistItemKind.Card, norm, title, isModded));
                    }
                }
                catch
                {
                    // Guard against broken dynamic titles or third-party mod models.
                }
            }
        }
        catch
        {
        }

        items.Sort(static (a, b) =>
        {
            int byName = StringComparer.CurrentCultureIgnoreCase.Compare(a.DisplayName, b.DisplayName);
            if (byName != 0)
            {
                return byName;
            }
            int byKind = a.Kind.CompareTo(b.Kind);
            return byKind != 0 ? byKind : StringComparer.OrdinalIgnoreCase.Compare(a.Id, b.Id);
        });
        return items;
    }

    public static string FormatRelicTitle(RelicModel? relic)
    {
        if (relic == null)
        {
            return "?";
        }
        string text = FormatLocString(relic.Title);
        return string.IsNullOrWhiteSpace(text) ? (relic.Id?.Entry ?? "?") : text;
    }

    private static string FormatLocString(LocString? s)
    {
        if (s == null || s.IsEmpty)
        {
            return string.Empty;
        }
        string raw;
        try
        {
            raw = s.GetFormattedText();
        }
        catch
        {
            try
            {
                raw = s.GetRawText() ?? s.LocEntryKey ?? string.Empty;
            }
            catch
            {
                raw = s.LocEntryKey ?? string.Empty;
            }
        }
        if (string.IsNullOrEmpty(raw))
        {
            return string.Empty;
        }
        var sb = new StringBuilder(raw.Length);
        int depth = 0;
        foreach (char ch in raw)
        {
            if (ch == '[')
            {
                depth++;
                continue;
            }
            if (ch == ']' && depth > 0)
            {
                depth--;
                continue;
            }
            if (depth == 0)
            {
                sb.Append(ch);
            }
        }
        return sb.ToString().Trim();
    }
}
