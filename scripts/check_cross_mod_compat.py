#!/usr/bin/env python3
"""Unified cross-mod compatibility verifier shared by sts2-ai-core, sts2-ai (AutoPlay), and sts2-ai-teammate.

Checks structural & API invariants so modifying any of the three repositories immediately catches
changes that would break co-installation between Sts2AiAutoPlay and Sts2AiTeammate:

  1. Core contract integrity (CoreApiVersion, SharedModContract, SharedSnmModelCache,
     IHostHudExtension, HudExtensionRegistry, SpireObsBridge, RunContext).
  2. Host (Sts2AiAutoPlay) manifest, csproj references (must ship shared DLLs), and co-install hooks.
  3. Add-on (Sts2AiTeammate) manifest dependencies, min_game_version alignment, <Private>false</Private>
     zero-duplicate-DLL references, strong-typed CoreApiVersion & SharedSnmModelCache usage, and hooks.
  4. Static cross-mod API surface check (no game DLLs required, runs in Linux CI): verifies every
     SpireObsBridge / HudExtensionRegistry / HudTheme / SharedSnmModelCache / SharedModContract member
     referenced by AutoPlay or Teammate actually exists in sts2-ai-core, and IHostHudExtension methods
     match on both sides.
  5. Optional --build mode (when local game DLLs are available): compiles BOTH mods against the SAME
     sts2-ai-core, verifies zero duplicate shared DLLs leak into Teammate, and runs Sts2Rl.PeAudit on both.
"""
from __future__ import annotations

import argparse
import json
import re
import subprocess
import sys
import tempfile
import xml.etree.ElementTree as ET
from pathlib import Path
from typing import Any

REQUIRED_SHARED_DLLS = ("Sts2Rl.Inference.dll", "Sts2Rl.SpireObs.dll")
REQUIRED_SHARED_CSPROJ = ("Sts2Rl.Inference.csproj", "Sts2Rl.SpireObs.csproj")
SEMVER_RE = re.compile(r"^(\d+)\.(\d+)\.(\d+)(?:-([0-9A-Za-z.-]+))?$")


def parse_semver(version: str) -> tuple[int, int, int, int, str]:
    """Return a sortable SemVer key where stable releases sort above pre-releases of the same core version."""
    m = SEMVER_RE.fullmatch(version.strip())
    if not m:
        raise ValueError(f"Invalid SemVer: {version!r}")
    major, minor, patch = int(m.group(1)), int(m.group(2)), int(m.group(3))
    pre = m.group(4) or ""
    return (major, minor, patch, 0 if pre else 1, pre)


def semver_gte(actual: str, minimum: str) -> bool:
    return parse_semver(actual) >= parse_semver(minimum)


def _read_json(path: Path) -> dict[str, Any]:
    return json.loads(path.read_text(encoding="utf-8-sig"))


def _capture(cmd: list[str]) -> str | None:
    res = subprocess.run(cmd, capture_output=True, text=True, check=False)
    return res.stdout if res.returncode == 0 else None


def _run(cmd: list[str]) -> None:
    res = subprocess.run(cmd, check=False)
    if res.returncode != 0:
        raise RuntimeError(f"Command failed ({res.returncode}): {' '.join(cmd)}")


def _strip_ns(tag: str) -> str:
    return tag.rsplit("}", 1)[-1]


def parse_project_references(csproj_path: Path) -> list[tuple[str, bool]]:
    """Return ``[(include_path, copies_local), ...]`` for all ``<ProjectReference>`` items."""
    root = ET.fromstring(csproj_path.read_text(encoding="utf-8-sig"))
    refs: list[tuple[str, bool]] = []
    for elem in root.iter():
        if _strip_ns(elem.tag) != "ProjectReference":
            continue
        inc = (elem.attrib.get("Include") or "").replace("\\", "/")
        copies_local = True
        for child in elem:
            if _strip_ns(child.tag) == "Private" and (child.text or "").strip().lower() == "false":
                copies_local = False
        refs.append((inc, copies_local))
    return refs


