using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Sts2Rl.Inference;

/// <summary>
/// Controls which acquisition decisions respect the user's card/relic blacklist.
/// Never blocks playing, discarding, removing, upgrading, transforming, or enchanting already-owned cards.
/// </summary>
public enum BlacklistScope
{
    /// <summary>
    /// Permanent acquisitions only: shop cards/relics, reward relics/special cards, card rewards,
    /// treasure relics, Ancient relic offers, card bundles, Dolly's Mirror duplication, and non-combat ChooseACard.
    /// </summary>
    PermanentOnly = 0,

    /// <summary>
    /// Everything in <see cref="PermanentOnly"/> plus in-combat temporary ChooseACard offers (e.g. Discovery).
    /// </summary>
    AllAcquisitions = 1
}

public enum BlacklistItemKind
{
    Card = 0,
    Relic = 1
}

public readonly record struct BlacklistActionCandidate(
    int ActionIndex,
    BlacklistItemKind Kind,
    string ItemId,
    bool IsInCombatTemporary = false);

/// <summary>
/// User-configured card and relic acquisition blacklist (empty by default; persisted via ModStorage JSON).
/// </summary>
public sealed class AcquisitionBlacklist
{
    public BlacklistScope Scope { get; set; } = BlacklistScope.PermanentOnly;
    public List<string> CardIds { get; set; } = new();
    public List<string> RelicIds { get; set; } = new();

    [JsonIgnore]
    public bool IsEmpty => CardIds.Count == 0 && RelicIds.Count == 0;

    [JsonIgnore]
    public int TotalCount => CardIds.Count + RelicIds.Count;

    public static string NormalizeId(string? id)
        => string.IsNullOrWhiteSpace(id) ? string.Empty : id.Trim().ToUpperInvariant();

    public static BlacklistScope NormalizeScope(BlacklistScope scope)
        => scope == BlacklistScope.AllAcquisitions ? BlacklistScope.AllAcquisitions : BlacklistScope.PermanentOnly;

    public bool IsCardBanned(string? cardId) => ContainsId(CardIds, cardId);

    public bool IsRelicBanned(string? relicId) => ContainsId(RelicIds, relicId);

    public bool IsBanned(BlacklistItemKind kind, string? id)
        => kind == BlacklistItemKind.Relic ? IsRelicBanned(id) : IsCardBanned(id);

    public bool SetBanned(BlacklistItemKind kind, string? id, bool banned)
    {
        string norm = NormalizeId(id);
        if (norm.Length == 0)
        {
            return false;
        }
        List<string> list = kind == BlacklistItemKind.Relic ? RelicIds : CardIds;
        int idx = IndexOfId(list, norm);
        if (banned)
        {
            if (idx >= 0)
            {
                return false;
            }
            list.Add(norm);
            list.Sort(StringComparer.OrdinalIgnoreCase);
            return true;
        }
        if (idx < 0)
        {
            return false;
        }
        list.RemoveAt(idx);
        return true;
    }

    public void Clear()
    {
        CardIds.Clear();
        RelicIds.Clear();
    }

    public AcquisitionBlacklist Sanitize() => new()
    {
        Scope = NormalizeScope(Scope),
        CardIds = SanitizeIds(CardIds),
        RelicIds = SanitizeIds(RelicIds)
    };

    public AcquisitionBlacklist Clone() => Sanitize();

    private static bool ContainsId(List<string>? list, string? id)
        => IndexOfId(list, id) >= 0;

    private static int IndexOfId(List<string>? list, string? id)
    {
        if (list == null || list.Count == 0 || string.IsNullOrWhiteSpace(id))
        {
            return -1;
        }
        string trimmed = id.Trim();
        for (int i = 0; i < list.Count; i++)
        {
            if (string.Equals(list[i], trimmed, StringComparison.OrdinalIgnoreCase))
            {
                return i;
            }
        }
        return -1;
    }

    private static List<string> SanitizeIds(List<string>? raw)
    {
        if (raw == null || raw.Count == 0)
        {
            return new List<string>();
        }
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var clean = new List<string>(raw.Count);
        for (int i = 0; i < raw.Count; i++)
        {
            string norm = NormalizeId(raw[i]);
            if (norm.Length > 0 && seen.Add(norm))
            {
                clean.Add(norm);
            }
        }
        clean.Sort(StringComparer.OrdinalIgnoreCase);
        return clean;
    }
}

