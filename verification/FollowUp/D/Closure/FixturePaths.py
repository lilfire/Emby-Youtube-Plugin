"""Recognize D's ignored worktree fixtures and the previous external store."""
from pathlib import Path

ROOT = Path(__file__).resolve().parents[4]
EXTERNAL = Path('D:/CodexFixtures/Emby-Youtube-Plugin-B-20261019').resolve()
LOCAL = ROOT/'bin/d'

def owned(path, *prefixes):
    if path.parent not in (LOCAL, EXTERNAL) or not path.name.startswith(prefixes):
        return False
    return path.resolve() == path and not any(ancestor.is_symlink() or
        (hasattr(ancestor, 'is_junction') and ancestor.is_junction()) for ancestor in (path, *path.parents))
