"""MkDocs hook that overlays sts2-ai-core/site/shared/ underneath a repo's local docs_dir.

Allows both sts2-ai and sts2-ai-teammate to share the common player manual chapters,
stylesheets, and assets from the sts2-ai-core submodule with zero file duplication,
while letting each repository keep its own index, exclusive chapters, and changelog.
"""
from __future__ import annotations

import atexit
import shutil
import tempfile
from pathlib import Path
from typing import Any

SHARED_DOCS_DIR = Path(__file__).resolve().parents[1] / "site" / "shared"
_TEMP_DIRS: list[Path] = []


def _cleanup() -> None:
    for d in _TEMP_DIRS:
        shutil.rmtree(d, ignore_errors=True)
    _TEMP_DIRS.clear()


atexit.register(_cleanup)


def _copy_tree(src: Path, dst: Path) -> None:
    if not src.is_dir():
        return
    for item in src.rglob("*"):
        if item.is_file():
            target = dst / item.relative_to(src)
            target.parent.mkdir(parents=True, exist_ok=True)
            shutil.copy2(item, target)


def on_config(config: Any) -> Any:
    """Merge shared docs and repo-local docs (local overrides shared) before plugins scan docs_dir."""
    if not SHARED_DOCS_DIR.is_dir():
        return config
    local_docs = Path(config["docs_dir"]).resolve()
    merged = Path(tempfile.mkdtemp(prefix="sts2-mkdocs-"))
    _TEMP_DIRS.append(merged)
    _copy_tree(SHARED_DOCS_DIR, merged)
    _copy_tree(local_docs, merged)
    config["docs_dir"] = str(merged)
    return config