def _extract_public_members(cs_text: str) -> set[str]:
    """Extract public method/property/field/const/event identifiers declared in a C# source file."""
    names: set[str] = set()
    pattern = re.compile(
        r"\bpublic\s+(?:(?:static|readonly|const|virtual|override|sealed|new|async|extern|unsafe|partial|event|required)\s+)*"
        r"(?:\([^)]*\)\??|[\w<>\[\]?,.\s]+?)\s+([A-Z][A-Za-z0-9_]*)\s*(?:<[^>]+>)?\s*(?:\(|=>|\{|;|=)"
    )
    for m in pattern.finditer(cs_text):
        names.add(m.group(1))
    return names


def _extract_interface_members(cs_text: str, interface_name: str) -> set[str]:
    """Extract member names inside ``public interface <interface_name> { ... }``."""
    m = re.search(rf"public\s+interface\s+{re.escape(interface_name)}\s*\{{([^}}]*(?:\{{[^}}]*\}}[^}}]*)*)\}}", cs_text, re.DOTALL)
    if not m:
        return set()
    body = m.group(1)
    names: set[str] = set()
    for line in body.splitlines():
        line = line.strip()
        if not line or line.startswith("//") or line.startswith("///"):
            continue
        mm = re.search(r"\b([A-Z][A-Za-z0-9_]*)\s*(?:\(|\{)", line)
        if mm:
            names.add(mm.group(1))
    return names


def _extract_member_calls(cs_text: str, type_name: str) -> set[str]:
    """Find ``<type_name>.<Member>`` accesses in C# source (ignoring comments)."""
    cleaned = re.sub(r"//[^\n]*", "", cs_text)
    cleaned = re.sub(r"/\*.*?\*/", "", cleaned, flags=re.DOTALL)
    return set(re.findall(rf"\b{re.escape(type_name)}\.([A-Z][A-Za-z0-9_]*)\b", cleaned))


def check_core_contracts(core_root: Path) -> list[str]:
    """Verify sts2-ai-core exports all cross-mod ABI primitives required by AutoPlay and Teammate."""
    issues: list[str] = []
    required = [
        (core_root / "src/Sts2Rl.Inference/CoreApiVersion.cs", ("class CoreApiVersion", "bool Supports(")),
        (core_root / "src/Sts2Rl.Inference/SharedModContract.cs", ("class SharedModContract", "AutoPlayModId", "TeammateModId", "SharedObsHarmonyId")),
        (core_root / "src/Sts2Rl.Inference/SpireNet/SharedSnmModelCache.cs", ("class SharedSnmModelCache", "MakeKey(", "TryPeekHeader(", "TryGetOrStartLoad(")),
        (core_root / "src/Sts2Rl.SpireObs/Ui/HudExtensionRegistry.cs", ("interface IHostHudExtension", "class HudExtensionRegistry", "OnHostCompactChanged(")),
        (core_root / "src/Sts2Rl.SpireObs/Support/SpireAdvisorShims.cs", ("EnsureObsHooksInstalled(", "RegisterRunContextProvider(", "ResolveRunContext(")),
        (core_root / "src/Sts2Rl.SpireObs/Shim/RunContext.cs", ("ConditionalWeakTable<RunState, DrawPileKnowledge>",)),
    ]
    for path, tokens in required:
        if not path.is_file():
            issues.append(f"Missing shared core contract file: {path.relative_to(core_root).as_posix()}")
            continue
        text = path.read_text(encoding="utf-8")
        for token in tokens:
            if token not in text:
                issues.append(f"sts2-ai-core/{path.relative_to(core_root).as_posix()} missing required contract symbol: {token}")
    return issues


