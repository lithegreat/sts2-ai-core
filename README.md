# sts2-ai-core

Shared pure-.NET 9 inference, observation encoding, and Steam Workshop compliance core for Slay the Spire 2 AI mods.

Used as a Git submodule by:
- [lithegreat/sts2-ai](https://github.com/lithegreat/sts2-ai) (`Sts2AiAutoPlay` — solo & co-op advisor/auto-play mod + RL training)
- [lithegreat/sts2-ai-teammate](https://github.com/lithegreat/sts2-ai-teammate) (`Sts2AiTeammate` — multiplayer AI teammate mod)

## Modules

| Path | Description |
|---|---|
| `src/Sts2Rl.Inference/` | Pure managed .NET 9 SIMD SpireNet `.snm` inference engine, UXGuard tables (`UxGuardTables.g.cs`), `CharacterModelResolver`, `CoopYieldGuard`, `SaveLoadGuard`, `PotionDiscardGuard`. Zero external dependencies. |
| `src/Sts2Rl.SpireObs/` | Fair-play POMDP observation encoder & decision enumerator directly linked/patched at build time from `third_party/spire-advisor` (`UpstreamPatch.targets` + `upstream_patches.xml`). |
| `src/Sts2Rl.PeAudit/` | Steam Workshop Rules 1–5 PE metadata static auditor (rejects native DLLs, P/Invoke, `System.IO`, `System.Net`, `Process`, etc.). |
| `tools/Publicizer/` | Zero-dependency compile-time reference publicizer for `sts2.dll`. |
| `schemas/spirenet/` | Shipped vocabulary (`vocab.json`), English fair-play localization baseline (`fair-localization-eng.json`), and upstream sync manifest (`spire_advisor_sync.json`). |
| `python/sts2_export/` | Code generation utilities (`codegen_ux_guard.py`, `codegen_snm_loader.py`). |
| `scripts/sync_spire_advisor.py` | Upstream anti-drift verifier and synchronizer for `third_party/spire-advisor`. |

## Quick Verification

```bash
# Run pure-.NET 9 core unit tests (no game DLLs required)
dotnet run --project tests/Sts2Rl.Core.Tests/Sts2Rl.Core.Tests.csproj -c Release

# Verify upstream spire-advisor sync & PE-clean patch invariants
python3 scripts/sync_spire_advisor.py --check
```

## Building `Sts2Rl.SpireObs`

Consumer repositories supply `GameDataDir` (containing `sts2.dll`, `GodotSharp.dll`, `0Harmony.dll`) and `SpirePublicizedDir` (reference-only publicized `sts2.dll`, which can be generated once via `dotnet run --project tools/Publicizer -- <sts2.dll> <out/sts2.dll>`).

## License & Attribution

- Repository code: GPL-3.0-or-later (see [LICENSE](LICENSE)).
- Upstream SpireNet / spire-advisor components: MIT License (see [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md)).
