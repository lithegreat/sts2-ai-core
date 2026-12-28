using System;
using System.Collections.Generic;
using System.Reflection;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Entities.CardRewardAlternatives;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Rewards;
using SpireAdvisor.Decisions;
using SpireAdvisor.Game;
using SpireHost.Driver;

namespace SpireAdvisor
{
    /// <summary>
    /// Thin bridge connecting STS2 AI mods (Sts2AiAutoPlay, Sts2AiTeammate) to upstream SpireAdvisor hooks
    /// compiled directly from third_party/spire-advisor. Safe for side-by-side co-installation in the same
    /// shared AssemblyLoadContext: Harmony capture hooks install at most once and RunContext providers compose.
    /// </summary>
    public static class SpireObsBridge
    {
        private static readonly object HooksLock = new();
        private static readonly object ProvidersLock = new();
        private static readonly List<(string OwnerId, Func<RunContext?> Provider)> ContextProviders = new(4);
        private static bool _obsHooksInstalled;

        /// <summary>
        /// Backwards-compatible single-provider slot. New callers should prefer
        /// <see cref="RegisterRunContextProvider"/> so multiple co-installed mods never overwrite each other.
        /// </summary>
        public static Func<RunContext?>? RunContextProvider { get; set; }

        public static bool IsObsHooksInstalled => _obsHooksInstalled;

        /// <summary>
        /// Installs all shared SpireObs Harmony capture hooks exactly once across the process.
        /// Calling this from multiple co-installed mods is idempotent and never double-patches.
        /// </summary>
        public static bool EnsureObsHooksInstalled(string harmonyId = "sts2rl.spireobs.capture")
        {
            lock (HooksLock)
            {
                if (_obsHooksInstalled)
                {
                    return false;
                }
                var harmony = new Harmony(harmonyId);
                SelectionCapture.Install(harmony);
                IntentTracker.Install(harmony);
                PreviewCloneGuard.Install(harmony);
                AsyncActivityTracker.Install(harmony);
                DrawKnowledgeTracker.Install(harmony);
                _obsHooksInstalled = true;
                return true;
            }
        }

        /// <summary>
        /// Registers or updates a named RunContext provider. <see cref="ResolveRunContext"/> returns the
        /// first non-null RunContext across all registered providers, letting co-installed mods share
        /// DrawKnowledgeTracker cleanly without overwriting one another.
        /// </summary>
        public static void RegisterRunContextProvider(string ownerId, Func<RunContext?> provider)
        {
            if (string.IsNullOrWhiteSpace(ownerId) || provider == null)
            {
                return;
            }
            lock (ProvidersLock)
            {
                for (int i = 0; i < ContextProviders.Count; i++)
                {
                    if (string.Equals(ContextProviders[i].OwnerId, ownerId, StringComparison.Ordinal))
                    {
                        ContextProviders[i] = (ownerId, provider);
                        return;
                    }
                }
                ContextProviders.Add((ownerId, provider));
            }
        }

        public static void UnregisterRunContextProvider(string ownerId)
        {
            if (string.IsNullOrWhiteSpace(ownerId))
            {
                return;
            }
            lock (ProvidersLock)
            {
                for (int i = ContextProviders.Count - 1; i >= 0; i--)
                {
                    if (string.Equals(ContextProviders[i].OwnerId, ownerId, StringComparison.Ordinal))
                    {
                        ContextProviders.RemoveAt(i);
                    }
                }
            }
        }

        public static RunContext? ResolveRunContext()
        {
            (string OwnerId, Func<RunContext?> Provider)[] snapshot;
            lock (ProvidersLock)
            {
                snapshot = ContextProviders.ToArray();
            }
            for (int i = 0; i < snapshot.Length; i++)
            {
                try
                {
                    RunContext? ctx = snapshot[i].Provider();
                    if (ctx != null)
                    {
                        return ctx;
                    }
                }
                catch
                {
                    // Isolate failing provider so another co-installed mod's RunContext still resolves.
                }
            }
            try
            {
                return RunContextProvider?.Invoke();
            }
            catch
            {
                return null;
            }
        }

        private static readonly FieldInfo? IntentActedField =
            typeof(IntentTracker).GetField("_acted", BindingFlags.NonPublic | BindingFlags.Static);
        private static readonly FieldInfo? IntentStateField =
            typeof(IntentTracker).GetField("_state", BindingFlags.NonPublic | BindingFlags.Static);
        private static readonly FieldInfo? IntentRoundField =
            typeof(IntentTracker).GetField("_round", BindingFlags.NonPublic | BindingFlags.Static);

        public static void ClearIntentTracker()
        {
            if (IntentActedField?.GetValue(null) is List<Creature> acted)
            {
                acted.Clear();
            }
            IntentStateField?.SetValue(null, null);
            IntentRoundField?.SetValue(null, -1);
        }

        public static bool CardHasSly(CardModel card) =>
            card.Keywords.Contains(CardKeyword.Sly) || card.HasSingleTurnSly;

        public static void SealDecision(Decision decision, RunContext episode, bool allowAbandon = false)
        {
            decision.Episode = episode;
            decision.Seal(allowAbandon);
        }

        public static Decision BuildCardRewardPreInferDecision(
            CardReward reward,
            IReadOnlyList<CardCreationResult> seenOptions,
            IReadOnlyList<CardRewardAlternative> seenAlternatives,
            RunContext episode,
            int localSeat)
        {
            var preDecision = new Decision();
            var preCtx = new CardRewardContext();
            var exposed = new List<CardRewardAlternative>(seenAlternatives.Count);
            RoomDecisions.CardReward(reward, seenOptions, seenAlternatives, preCtx, exposed, preDecision, localSeat);
            preDecision.Episode = episode;
            preDecision.Seal(allowAbandon: false);
            return preDecision;
        }
    }

    internal static class Entry
    {
        internal sealed class LoopBridge
        {
            public RunContext? CurrentRunContext => SpireObsBridge.ResolveRunContext();
            public RunContext? CurrentRunContextFromHook => SpireObsBridge.ResolveRunContext();
        }

        public static LoopBridge Loop { get; } = new();
    }

    internal static class Log
    {
        public static void Info(string msg) => GD.Print($"[Sts2AiAutoPlay/SpireObs] {msg}");
        public static void Warn(string msg) => GD.Print($"[Sts2AiAutoPlay/SpireObs][WARN] {msg}");
        public static void Error(string msg) => GD.PrintErr($"[Sts2AiAutoPlay/SpireObs][ERR] {msg}");
    }
}

namespace SpireHost.Engine
{
    /// <summary>
    /// Zero-overhead no-op profiler stub (replaces native clock_gettime / Process / File profiler).
    /// </summary>
    internal static class HostProfile
    {
        public static bool On => false;
        public static string[]? EncNames;
        public static void EncLapStart() { }
        public static void EncLap(int section) { }
    }
}

namespace SpireHost.Boot
{
    internal static class GameAssemblies
    {
        public const string PinnedVersion = "v0.114.0";
    }
}