def check_api_surface_usage(core_root: Path, consumer_name: str, cs_text: str) -> list[str]:
    """Verify every referenced cross-mod core symbol actually exists in sts2-ai-core."""
    issues: list[str] = []
    surfaces = [
        ("CoreApiVersion", core_root / "src/Sts2Rl.Inference/CoreApiVersion.cs"),
        ("SharedModContract", core_root / "src/Sts2Rl.Inference/SharedModContract.cs"),
        ("SharedSnmModelCache", core_root / "src/Sts2Rl.Inference/SpireNet/SharedSnmModelCache.cs"),
        ("HudExtensionRegistry", core_root / "src/Sts2Rl.SpireObs/Ui/HudExtensionRegistry.cs"),
        ("SpireObsBridge", core_root / "src/Sts2Rl.SpireObs/Support/SpireAdvisorShims.cs"),
        ("HudTheme", core_root / "src/Sts2Rl.SpireObs/Ui/HudTheme.cs"),
    ]
    for type_name, source_path in surfaces:
        if not source_path.is_file():
            continue
        declared = _extract_public_members(source_path.read_text(encoding="utf-8"))
        used = _extract_member_calls(cs_text, type_name)
        missing = sorted(used - declared)
        if missing:
            issues.append(
                f"{consumer_name} references {type_name} member(s) missing from sts2-ai-core: {', '.join(missing)}"
            )
    return issues


def check_autoplay_repo(autoplay_root: Path, core_root: Path) -> list[str]:
    """Validate Sts2AiAutoPlay host contracts against sts2-ai-core."""
    issues: list[str] = []
    mod_dir = autoplay_root / "src/Sts2Rl.PlayerMod"
    manifest_path = mod_dir / "Sts2AiAutoPlay.json"
    csproj_path = mod_dir / "Sts2AiAutoPlay.csproj"
    if not manifest_path.is_file() or not csproj_path.is_file():
        return [f"Not a valid Sts2AiAutoPlay checkout: {autoplay_root}"]

    manifest = _read_json(manifest_path)
    if manifest.get("id") != "Sts2AiAutoPlay":
        issues.append(f"Sts2AiAutoPlay.json: expected id='Sts2AiAutoPlay', got {manifest.get('id')!r}")
    try:
        parse_semver(str(manifest.get("version", "")))
    except ValueError as exc:
        issues.append(f"Sts2AiAutoPlay.json: {exc}")
    if manifest.get("has_dll") is not True:
        issues.append("Sts2AiAutoPlay.json: has_dll must be true")
    extra_dlls = set(manifest.get("extra_dlls") or [])
    for dll in REQUIRED_SHARED_DLLS:
        if dll not in extra_dlls:
            issues.append(f"Sts2AiAutoPlay.json: extra_dlls must include {dll!r} for add-on mods")

    refs = parse_project_references(csproj_path)
    for req in REQUIRED_SHARED_CSPROJ:
        matched = [copies for inc, copies in refs if inc.endswith(req)]
        if not matched:
            issues.append(f"Sts2AiAutoPlay.csproj: missing ProjectReference to {req}")
        elif not any(matched):
            issues.append(f"Sts2AiAutoPlay.csproj: host mod must ship {req} (Private must not be false)")

    cs_files = sorted(mod_dir.glob("*.cs"))
    combined_cs = "\n".join(p.read_text(encoding="utf-8") for p in cs_files)
    spirenet_cs = (mod_dir / "PlayerAiMod.SpireNet.cs").read_text(encoding="utf-8")
    overlay_cs = (mod_dir / "AiModOverlay.cs").read_text(encoding="utf-8")

    for token in ("EnsureObsHooksInstalled(", "RegisterRunContextProvider(", "SharedSnmModelCache."):
        if token not in spirenet_cs:
            issues.append(f"PlayerAiMod.SpireNet.cs missing required co-install call: {token}")
    if re.search(r"RunContextProvider\s*=", combined_cs):
        issues.append("Sts2AiAutoPlay must not overwrite SpireObsBridge.RunContextProvider directly")
    for token in ("HudExtensionRegistry.Changed", "HudExtensionRegistry.Snapshot()", "OnHostCompactChanged(", "NotifyExtensionThemeSafe("):
        if token not in overlay_cs:
            issues.append(f"AiModOverlay.cs missing HUD extension contract token: {token}")

    issues.extend(check_api_surface_usage(core_root, "Sts2AiAutoPlay", combined_cs))
    return issues


