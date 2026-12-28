using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Multiplayer;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Multiplayer.Game;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;

namespace SpireHost.Driver;

// The members of the host's RunContext / EpisodeCounters that the encoder (HostSrc, unmodified) reads, implemented for
// the real client (both singleplayer and multiplayer co-op using public UI-visible synchronizer state only).

/// <summary>Public win history (obs O3, GLOBAL 44-48): the host counts CombatManager.CombatWon; see SpireAdvisor.Game.WinHistory.</summary>
public sealed class EpisodeCounters
{
    public long CombatsWon;
    public int ElitesWon;
    public int BossesWon;
    public int LastWonRoomType = -1;
    public int LastWonTotalFloor = -1;
}

public sealed class RunContext
{
    // Share public draw-pile knowledge per live RunState so co-installed mods (e.g. Sts2AiAutoPlay and
    // Sts2AiTeammate) constructing separate RunContext wrappers for the same run observe identical
    // DrawKnowledgeTracker updates without overwriting one another.
    private static readonly ConditionalWeakTable<RunState, DrawPileKnowledge> SharedDrawKnowledge = new();

    public RunContext(RunState run, EpisodeCounters counters)
    {
        Run = run;
        Counters = counters;
        DrawKnowledge = run != null
            ? SharedDrawKnowledge.GetValue(run, static _ => new DrawPileKnowledge())
            : new DrawPileKnowledge();
    }

    public RunState Run { get; }

    public RunManager RunManager => RunManager.Instance;

    public EpisodeCounters Counters { get; }

    /// <summary>Public draw-pile position knowledge maintained by read-only Harmony hooks (DrawKnowledgeTracker).</summary>
    public DrawPileKnowledge DrawKnowledge { get; }

    public bool IntentPerformed(Creature enemy) => SpireAdvisor.Game.IntentTracker.IntentPerformed(enemy);

    /// <summary>Public queued-potion flag shown on the local/teammate potion belt.</summary>
    public bool IsPotionQueued(PotionModel potion) => potion.IsQueued;

    /// <summary>
    /// Public per-seat open screen kind (obs erratum H5, GLOBAL 52-55) derived strictly from UI-visible
    /// multiplayer state (PeerInputSynchronizer screen type, CombatManager, and current room).
    /// </summary>
    public DecisionKind SeatScreen(int seat)
    {
        IReadOnlyList<Player> players = Run.Players;
        if (seat < 0 || seat >= players.Count)
        {
            return DecisionKind.None;
        }
        try
        {
            if (CombatManager.Instance?.IsInProgress == true)
            {
                return DecisionKind.Combat;
            }
            Player player = players[seat];
            RunManager? rm = RunManager.Instance;
            if (rm?.InputSynchronizer is { } inputSync)
            {
                NetScreenType screen = inputSync.GetScreenType(player.NetId);
                switch (screen)
                {
                    case NetScreenType.Rewards:
                        return DecisionKind.Reward;
                    case NetScreenType.Map:
                        return DecisionKind.Map;
                    case NetScreenType.SharedRelicPicking:
                        return DecisionKind.Treasure;
                    case NetScreenType.CardSelection:
                        return DecisionKind.CardSelect;
                }
            }
            AbstractRoom? room = Run.CurrentRoom;
            return room switch
            {
                MapRoom => DecisionKind.Map,
                EventRoom => DecisionKind.Event,
                MerchantRoom => DecisionKind.Shop,
                RestSiteRoom => DecisionKind.Rest,
                TreasureRoom => DecisionKind.Treasure,
                _ => DecisionKind.None,
            };
        }
        catch
        {
            return DecisionKind.None;
        }
    }

    /// <summary>
    /// Public per-seat status bitmask (obs erratum H5, GLOBAL 56-59) derived strictly from UI-visible
    /// multiplayer synchronizers (map open/votes, shared event votes, treasure relic votes, rest done).
    /// </summary>
    public int SeatStatusBits(int seat)
    {
        IReadOnlyList<Player> players = Run.Players;
        if (seat < 0 || seat >= players.Count)
        {
            return 0;
        }
        Player player = players[seat];
        RunManager? rm = RunManager.Instance;
        int bits = 0;

        try
        {
            if (CombatManager.Instance?.IsInProgress != true
                && rm?.InputSynchronizer is { } inputSync
                && inputSync.GetScreenType(player.NetId) == NetScreenType.Map)
            {
                bits |= (int)SeatStatus.Proceeded;
            }
        }
        catch { }

        try
        {
            if (rm?.MapSelectionSynchronizer is { } mapSync && mapSync.GetVote(player).HasValue)
            {
                bits |= (int)SeatStatus.VotedMap;
            }
        }
        catch { }

        try
        {
            if (Run.CurrentRoom is EventRoom
                && rm?.EventSynchronizer is { } evSync
                && evSync.GetPlayerVote(player).HasValue)
            {
                bits |= (int)SeatStatus.VotedSharedPage;
            }
        }
        catch { }

        try
        {
            if (Run.CurrentRoom is TreasureRoom
                && rm?.TreasureRoomRelicSynchronizer is { } trSync
                && trSync.CurrentRelics != null)
            {
                TreasureRoomRelicSynchronizer.PlayerVote? vote = trSync.GetPlayerVote(player);
                if (vote != null && vote.voteReceived)
                {
                    bits |= (int)SeatStatus.VotedTreasure;
                }
            }
        }
        catch { }

        try
        {
            if (Run.CurrentRoom is RestSiteRoom)
            {
                int choices = Run.CurrentMapPointHistoryEntry?.GetEntry(player.NetId)?.RestSiteChoices.Count ?? 0;
                if (choices > 0)
                {
                    bits |= (int)SeatStatus.RestDone;
                }
            }
        }
        catch { }

        return bits;
    }
}