/// <summary>
/// Pure JSON codec for <see cref="AcquisitionBlacklist"/> (storage I/O is delegated to ModStorage by the host mod).
/// </summary>
public static class AcquisitionBlacklistCodec
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    public static AcquisitionBlacklist Deserialize(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return new AcquisitionBlacklist();
        }
        try
        {
            AcquisitionBlacklist? parsed = JsonSerializer.Deserialize<AcquisitionBlacklist>(json, JsonOptions);
            return parsed?.Sanitize() ?? new AcquisitionBlacklist();
        }
        catch
        {
            return new AcquisitionBlacklist();
        }
    }

    public static string Serialize(AcquisitionBlacklist blacklist)
    {
        ArgumentNullException.ThrowIfNull(blacklist);
        return JsonSerializer.Serialize(blacklist.Sanitize(), JsonOptions);
    }
}

/// <summary>
/// Process-wide live snapshot of the user's card/relic blacklist shared across co-installed mods
/// (<c>Sts2AiAutoPlay</c> and <c>Sts2AiTeammate</c>) inside the same AssemblyLoadContext.
/// </summary>
public static class SharedAcquisitionBlacklist
{
    private static readonly object Sync = new();
    private static AcquisitionBlacklist _current = new();
    private static bool _loaded;

    public static event Action<AcquisitionBlacklist>? Changed;

    public static bool IsLoaded
    {
        get
        {
            lock (Sync)
            {
                return _loaded;
            }
        }
    }

    public static AcquisitionBlacklist Current
    {
        get
        {
            lock (Sync)
            {
                return _current;
            }
        }
    }

    public static void Update(AcquisitionBlacklist blacklist)
    {
        ArgumentNullException.ThrowIfNull(blacklist);
        AcquisitionBlacklist snapshot = blacklist.Sanitize();
        Action<AcquisitionBlacklist>? handlers;
        lock (Sync)
        {
            _current = snapshot;
            _loaded = true;
            handlers = Changed;
        }
        if (handlers == null)
        {
            return;
        }
        foreach (Delegate d in handlers.GetInvocationList())
        {
            try
            {
                ((Action<AcquisitionBlacklist>)d)(snapshot);
            }
            catch
            {
            }
        }
    }

    public static void ResetForTests()
    {
        lock (Sync)
        {
            _current = new AcquisitionBlacklist();
            _loaded = false;
            Changed = null;
        }
    }
}

/// <summary>
/// Pure managed acquisition-blacklist matcher with mandatory-choice fallback (never masks all legal actions).
/// </summary>
public static class AcquisitionBlacklistRules
{
    /// <summary>
    /// Returns the distinct action indices matching <paramref name="blacklist"/> for the acting seat.
    /// When every legal action for the seat would be masked (mandatory choice with no Skip/Proceed),
    /// returns an empty list so the policy selects the least-bad option naturally instead of softlocking
    /// or arbitrarily forcing the last index.
    /// </summary>
    public static List<int> GetBannedActionIndices(
        IReadOnlyList<BlacklistActionCandidate> candidates,
        int localActionCount,
        AcquisitionBlacklist? blacklist)
    {
        var bans = new List<int>();
        if (blacklist == null || blacklist.IsEmpty || localActionCount <= 1 || candidates.Count == 0)
        {
            return bans;
        }

        bool includeCombatTemp = blacklist.Scope == BlacklistScope.AllAcquisitions;
        for (int i = 0; i < candidates.Count; i++)
        {
            BlacklistActionCandidate c = candidates[i];
            if (c.ActionIndex < 0)
            {
                continue;
            }
            if (c.IsInCombatTemporary && !includeCombatTemp)
            {
                continue;
            }
            if (blacklist.IsBanned(c.Kind, c.ItemId) && !bans.Contains(c.ActionIndex))
            {
                bans.Add(c.ActionIndex);
            }
        }

        return bans.Count < localActionCount ? bans : new List<int>();
    }
}