def check_teammate_repo(
    teammate_root: Path,
    core_root: Path,
    *,
    autoplay_root: Path | None = None,
    strict_submodule: bool = False,
) -> tuple[list[str], list[str]]:
    """Validate Sts2AiTeammate add-on contracts against sts2-ai-core (and optionally Sts2AiAutoPlay)."""
    errors: list[str] = []
    warnings: list[str] = []

    tm_dir = teammate_root / "src/Sts2AiTeammate"
    tm_manifest_path = tm_dir / "Sts2AiTeammate.json"
    tm_csproj_path = tm_dir / "Sts2AiTeammate.csproj"
    if not tm_manifest_path.is_file() or not tm_csproj_path.is_file():
        return [f"Not a valid Sts2AiTeammate checkout: {teammate_root}"], warnings

    tm_manifest = _read_json(tm_manifest_path)
    deps: list[dict[str, Any]] = tm_manifest.get("dependencies") or []
    host_dep = next((d for d in deps if isinstance(d, dict) and d.get("id") == "Sts2AiAutoPlay"), None)
    if host_dep is None:
        errors.append("Sts2AiTeammate.json missing dependency entry for 'Sts2AiAutoPlay'")
    elif not host_dep.get("min_version"):
        errors.append("Sts2AiTeammate.json dependency on 'Sts2AiAutoPlay' missing min_version")

    tm_extra_dlls = set(tm_manifest.get("extra_dlls") or [])
    dup_dlls = sorted(tm_extra_dlls & set(REQUIRED_SHARED_DLLS))
    if dup_dlls:
        errors.append(f"Sts2AiTeammate.json must not duplicate host extra_dlls: {dup_dlls}")

    refs = parse_project_references(tm_csproj_path)
    for req in REQUIRED_SHARED_CSPROJ:
        matched = [copies for inc, copies in refs if inc.endswith(req)]
        if not matched:
            errors.append(f"Sts2AiTeammate.csproj missing ProjectReference to {req}")
        elif any(matched):
            errors.append(f"Sts2AiTeammate.csproj must set <Private>false</Private> on {req} to prevent duplicate DLLs")

    cs_files = sorted(tm_dir.rglob("*.cs"))
    combined_cs = "\n".join(p.read_text(encoding="utf-8") for p in cs_files)
    for token in ("EnsureObsHooksInstalled(", "RegisterRunContextProvider(", "HudExtensionRegistry.Register("):
        if token not in combined_cs:
            errors.append(f"Sts2AiTeammate missing required co-install contract call: {token}")
    if re.search(r"RunContextProvider\s*=", combined_cs):
        errors.append("Sts2AiTeammate must not overwrite SpireObsBridge.RunContextProvider directly")

    # Verify Teammate's IHostHudExtension implementation covers every declared member of IHostHudExtension.
    reg_path = core_root / "src/Sts2Rl.SpireObs/Ui/HudExtensionRegistry.cs"
    if reg_path.is_file():
        iface_members = _extract_interface_members(reg_path.read_text(encoding="utf-8"), "IHostHudExtension")
        hud_path = tm_dir / "TeammateHudOverlay.cs"
        if hud_path.is_file():
            impl_members = _extract_public_members(hud_path.read_text(encoding="utf-8"))
            missing_iface = sorted(iface_members - impl_members)
            if missing_iface:
                errors.append(
                    f"TeammateHudOverlay.cs does not implement IHostHudExtension member(s): {', '.join(missing_iface)}"
                )

    errors.extend(check_api_surface_usage(core_root, "Sts2AiTeammate", combined_cs))

    if autoplay_root is not None:
        host_manifest = _read_json(autoplay_root / "src/Sts2Rl.PlayerMod/Sts2AiAutoPlay.json")
        if host_dep is not None and host_dep.get("min_version"):
            min_ver = str(host_dep["min_version"])
            host_ver = str(host_manifest.get("version", ""))
            try:
                if not semver_gte(host_ver, min_ver):
                    errors.append(
                        f"Version mismatch: Sts2AiTeammate requires Sts2AiAutoPlay>={min_ver}, "
                        f"but host version is {host_ver}"
                    )
            except ValueError as exc:
                errors.append(f"Invalid dependency version: {exc}")

        if tm_manifest.get("min_game_version") != host_manifest.get("min_game_version"):
            errors.append(
                f"min_game_version mismatch: AutoPlay={host_manifest.get('min_game_version')!r} vs "
                f"Teammate={tm_manifest.get('min_game_version')!r}"
            )

        host_core_sha = (_capture(["git", "-C", str(autoplay_root / "third_party/sts2-ai-core"), "rev-parse", "HEAD"]) or "").strip()
        tm_core_sha = (_capture(["git", "-C", str(teammate_root / "third_party/sts2-ai-core"), "rev-parse", "HEAD"]) or "").strip()
        if host_core_sha and tm_core_sha and host_core_sha != tm_core_sha:
            msg = (
                f"sts2-ai-core submodule differs: AutoPlay={host_core_sha[:8]} vs Teammate={tm_core_sha[:8]} "
                "(bump both submodules to the same sts2-ai-core commit before releasing)"
            )
            if strict_submodule:
                errors.append(msg)
            else:
                warnings.append(msg)

    return errors, warnings


