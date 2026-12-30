# Verification of 1.0.0-preview.1

The Windows offline suite includes the Release build, the Emby Server
4.10.1.0 assembly checks and 75 stress checks. See the
[regression guide](../verification/README.md) for commands and coverage.

| Area | What the tests exercise |
| --- | --- |
| Initial setup | Two settings pages and their controllers, embedded resources, default preferences and a new quota ledger |
| Personal profiles | Encrypted listings, per-user quotas, keys, cache reuse, restart and account removal |
| Access | Owner, administrator, anonymous, revoked and other sessions, incomplete dispatcher setup and private media references |
| Recovery | Per-account journals, missing markers, interrupted publication and restart |
| Playback | Device selection, playback state, resume and six dashboard modules |
| Load | Concurrent saves, stuck jobs, process termination, timeouts and storage limits |

The package comparison checks the source revision, public API, embedded
resources and six dashboard transformations against a second build. Module
URLs carry the build identifier. Reapplying each patch must leave the same
result, including the player controls and the Back action.

The separate [Edge checks](../verification/FollowUp/I/Run-Browser.mjs) use
the plugin's HTML and JavaScript with simulated server responses.

## Watched status

Shared folder status follows the videos visible to each viewer. Tests cover
plugin-owned folders, incomplete scans, empty lists, filtering, refreshes,
retries and independent users. On a live client, check the unplayed filter
after watching the last video and again after a new upload.

## Limits

These checks use local assemblies and synthetic accounts. They do not
establish playback or isolation on a running server, real clients or the
live YouTube service. See the [open issues](../TODO.md) and the
[release checklist](../verification/RELEASE.md) before distribution.
