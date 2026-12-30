"""Recognize D's ignored worktree fixtures and dedicated external test storage."""
from pathlib import Path

ROOT = Path(__file__).resolve().parents[4]
EXTERNAL = Path('D:/CodexFixtures/Emby-Youtube-Plugin-Preview').resolve()
LOCAL = ROOT/'bin/d'

def owned(path, *prefixes):
    if path.parent not in (LOCAL, EXTERNAL) or not path.name.startswith(prefixes):
        return False
    return path.resolve() == path and not any(ancestor.is_symlink() or
        (hasattr(ancestor, 'is_junction') and ancestor.is_junction()) for ancestor in (path, *path.parents))
