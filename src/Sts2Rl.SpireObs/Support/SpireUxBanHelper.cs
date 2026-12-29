using System;
using System.Collections.Generic;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Entities.Merchant;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Rewards;
using SpireAdvisor.Decisions;
using SpireHost.Driver;
using Sts2Rl.Inference;

namespace Sts2Rl.SpireObs;

/// <summary>
/// Shared seat-aware UXGuard and user-blacklist ban collector (reward ordering, unsafe event options,
/// pointless potion discard, and card/relic acquisition blacklist) reused by both Sts2AiAutoPlay and Sts2AiTeammate.
/// </summary>
public static class SpireUxBanHelper
{
    /// <summary>
    /// Collects action indices for <paramref name="seat"/> matching the user's card/relic acquisition blacklist.
    /// Never masks already-owned card operations (play, discard, remove, upgrade, transform, enchant), and falls
    /// back cleanly to empty when every legal action for the seat would be masked.
    /// </summary>
    public static List<int> CollectBlacklistBans(
        Decision decision,
        int seat,
        bool inCombat,
        AcquisitionBlacklist? blacklist = null)
    {
        AcquisitionBlacklist active = blacklist ?? SharedAcquisitionBlacklist.Current;
        int n = decision.Actions.Count;
        if (active.IsEmpty || n <= 1)
        {
            return new List<int>();
        }

        int localActionCount = 0;
        var candidates = new List<BlacklistActionCandidate>(n);
        bool isAncientEvent = decision.Kind == DecisionKind.Event
            && decision.Context is EventContext { IsAncient: true };
        CardSelectContext? cardSelectCtx = decision.Kind == DecisionKind.CardSelect
            ? decision.Context as CardSelectContext
            : null;
        bool isDollysMirror = cardSelectCtx != null
            && !string.IsNullOrEmpty(cardSelectCtx.PromptKey)
            && string.Equals($"{cardSelectCtx.PromptTable}/{cardSelectCtx.PromptKey}", UxGuardRules.DollysMirrorPromptKey, StringComparison.Ordinal);
        bool isChooseACard = cardSelectCtx != null && cardSelectCtx.Kind == CardSelectKind.ChooseACard;

        for (int i = 0; i < n; i++)
        {
            LegalAction a = decision.Actions[i];
            if (a.Seat != seat)
            {
                continue;
            }
            localActionCount++;

            switch (decision.Kind)
            {
                case DecisionKind.Shop when a.Verb == Verb.ChooseOption && a.Source.Kind == RefKind.ShopEntry:
                    if (a.Source.ShopEntry is MerchantCardEntry { CreationResult.Card: { } shopCard })
                    {
                        candidates.Add(new BlacklistActionCandidate(i, BlacklistItemKind.Card, shopCard.Id.Entry));
                    }
                    else if (a.Source.ShopEntry is MerchantRelicEntry { Model: { } shopRelic })
                    {
                        candidates.Add(new BlacklistActionCandidate(i, BlacklistItemKind.Relic, shopRelic.Id.Entry));
                    }
                    break;

                case DecisionKind.Reward when a.Verb == Verb.ChooseOption && a.Source.Kind == RefKind.Reward:
                    if (a.Source.Reward is RelicReward { Relic: { } rewRelic })
                    {
                        candidates.Add(new BlacklistActionCandidate(i, BlacklistItemKind.Relic, rewRelic.Id.Entry));
                    }
                    else if (a.Source.Reward is SpecialCardReward { _card: { } specialCard })
                    {
                        candidates.Add(new BlacklistActionCandidate(i, BlacklistItemKind.Card, specialCard.Id.Entry));
                    }
                    break;

                case DecisionKind.CardReward when a.Verb == Verb.PickOfferCard && a.Source.Object is CardModel offerCard:
                    candidates.Add(new BlacklistActionCandidate(i, BlacklistItemKind.Card, offerCard.Id.Entry));
                    break;

                case DecisionKind.Treasure when a.Verb == Verb.ChooseOption && a.Source.Kind == RefKind.TreasureRelic && a.Source.Relic != null:
                    candidates.Add(new BlacklistActionCandidate(i, BlacklistItemKind.Relic, a.Source.Relic.Id.Entry));
                    break;

                case DecisionKind.Event when isAncientEvent
                    && a.Verb == Verb.ChooseOption
                    && a.Source.Kind == RefKind.EventOption
                    && a.Source.EventOption?.Relic is { } ancientRelic:
                    candidates.Add(new BlacklistActionCandidate(i, BlacklistItemKind.Relic, ancientRelic.Id.Entry));
                    break;

                case DecisionKind.Bundle when a.Verb == Verb.ChooseOption
                    && a.Source.Kind == RefKind.Bundle
                    && a.Source.Object is IReadOnlyList<CardModel> bundleCards:
                    for (int c = 0; c < bundleCards.Count; c++)
                    {
                        CardModel? bc = bundleCards[c];
                        if (bc != null)
                        {
                            candidates.Add(new BlacklistActionCandidate(i, BlacklistItemKind.Card, bc.Id.Entry));
                        }
                    }
                    break;

                case DecisionKind.CardSelect when (isDollysMirror || isChooseACard)
                    && a.Verb == Verb.SelectCard
                    && a.Source.Object is CardModel selCard:
                    bool isCombatTemp = isChooseACard && !isDollysMirror && inCombat;
                    candidates.Add(new BlacklistActionCandidate(i, BlacklistItemKind.Card, selCard.Id.Entry, IsInCombatTemporary: isCombatTemp));
                    break;
            }
        }

        return AcquisitionBlacklistRules.GetBannedActionIndices(candidates, localActionCount, active);
    }

