# Verification summary

This page summarizes the checks that matter for the current plugin. See
the [regression guide](../verification/README.md) to repeat them and the
[open tasks](../TODO.md) for the remaining work.

## Latest offline checks

On 30 December 2026 all 21 steps passed, including 75 stress checks.
The runner confirmed cleanup of the temporary data and child processes.
The 39 verification projects also built from a separate checkout at
`b15ccbf`. Building every project does not run the optional integration
scenarios.

The Windows x64 run used the .NET 8 SDK, the .NET 6 plugin, Emby Server
4.10.1.0 assemblies and Emby Web modules. The comparison build was
`905c1a6`, which includes the text-only Setup Guide. The cleanup changes
the test layout and documentation. Production source and resources are
unchanged.

The tested DLL's SHA-256 was
`1C10140E468FD9CF78444E8D1F271E15831D176E63464667BEDB3BCBED851FF5`.

| Area | What was checked |
| --- | --- |
| Compatibility | 522 public types and members, nine manifest names, non-DLL resource bytes and six dashboard transformations |
| Emby integration | Native dispatcher wiring, missing hooks, 38 page names, owner access and denial for other or revoked sessions |
| Profiles and listings | Per-user quotas, encrypted caches, pagination, key changes, expiry, retries and cancellation |
| Home and playback | Folder state, personal marks, Home rows, device selection and resume after restart |
| Storage and recovery | Publication journal, concurrent readers, interrupted writes, account cleanup and process termination |
| Settings | Shared content validation, embedded Setup Guide links and absence of the retired guide images |

The suites include expected denials, negative controls and overlapping
checks. A successful run verifies the tested build and inputs. It does
not grant release approval.

## Watched status

Shared folder status follows the current viewer's accessible videos. The
regression suite covers empty, incomplete and filtered listings, legacy
folder ownership, refreshes, retries and independent users. Earlier isolated
Emby checks also verified the unplayed filter after the last video was
watched and after a new upload appeared. Repeat those checks on the client
and server build being released.

## Important findings from earlier work

- The shutdown regression restores the last reported position at 53 seconds
  even if the last scheduled write was at 45 seconds.
- A two-page personal channel listing reuses channel metadata across pages.
  The test needs five provider calls, down from six. Revocation stops later
  requests. Reducing the display limit preserves the original cache capacity.
- Earlier alpha builds published local media. Current personal listings use
  remote playback. Existing local libraries still need access controls during
  cleanup. Follow the [recovery instructions](../verification/PersonalChannels/alpha-package/INSTALL.md)
  before upgrading or restoring an old installation.
- Previous browser checks exercised the Setup Guide at 390 and 1,060 pixels
  with a simulated key and channel. The README screenshots use sample data.

## Limits and next checks

The offline run uses simulated sessions and providers. It does not start
an Emby server or exercise live Google accounts, physical TVs or Linux.
Earlier integration tests apply to their specific binaries and environments.
Client caches and previously downloaded copies require separate review.

Large-library startup latency and **Show all** paging remain open.
The [timing definitions](architecture.md#list-performance-and-paging)
explain which measurements overlap. Use the [release checklist](../verification/RELEASE.md)
for platform, access and recovery tests on the exact candidate.
