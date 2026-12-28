using System;
using System.Collections.Generic;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Rewards;
using SpireHost.Driver;
using Sts2Rl.Inference;

namespace Sts2Rl.SpireObs;

/// <summary>
/// Shared seat-aware UXGuard ban collector (reward ordering, unsafe event options, pointless potion discard)
/// reused by both Sts2AiAutoPlay and Sts2AiTeammate.
/// </summary>
public static class SpireUxBanHelper
{
    public static void AppendCommonBans(
        Decision decision,
        Player player,
        int seat,
        List<int> bans,
        bool prioritizeFreeRewards = true,
        bool blockPointlessPotionDiscard = true,
        bool hasUnclaimedProcurablePotionReward = false,
        bool shopHasAffordableProcurablePotion = false,
        IReadOnlySet<int>? shopBoughtSlots = null,
        bool eventHasPotionOption = false)
    {
        int n = decision.Actions.Count;
        if (n <= 1)
        {
            return;
        }

        var ownedRelics = new List<string>(player.Relics.Count);
        for (int r = 0; r < player.Relics.Count; r++)
        {
            ownedRelics.Add(player.Relics[r].Id.Entry);
        }

        if (decision.Kind == DecisionKind.Reward)
        {
            var infos = new List<RewardActionInfo>(n);
            for (int i = 0; i < n; i++)
            {
                LegalAction a = decision.Actions[i];
                if (a.Seat != seat || a.Verb != Verb.ChooseOption || a.Source.Kind != RefKind.Reward)
                {
                    continue;
                }
                RewardActionKind kind = a.Source.Reward switch
                {
                    GoldReward => RewardActionKind.Gold,
                    RelicReward => RewardActionKind.Relic,
                    CardReward => RewardActionKind.Card,
                    SpecialCardReward => RewardActionKind.SpecialCard,
                    _ => RewardActionKind.Other,
                };
                string relicId = a.Source.Reward is RelicReward { Relic: { } rel } ? rel.Id.Entry : string.Empty;
                infos.Add(new RewardActionInfo(i, kind, relicId));
            }
            AddDistinct(bans, UxGuardRules.GetRewardOrderingBans(infos, ownedRelics, prioritizeFreeRewards));
        }

        if (decision.Kind == DecisionKind.Event)
        {
            var evOpts = new List<EventOptionActionInfo>(n);
            for (int i = 0; i < n; i++)
            {
                LegalAction a = decision.Actions[i];
                if (a.Seat == seat && a.Verb == Verb.ChooseOption && a.Source.Kind == RefKind.EventOption)
                {
                    evOpts.Add(new EventOptionActionInfo(i, a.Source.EventOption.TextKey));
                }
            }
            AddDistinct(bans, UxGuardRules.GetUnsafeEventOptionBans(evOpts));
        }

        if (blockPointlessPotionDiscard)
        {
            var discards = new List<PotionSlotAction>();
            var uses = new List<PotionSlotAction>();
            IReadOnlyList<PotionModel?> slots = player.PotionSlots;
            for (int i = 0; i < n; i++)
            {
                LegalAction a = decision.Actions[i];
                if (a.Seat != seat || a.Source.Kind != RefKind.PotionSlot)
                {
                    continue;
                }
                int slotIdx = a.Source.Index;
                string pid = slotIdx >= 0 && slotIdx < slots.Count && slots[slotIdx] != null
                    ? slots[slotIdx]!.Id.Entry
                    : string.Empty;
                if (a.Verb == Verb.DiscardPotion)
                {
                    discards.Add(new PotionSlotAction(i, slotIdx, pid));
                }
                else if (a.Verb == Verb.UsePotion)
                {
                    uses.Add(new PotionSlotAction(i, slotIdx, pid));
                }
            }

            if (discards.Count > 0)
            {
                PotionDiscardScene scene = decision.Kind switch
                {
                    DecisionKind.Combat => PotionDiscardScene.Combat,
                    DecisionKind.Reward => PotionDiscardScene.Reward,
                    DecisionKind.Shop => PotionDiscardScene.Shop,
                    DecisionKind.Event => PotionDiscardScene.Event,
                    DecisionKind.Rest => PotionDiscardScene.Rest,
                    DecisionKind.Map => PotionDiscardScene.Map,
                    _ => PotionDiscardScene.Other,
                };
                EventContext? evCtx = decision.Kind == DecisionKind.Event ? decision.Context as EventContext : null;
                var ctx = new PotionDiscardContext
                {
                    Scene = scene,
                    BeltFull = player.MaxPotionCount > 0 && !player.HasOpenPotionSlots,
                    OwnedRelicIds = ownedRelics,
                    HasUnclaimedProcurablePotionReward = hasUnclaimedProcurablePotionReward,
                    ShopHasAffordableProcurablePotion = shopHasAffordableProcurablePotion,
                    ShopBoughtSlots = shopBoughtSlots,
                    EventId = evCtx?.EventId,
                    EventIsFinished = evCtx?.Finished ?? false,
                    EventHasPotionOption = eventHasPotionOption,
                    DiscardActions = discards,
                    UseActions = uses,
                };
                AddDistinct(bans, PotionDiscardGuard.GetBannedActionIndices(ctx));
            }
        }
    }

    private static void AddDistinct(List<int> dst, List<int> src)
    {
        for (int i = 0; i < src.Count; i++)
        {
            if (!dst.Contains(src[i]))
            {
                dst.Add(src[i]);
            }
        }
    }
}
