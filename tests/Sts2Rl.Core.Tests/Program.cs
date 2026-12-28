using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Reflection;
using System.Text;
using Sts2Rl.Inference;
using Sts2Rl.Inference.SpireNet;

namespace Sts2Rl.Core.Tests;

internal static class Program
{
    private static int _passed;

    public static int Main()
    {
        TestCharacterModelResolver();
        TestTensorOpsDotAndSigmoid();
        TestSaveLoadGuard();
        TestUxGuardRules();
        TestActChangeWaitGuard();
        TestCoreApiVersion();
        TestSharedSnmModelCache();
        TestCrossModPublicAbiContract();
        Console.WriteLine($"ALL {_passed} Sts2Rl.Core.Tests PASSED.");
        return 0;
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException("ASSERT FAILED: " + message);
        }
        _passed++;
    }

    private static void TestCharacterModelResolver()
    {
        var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "models/IRONCLAD.snm",
            "models/COOP.snm",
            "models/COOP_2P.snm",
        };
        (string? path2p, _) = CharacterModelResolver.ResolveCoopSnm(files.Contains, "IRONCLAD", playerCount: 2);
        Assert(path2p == "models/COOP_2P.snm", $"Expected COOP_2P.snm for 2p, got {path2p}");

        (string? path4p, _) = CharacterModelResolver.ResolveCoopSnm(files.Contains, "IRONCLAD", playerCount: 4);
        Assert(path4p == "models/COOP.snm", $"Expected COOP.snm for 4p, got {path4p}");

        (string? solo, _) = CharacterModelResolver.ResolveSnm(files.Contains, "IRONCLAD");
        Assert(solo == "models/IRONCLAD.snm", $"Expected IRONCLAD.snm for solo, got {solo}");
    }

    private static void TestTensorOpsDotAndSigmoid()
    {
        float[] a = { 1.0f, 2.0f, 3.0f, 4.0f, 5.0f, 6.0f, 7.0f, 8.0f };
        float[] b = { 2.0f, 1.0f, 0.5f, 0.25f, 1.0f, 1.0f, 1.0f, 1.0f };
        float dot = TensorOps.Dot(a, b);
        Assert(MathF.Abs(dot - 32.5f) < 1e-4f, $"Dot product expected 32.5, got {dot}");
        float s0 = TensorOps.Sigmoid(0f);
        Assert(MathF.Abs(s0 - 0.5f) < 1e-5f, $"Sigmoid(0) expected 0.5, got {s0}");
    }

    private static void TestSaveLoadGuard()
    {
        var guard = new SaveLoadGuard();
        object run = new();
        object room = new();
        var s1 = new SaveLoadSnapshot(run, 1, null, 0, room, 5, 2, 1UL, true, true, false, false);
        Assert(guard.Observe(s1, 1000) == SaveLoadEvent.None, "Initial observation should return None");
        var s2 = new SaveLoadSnapshot(new object(), 1, null, 0, new object(), 5, 2, 1UL, true, true, false, false);
        Assert(guard.Observe(s2, 1200) == SaveLoadEvent.RunReloaded, "Run token change should return RunReloaded");
    }

    private static void TestUxGuardRules()
    {
        var rewards = new List<RewardActionInfo>
        {
            new(0, RewardActionKind.Card, ""),
            new(1, RewardActionKind.Gold, ""),
            new(2, RewardActionKind.Relic, "BOWLER_HAT"),
        };
        List<int> bans = UxGuardRules.GetRewardOrderingBans(rewards, Array.Empty<string>(), prioritizeFreeRewards: true);
        Assert(bans.Contains(0), "Card reward should be deferred while Gold/Relic unclaimed");
        Assert(bans.Contains(1), "Gold should be deferred before BOWLER_HAT relic");
    }

    private static void TestActChangeWaitGuard()
    {
        Assert(
            !ActionQueueActivityClassifier.IsWaitingForActChangeTeammates(4, 0, new[] { false, false, false, false }),
            "Normal multiplayer reward screen (local not ready) must never wait");
        Assert(
            !ActionQueueActivityClassifier.IsWaitingForActChangeTeammates(4, 0, new[] { false, true, true, true }),
            "Teammates ready before local player must not block local reward screen");
        Assert(
            ActionQueueActivityClassifier.IsWaitingForActChangeTeammates(4, 0, new[] { true, false, false, false }),
            "Local player already voted for next act while teammates are unready must wait");
        Assert(
            !ActionQueueActivityClassifier.IsWaitingForActChangeTeammates(4, 0, new[] { true, true, true, true }),
            "All players ready must not wait");
        Assert(
            !ActionQueueActivityClassifier.IsWaitingForActChangeTeammates(1, 0, new[] { true }),
            "Singleplayer must never wait for teammates");
    }

    private static void TestCoreApiVersion()
    {
        Assert(CoreApiVersion.Major == 1, $"Expected Major=1, got {CoreApiVersion.Major}");
        Assert(CoreApiVersion.Supports(1, 0), "CoreApiVersion must support 1.0");
        Assert(CoreApiVersion.Supports(CoreApiVersion.Major, CoreApiVersion.Minor), "CoreApiVersion must support its own version");
        Assert(!CoreApiVersion.Supports(CoreApiVersion.Major + 1, 0), "Major version mismatch must fail Supports()");
        Assert(!CoreApiVersion.Supports(CoreApiVersion.Major, CoreApiVersion.Minor + 1), "Higher required Minor must fail Supports()");
    }

    private static void TestSharedSnmModelCache()
    {
        SharedSnmModelCache.ClearForTests();
        string k1 = SharedSnmModelCache.MakeKey("Sts2AiAutoPlay", false, @"models\COOP.snm");
        string k2 = SharedSnmModelCache.MakeKey("Sts2AiAutoPlay", false, "/models/COOP.snm");
        Assert(k1 == "Sts2AiAutoPlay:mod:models/COOP.snm" && k1 == k2, $"Canonical cache key mismatch: {k1} vs {k2}");

        byte[] meta = Encoding.UTF8.GetBytes("{\"catalog_hash\":-1799481386,\"reset_flags\":134216475}");
        byte[] snm = new byte[12 + meta.Length];
        BinaryPrimitives.WriteUInt32LittleEndian(snm.AsSpan(0, 4), 0x314D4E53u);
        BinaryPrimitives.WriteUInt32LittleEndian(snm.AsSpan(4, 4), 1u);
        BinaryPrimitives.WriteUInt32LittleEndian(snm.AsSpan(8, 4), (uint)meta.Length);
        meta.CopyTo(snm, 12);

        Assert(SharedSnmModelCache.TryPeekHeader(snm, out SnmHeaderInfo hdr), "Valid SNM header must parse");
        Assert(hdr.CatalogHash == -1799481386 && hdr.ResetFlags == 134216475, $"Unexpected header: {hdr}");
        Assert(!SharedSnmModelCache.TryPeekHeader(snm.AsSpan(0, 8), out _), "Truncated SNM header must be rejected");

        // Failure backoff suppresses immediate re-reads until backoff window elapses.
        int reads = 0;
        SnmLoadState s1 = SharedSnmModelCache.TryGetOrStartLoad(
            k1,
            () => { reads++; return Array.Empty<byte>(); },
            out _,
            out string err1,
            wait: false,
            nowMs: 1000,
            retryBackoffMs: 5000);
        Assert(s1 == SnmLoadState.Failed && reads == 1 && !string.IsNullOrEmpty(err1), "Empty payload must fail once");

        SnmLoadState s2 = SharedSnmModelCache.TryGetOrStartLoad(
            k1,
            () => { reads++; return Array.Empty<byte>(); },
            out _,
            out _,
            wait: false,
            nowMs: 2000,
            retryBackoffMs: 5000);
        Assert(s2 == SnmLoadState.Failed && reads == 1, "Backoff must suppress re-read before RetryAfterMs");

        SnmLoadState s3 = SharedSnmModelCache.TryGetOrStartLoad(
            k1,
            () => { reads++; return Array.Empty<byte>(); },
            out _,
            out _,
            wait: false,
            nowMs: 7000,
            retryBackoffMs: 5000);
        Assert(s3 == SnmLoadState.Failed && reads == 2, "Read must retry once backoff expires");
        SharedSnmModelCache.ClearForTests();
    }

    private static void TestCrossModPublicAbiContract()
    {
        // Guard binary compatibility for public members consumed by Sts2AiAutoPlay & Sts2AiTeammate.
        void RequireMethod(Type t, string name, params Type[] paramTypes)
        {
            MethodInfo? mi = t.GetMethod(name, BindingFlags.Public | BindingFlags.Static | BindingFlags.Instance, null, paramTypes, null);
            Assert(mi != null, $"Missing public ABI method {t.Name}.{name}({string.Join(", ", Array.ConvertAll(paramTypes, p => p.Name))})");
        }

        RequireMethod(typeof(CoreApiVersion), nameof(CoreApiVersion.Supports), typeof(int), typeof(int));
        Assert(SharedModContract.AutoPlayModId == "Sts2AiAutoPlay", "AutoPlayModId constant must remain stable");
        Assert(SharedModContract.TeammateModId == "Sts2AiTeammate", "TeammateModId constant must remain stable");
        Assert(SharedModContract.SharedObsHarmonyId == "sts2rl.spireobs.capture", "SharedObsHarmonyId constant must remain stable");
        RequireMethod(typeof(CharacterModelResolver), nameof(CharacterModelResolver.ResolveSnm), typeof(Func<string, bool>), typeof(string));
        RequireMethod(typeof(CharacterModelResolver), nameof(CharacterModelResolver.ResolveCoopSnm), typeof(Func<string, bool>), typeof(string), typeof(int));
        RequireMethod(typeof(CharacterModelResolver), nameof(CharacterModelResolver.HasCharacterModel), typeof(Func<string, bool>), typeof(string));
        RequireMethod(typeof(SpireNetModel), nameof(SpireNetModel.LoadFromBytes), typeof(byte[]));
        RequireMethod(typeof(SpireNetModel), nameof(SpireNetModel.Predict), typeof(SpireNetFrame), typeof(ReadOnlySpan<int>));
        RequireMethod(typeof(SharedSnmModelCache), nameof(SharedSnmModelCache.MakeKey), typeof(string), typeof(bool), typeof(string));
        RequireMethod(typeof(SharedSnmModelCache), nameof(SharedSnmModelCache.TryPeekHeader), typeof(ReadOnlySpan<byte>), typeof(SnmHeaderInfo).MakeByRefType());
        RequireMethod(typeof(SaveLoadGuard), nameof(SaveLoadGuard.Observe), typeof(SaveLoadSnapshot).MakeByRefType(), typeof(long));
        RequireMethod(typeof(SaveLoadGuard), nameof(SaveLoadGuard.OnExitedRun), typeof(long));
        RequireMethod(typeof(CoopYieldGuard), nameof(CoopYieldGuard.Evaluate),
            typeof(int), typeof(ReadOnlySpan<int>), typeof(ReadOnlySpan<bool>), typeof(ReadOnlySpan<bool>),
            typeof(ReadOnlySpan<float>), typeof(ulong), typeof(ulong), typeof(long), typeof(bool), typeof(int));
        RequireMethod(typeof(ActionQueueActivityClassifier), nameof(ActionQueueActivityClassifier.IsWaitingForActChangeTeammates),
            typeof(int), typeof(int), typeof(IReadOnlyList<bool>));
        RequireMethod(typeof(ActionQueueActivityClassifier), nameof(ActionQueueActivityClassifier.ShouldWaitAfterLocalCoopVote),
            typeof(bool), typeof(bool), typeof(bool), typeof(bool));
    }
}
