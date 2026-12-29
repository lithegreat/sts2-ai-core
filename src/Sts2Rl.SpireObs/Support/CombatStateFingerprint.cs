using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Godot;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.MonsterMoves.Intents;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Nodes.CommonUi;
using MegaCrit.Sts2.Core.Nodes.Potions;
using MegaCrit.Sts2.Core.Nodes.Screens.Capstones;
using MegaCrit.Sts2.Core.Nodes.Screens.Map;
using MegaCrit.Sts2.Core.Nodes.Screens.Overlays;
using MegaCrit.Sts2.Core.Runs;
using SpireAdvisor.Game;

namespace Sts2Rl.SpireObs;

/// <summary>
/// Allocation-free, zero-Hook, strictly POMDP-compliant 64-bit fingerprint of quiescent combat state.
///
/// Purpose: allows both Sts2AiAutoPlay and Sts2AiTeammate to skip repeated CombatDecision.Enumerate and
/// FrameSource.Encode passes while nothing in combat has changed — avoiding Harmony Hook amplification
/// from third-party libraries (such as STS2-RitsuLib and BaseLib) during player thinking time.
///
/// Never calls CardModel.CanPlay, DynamicVar previews, Hook.Modify*, or DrawPile card-order reads.
/// </summary>
public static class CombatStateFingerprint
{
    private const ulong FnvOffset = 14695981039346656037UL;
    private const ulong FnvPrime = 1099511628211UL;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static ulong Mix(ulong h, ulong v)
    {
        h ^= v;
        h *= FnvPrime;
        return h;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static ulong MixInt(ulong h, int v) => Mix(h, unchecked((uint)v));

    /// <summary>
    /// Computes a fast 64-bit fingerprint over all UI-visible combat state using only direct field/property reads.
    /// </summary>
    public static ulong ComputeCombatState(CombatManager cm, RunManager rm, RunState run, CombatState cs)
    {
        ulong h = FnvOffset;
        h = MixInt(h, RuntimeHelpers.GetHashCode(run));
        h = MixInt(h, RuntimeHelpers.GetHashCode(cs));
        h = MixInt(h, cs.RoundNumber);
        h = MixInt(h, (int)cs.CurrentSide);

        int flags =
            (cm.IsOverOrEnding ? 1 : 0)
            | (cm.EndingPlayerTurnPhaseOne ? 2 : 0)
            | (cm.EndingPlayerTurnPhaseTwo ? 4 : 0)
            | (cm.PlayerActionsDisabled ? 8 : 0)
            | (rm.IsPotionUseLocked ? 16 : 0)
            | (rm.ActionExecutor.IsRunning ? 32 : 0)
            | (rm.ActionExecutor.IsPaused ? 64 : 0)
            | (rm.ActionQueueSet.IsEmpty ? 128 : 0);
        h = MixInt(h, flags);
        h = MixInt(h, (int)rm.ActionQueueSynchronizer.CombatState);
        h = MixInt(h, cm.History._entries.Count);

        // Action queue state per seat (catches GatheringPlayerChoice, queued actions, pause/cancel transitions).
        List<ActionQueueSet.ActionQueue> queues = rm.ActionQueueSet._actionQueues;
        h = MixInt(h, queues.Count);
        for (int i = 0; i < queues.Count; i++)
        {
            ActionQueueSet.ActionQueue q = queues[i];
            h = Mix(h, q.ownerId);
            h = MixInt(h, q.actions.Count);
            int qFlags =
                (q.isPaused ? 1 : 0)
                | (q.IsCancellingPlayCardActions ? 2 : 0)
                | (q.isCancellingPlayerDrivenCombatActions ? 4 : 0)
                | (q.isCancellingCombatActions ? 8 : 0);
            h = MixInt(h, qFlags);
            if (q.actions.Count > 0)
            {
                h = MixInt(h, (int)q.actions[0].State);
            }
        }

        // Players (all seats; UI-visible hands, unordered pile counts, relics, potions, powers, orbs).
        IReadOnlyList<Player> players = run.Players;
        h = MixInt(h, players.Count);
        for (int s = 0; s < players.Count; s++)
        {
            Player p = players[s];
            h = Mix(h, p.NetId);
            h = MixInt(h, p.Gold);
            int pFlags =
                (cm.IsPlayerReadyToEndTurn(p) ? 1 : 0)
                | (cm.IsExecutingCardOrPotionEffect(p) ? 2 : 0)
                | (p.CanUseOrRemovePotions ? 4 : 0);
            h = MixInt(h, pFlags);

            h = MixCreature(h, p.Creature, includeEnemyIntents: false);

            IReadOnlyList<RelicModel> relics = p.Relics;
            h = MixInt(h, relics.Count);
            for (int r = 0; r < relics.Count; r++)
            {
                RelicModel rel = relics[r];
                h = MixInt(h, RuntimeHelpers.GetHashCode(rel));
                h = MixInt(h, rel.ShowCounter ? rel.DisplayAmount : -1);
                h = MixInt(h, (int)rel.Status);
            }

            IReadOnlyList<PotionModel?> pots = p.PotionSlots;
            h = MixInt(h, pots.Count);
            for (int k = 0; k < pots.Count; k++)
            {
                PotionModel? pot = pots[k];
                if (pot == null)
                {
                    h = MixInt(h, 0);
                }
                else
                {
                    h = MixInt(h, RuntimeHelpers.GetHashCode(pot));
                    h = MixInt(h, pot.IsQueued ? 1 : 0);
                }
            }

            PlayerCombatState? pcs = p.PlayerCombatState;
            if (pcs == null)
            {
                h = MixInt(h, -1);
                continue;
            }

            h = MixInt(h, pcs.Energy);
            h = MixInt(h, p.MaxEnergy); // Base field only (pcs.MaxEnergy invokes Hook.ModifyMaxEnergy).
            h = MixInt(h, pcs.Stars);
            h = MixInt(h, (int)pcs.Phase);

            // Pile counts only for draw/discard/exhaust (strictly zero draw-pile order reads).
            h = MixInt(h, pcs.DrawPile.Cards.Count);
            h = MixInt(h, pcs.DiscardPile.Cards.Count);
            h = MixInt(h, pcs.ExhaustPile.Cards.Count);

            // Hand cards are UI-visible for all seats in STS2 co-op; CostModifiers.Local never fires global Hooks.
            IReadOnlyList<CardModel> hand = pcs.Hand.Cards;
            h = MixInt(h, hand.Count);
            for (int c = 0; c < hand.Count; c++)
            {
                CardModel card = hand[c];
                h = MixInt(h, RuntimeHelpers.GetHashCode(card));
                h = MixInt(h, card.CurrentUpgradeLevel);
                CardEnergyCost ec = card.EnergyCost;
                h = MixInt(h, ec.CostsX ? -99 : ec.GetWithModifiers(CostModifiers.Local));
                EnchantmentModel? ench = card.Enchantment;
                h = MixInt(h, ench == null ? 0 : (RuntimeHelpers.GetHashCode(ench) ^ (ench.Amount * 397)));
            }

            // Defect orbs (UI-visible above character).
            var oq = pcs.OrbQueue;
            if (oq != null)
            {
                h = MixInt(h, oq.Capacity);
                IReadOnlyList<OrbModel> orbs = oq.Orbs;
                h = MixInt(h, orbs.Count);
                for (int o = 0; o < orbs.Count; o++)
                {
                    h = MixInt(h, RuntimeHelpers.GetHashCode(orbs[o]));
                }
            }
        }

        // Non-player allies (e.g., Osty pet).
        List<Creature> allies = cs._allies;
        h = MixInt(h, allies.Count);
        for (int i = 0; i < allies.Count; i++)
        {
            Creature a = allies[i];
            if (!a.IsPlayer)
            {
                h = MixCreature(h, a, includeEnemyIntents: false);
            }
        }

        // Enemies (HP, Block, Powers, and UI-visible intent types only).
        List<Creature> enemies = cs._enemies;
        h = MixInt(h, enemies.Count);
        for (int i = 0; i < enemies.Count; i++)
        {
            h = MixCreature(h, enemies[i], includeEnemyIntents: true);
        }

        return h;
    }

    /// <summary>
    /// Captures local UI overlay flags that can preempt the combat screen (card select, map peek, modal,
    /// capstone, or open potion popup) using O(1) reference/property reads.
    /// </summary>
    public static ulong ComputeLocalCombatUiOverlayState(RunManager rm)
    {
        ulong h = FnvOffset;
        int uiFlags =
            (rm.IsChangingRooms ? 1 : 0)
            | (NModalContainer.Instance?.OpenModal != null ? 2 : 0)
            | (NCapstoneContainer.Instance?.InUse == true ? 4 : 0)
            | (NMapScreen.Instance?.IsOpen == true ? 8 : 0)
            | (NMapScreen.Instance?.IsTraveling == true ? 16 : 0)
            | (SelectionCapture.Top() != null ? 32 : 0);
        h = MixInt(h, uiFlags);
        h = MixInt(h, NOverlayStack.Instance?.ScreenCount ?? 0);

        // Open potion popup exposes the Discard button (used by DeckWhatIf in combat).
        var holders = NRun.Instance?.GlobalUi?.TopBar?.PotionContainer?.Holders;
        if (holders != null)
        {
            int popupMask = 0;
            for (int i = 0; i < holders.Count && i < 31; i++)
            {
                NPotionPopup? popup = holders[i]._popup;
                if (popup != null && GodotObject.IsInstanceValid(popup) && popup.Visible)
                {
                    popupMask |= 1 << i;
                }
            }
            h = MixInt(h, popupMask);
        }

        return h;
    }

    private static ulong MixCreature(ulong h, Creature c, bool includeEnemyIntents)
    {
        h = MixInt(h, RuntimeHelpers.GetHashCode(c));
        h = MixInt(h, c.CurrentHp);
        h = MixInt(h, c.MaxHp);
        h = MixInt(h, c.Block);
        h = MixInt(h, c.IsAlive ? 1 : 0);

        IReadOnlyList<PowerModel> powers = c.Powers;
        h = MixInt(h, powers.Count);
        for (int i = 0; i < powers.Count; i++)
        {
            PowerModel pw = powers[i];
            h = MixInt(h, RuntimeHelpers.GetHashCode(pw));
            h = MixInt(h, pw.Amount);
        }

        if (includeEnemyIntents && c.Monster?.NextMove is { } move)
        {
            IReadOnlyList<AbstractIntent> intents = move.Intents;
            h = MixInt(h, intents.Count);
            for (int i = 0; i < intents.Count; i++)
            {
                h = MixInt(h, (int)intents[i].IntentType);
            }
        }

        return h;
    }
}