    /// <summary>
    /// Resolves a single card or relic acquisition target for an action index so the HUD can offer
    /// right-click quick-ban on recommendation rows.
    /// </summary>
    public static bool TryGetQuickBanTarget(
        Decision decision,
        int actionIndex,
        bool inCombat,
        BlacklistScope scope,
        out BlacklistItemKind kind,
        out string itemId,
        out string displayName)
    {
        kind = BlacklistItemKind.Card;
        itemId = string.Empty;
        displayName = string.Empty;
        if (actionIndex < 0 || actionIndex >= decision.Actions.Count)
        {
            return false;
        }

        LegalAction a = decision.Actions[actionIndex];
        switch (decision.Kind)
        {
            case DecisionKind.Shop when a.Verb == Verb.ChooseOption && a.Source.Kind == RefKind.ShopEntry:
                if (a.Source.ShopEntry is MerchantCardEntry { CreationResult.Card: { } shopCard })
                {
                    kind = BlacklistItemKind.Card;
                    itemId = shopCard.Id.Entry;
                    displayName = Labels.Card(shopCard);
                    return !string.IsNullOrEmpty(itemId);
                }
                if (a.Source.ShopEntry is MerchantRelicEntry { Model: { } shopRelic })
                {
                    kind = BlacklistItemKind.Relic;
                    itemId = shopRelic.Id.Entry;
                    displayName = ModelCatalogHelper.FormatRelicTitle(shopRelic);
                    return !string.IsNullOrEmpty(itemId);
                }
                return false;

            case DecisionKind.Reward when a.Verb == Verb.ChooseOption && a.Source.Kind == RefKind.Reward:
                if (a.Source.Reward is RelicReward { Relic: { } rewRelic })
                {
                    kind = BlacklistItemKind.Relic;
                    itemId = rewRelic.Id.Entry;
                    displayName = ModelCatalogHelper.FormatRelicTitle(rewRelic);
                    return !string.IsNullOrEmpty(itemId);
                }
                if (a.Source.Reward is SpecialCardReward { _card: { } specialCard })
                {
                    kind = BlacklistItemKind.Card;
                    itemId = specialCard.Id.Entry;
                    displayName = Labels.Card(specialCard);
                    return !string.IsNullOrEmpty(itemId);
                }
                return false;

            case DecisionKind.CardReward when a.Verb == Verb.PickOfferCard && a.Source.Object is CardModel offerCard:
                kind = BlacklistItemKind.Card;
                itemId = offerCard.Id.Entry;
                displayName = Labels.Card(offerCard);
                return !string.IsNullOrEmpty(itemId);

            case DecisionKind.Treasure when a.Verb == Verb.ChooseOption && a.Source.Kind == RefKind.TreasureRelic && a.Source.Relic != null:
                kind = BlacklistItemKind.Relic;
                itemId = a.Source.Relic.Id.Entry;
                displayName = ModelCatalogHelper.FormatRelicTitle(a.Source.Relic);
                return !string.IsNullOrEmpty(itemId);

            case DecisionKind.Event when decision.Context is EventContext { IsAncient: true }
                && a.Verb == Verb.ChooseOption
                && a.Source.Kind == RefKind.EventOption
                && a.Source.EventOption?.Relic is { } ancientRelic:
                kind = BlacklistItemKind.Relic;
                itemId = ancientRelic.Id.Entry;
                displayName = ModelCatalogHelper.FormatRelicTitle(ancientRelic);
                return !string.IsNullOrEmpty(itemId);

            case DecisionKind.CardSelect when a.Verb == Verb.SelectCard
                && a.Source.Object is CardModel selCard
                && decision.Context is CardSelectContext csc:
                bool isDollysMirror = !string.IsNullOrEmpty(csc.PromptKey)
                    && string.Equals($"{csc.PromptTable}/{csc.PromptKey}", UxGuardRules.DollysMirrorPromptKey, StringComparison.Ordinal);
                bool isChooseACard = csc.Kind == CardSelectKind.ChooseACard
                    && (!inCombat || scope == BlacklistScope.AllAcquisitions);
                if (!isDollysMirror && !isChooseACard)
                {
                    return false;
                }
                kind = BlacklistItemKind.Card;
                itemId = selCard.Id.Entry;
                displayName = Labels.Card(selCard);
                return !string.IsNullOrEmpty(itemId);

            default:
                return false;
        }
    }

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

        bool inCombat = CombatManager.Instance?.IsInProgress == true;
        List<int> blacklistBans = CollectBlacklistBans(decision, seat, inCombat, SharedAcquisitionBlacklist.Current);
        AddDistinct(bans, blacklistBans);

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
                if (blacklistBans.Contains(i))
                {
                    // Never let a blacklisted RelicReward block claiming Gold or CardReward.
                    continue;
                }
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