def build_and_audit_both(autoplay_root: Path, teammate_root: Path, core_root: Path) -> list[str]:
    """Jointly compile both mods against ``core_root`` and run Sts2Rl.PeAudit on both outputs."""
    issues: list[str] = []
    game_data_candidates = (
        autoplay_root / "runtime/game/data_sts2_windows_x86_64",
        teammate_root / "runtime/game/data_sts2_windows_x86_64",
    )
    game_data = next((d for d in game_data_candidates if (d / "sts2.dll").is_file()), None)
    if game_data is None:
        return ["Missing game assemblies (sts2.dll); cannot run --build compatibility verification."]

    publicized_candidates = (
        autoplay_root / "runtime/publicized",
        teammate_root / "runtime/publicized",
        autoplay_root / "third_party/spirenet/host/publicized",
    )
    publicized = next((d for d in publicized_candidates if (d / "sts2.dll").is_file()), None)

    core_dir = core_root.resolve()
    host_csproj = autoplay_root / "src/Sts2Rl.PlayerMod/Sts2AiAutoPlay.csproj"
    tm_csproj = teammate_root / "src/Sts2AiTeammate/Sts2AiTeammate.csproj"
    audit_csproj = core_dir / "src/Sts2Rl.PeAudit/Sts2Rl.PeAudit.csproj"
    publicizer_csproj = core_dir / "tools/Publicizer/Publicizer.csproj"

    with tempfile.TemporaryDirectory(prefix="sts2_compat_") as tmp:
        tmp_path = Path(tmp)
        tm_out = tmp_path / "Sts2AiTeammate"
        tm_out.mkdir()

        if publicized is None and publicizer_csproj.is_file():
            publicized = tmp_path / "publicized"
            publicized.mkdir()
            _run([
                "dotnet", "run", "--project", str(publicizer_csproj), "-c", "Release", "--",
                str(game_data / "sts2.dll"), str(publicized / "sts2.dll"),
            ])

        _run(["dotnet", "build", str(host_csproj), "-c", "Release"])
        tm_cmd = [
            "dotnet", "build", str(tm_csproj), "-c", "Release",
            f"-p:CoreDir={core_dir}/",
            f"-p:GameDataDir={game_data.resolve()}/",
            f"-p:ModOutputPath={tm_out}/",
        ]
        if publicized is not None and (publicized / "sts2.dll").is_file():
            tm_cmd.append(f"-p:SpirePublicizedDir={publicized.resolve()}/")
        _run(tm_cmd)

        leaked = [dll for dll in REQUIRED_SHARED_DLLS if (tm_out / dll).exists()]
        if leaked:
            issues.append(f"Duplicate shared core DLL(s) leaked into Sts2AiTeammate build output: {leaked}")

        for label, out_dir in (("Sts2AiAutoPlay", autoplay_root / "dist/Sts2AiAutoPlay"), ("Sts2AiTeammate", tm_out)):
            if not (out_dir / f"{label}.dll").is_file():
                issues.append(f"Missing built assembly: {out_dir / f'{label}.dll'}")
                continue
            _run(["dotnet", "run", "--project", str(audit_csproj), "-c", "Release", "--", str(out_dir)])

    return issues


