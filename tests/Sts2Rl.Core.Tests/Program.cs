using System;
using System.Collections.Generic;
using Sts2Rl.Inference;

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
}