def _auto_discover(core_root: Path, explicit_autoplay: Path | None, explicit_teammate: Path | None) -> tuple[Path | None, Path | None]:
    autoplay = explicit_autoplay.resolve() if explicit_autoplay else None
    teammate = explicit_teammate.resolve() if explicit_teammate else None

    # Check if core_root lives at <repo>/third_party/sts2-ai-core.
    parent_repo = core_root.parent.parent if core_root.parent.name == "third_party" else None
    search_bases = [b for b in (parent_repo, parent_repo.parent if parent_repo else None, core_root.parent) if b is not None]

    if autoplay is None:
        for base in search_bases:
            for cand in (base, base / "sts2-ai", base / "ss_ai"):
                if (cand / "src/Sts2Rl.PlayerMod/Sts2AiAutoPlay.json").is_file():
                    autoplay = cand.resolve()
                    break
            if autoplay is not None:
                break

    if teammate is None:
        for base in search_bases:
            for cand in (base, base / "sts2-ai-teammate"):
                if (cand / "src/Sts2AiTeammate/Sts2AiTeammate.json").is_file():
                    teammate = cand.resolve()
                    break
            if teammate is not None:
                break

    return autoplay, teammate


def main(argv: list[str] | None = None) -> int:
    default_core = Path(__file__).resolve().parents[1]
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--core", type=Path, default=default_core, help="Path to sts2-ai-core root.")
    parser.add_argument("--autoplay", type=Path, help="Path to sts2-ai (Sts2AiAutoPlay) repository.")
    parser.add_argument("--teammate", type=Path, help="Path to sts2-ai-teammate (Sts2AiTeammate) repository.")
    parser.add_argument("--no-auto-discover", action="store_true", help="Only inspect explicitly passed repositories.")
    parser.add_argument("--strict-submodule", action="store_true", help="Fail if sts2-ai-core submodule commits differ.")
    parser.add_argument("--build", action="store_true", help="Jointly compile both mods against --core and run Sts2Rl.PeAudit.")
    args = parser.parse_args(argv)

    core_root = args.core.resolve()
    if args.no_auto_discover:
        autoplay_root = args.autoplay.resolve() if args.autoplay else None
        teammate_root = args.teammate.resolve() if args.teammate else None
    else:
        autoplay_root, teammate_root = _auto_discover(core_root, args.autoplay, args.teammate)

    errors = check_core_contracts(core_root)
    warnings: list[str] = []

    if autoplay_root is not None:
        errors.extend(check_autoplay_repo(autoplay_root, core_root))
    if teammate_root is not None:
        tm_err, tm_warn = check_teammate_repo(
            teammate_root, core_root, autoplay_root=autoplay_root, strict_submodule=args.strict_submodule
        )
        errors.extend(tm_err)
        warnings.extend(tm_warn)

    if args.build:
        if autoplay_root is None or teammate_root is None:
            errors.append("--build requires both --autoplay and --teammate repositories.")
        elif not errors:
            errors.extend(build_and_audit_both(autoplay_root, teammate_root, core_root))

    for w in warnings:
        print(f"[WARN] {w}")
    if errors:
        print("ERROR: Cross-mod compatibility check failed:\n  - " + "\n  - ".join(errors), file=sys.stderr)
        return 1

    checked = ["sts2-ai-core"]
    if autoplay_root is not None:
        checked.append(f"AutoPlay ({autoplay_root.name})")
    if teammate_root is not None:
        checked.append(f"Teammate ({teammate_root.name})")
    extra = " + joint build & PeAudit" if args.build else ""
    print(f"OK: cross-mod compatibility verified ({' + '.join(checked)}{extra}).")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
