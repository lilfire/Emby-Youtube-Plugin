# Plugin structure and regression report

Run on 30 December 2026 from a clean, detached Windows x64 worktree named
`endtest`. The baseline was `184ddab`. The code and test runner under test
were committed as `94cb730`. These results predate the text-only Setup Guide
and its new page aliases. The SDK was 8.0.416, the plugin target was net6.0 and the
verification programs ran under .NET 8.

All 21 steps passed, including the build, WebDetails and Compatibility.
The other 18 suites recorded 1,000 observations with some overlap. The
stress suite confirmed fixture removal and exit of all tracked processes.

## Build identity

| Build | SHA-256 of Emby.YouTubePlugin.dll |
| --- | --- |
| Baseline | `062AF869E584DC1CC884E992179724155EDD397C6F80F3CAC92AC912722E164F` |
| Clean candidate | `6D18070C9C8DCD0F11583DC906A3352114F1FE31ED37A67E59AF8EFF678F4361` |

The build used each project's own `bin` and `obj` in that worktree. The main
output was `bin/Release/net6.0/Emby.YouTubePlugin.dll`. The runner checked its
hash before and after testing. All 16 test output copies matched the candidate.
The native assembly check separately checked its temporary plugin copy at both
boundaries. There was no server deployment, daemon or allocated server port.

The clean solution built with zero warnings and zero errors. A separate build
sweep compiled all 45 active verification projects in Release. Building an audit
or integration fixture does not execute its scenarios.

## Regression scope

Run [the regression script](../Run-Regression.ps1) with `-IncludeStress`,
`-BaselinePlugin`, `-ServerSystem` and `-DashboardPath` as described in the
[guide](../README.md). The Emby binaries and Web modules were from Windows
4.10.1.0. Each console suite ran as its own process. The per-suite figures
below count observations, including positive controls and expected denials.
There is overlap, including 19 lease checks shared with the profile suite.

| Suite | Observations | Examples |
| --- | ---: | --- |
| WatchState | 65 | Folder propagation, device rules, resume, Home layout, adapter loading |
| Profiles | 370 | Revisions, cache, channel pages, keys, quota, mapping and jobs |
| TransferLeases | 37 | Concurrent writes, cancellation, bounded admission |
| Coverage | 11 | Query coverage and allocation |
| LiveHistory | 20 | Revocation and persisted references |
| Outbound | 26 | Nested payload filtering |
| Provenance | 57 | Source and output ownership |
| Probe | 54 | Inventory, owner visibility and interrupted capture |
| E | 126 | Journal and interrupted publication, zero skipped in this mode |
| StoreChecks | 44 | Rotation, revocation and response races |
| Uploads | 15 | Retry, quota and Atom parsing |
| Validation | 19 | Administrator settings and description encoding |
| J | 18 | Harmony conflicts and synthetic tool behavior |
| CrashRecovery | 32 | Process interruption and owner scope |
| MetadataChecks | 8 | Active publication, owner and foreign visibility, reader ordering |
| ScopeChecks | 9 | Private scope reconciliation |
| EmbyAssemblies | 14 | Native dispatcher, authentication adapters, 36 menu aliases |
| Closure | 75 | Tool termination, deadlines, storage, 500 queued saves and 1,000 owners |

Two J observations deliberately reproduce the limitations of a synthetic
Harmony target when another prefix takes priority or a patch is removed.
The native assembly smoke test separately confirms that the production
dispatcher reports an incomplete hook set as unavailable. The inventory
probe also includes negative controls for an earlier prototype. These are
compatibility checks, not certification of every possible deployment.

## Compatibility and behavior

- The baseline comparison retained 533 public types and members and all
  16 resource names. Non-DLL resource bytes matched. The six dashboard
  transformations returned identical output for the same module inputs.
  The separate WebDetails check covered repeated application and an
  unsupported item module.
- The personal catalog test measured five provider calls for two populated
  pages, down from six. Both video batches were retrieved. Cancellation
  and revocation prevented subsequent requests and charges.
- A reduced channel limit followed by Shorts filtering, restart and a return
  to the original limit preserved the fetched capacity. Tests also cover
  incompatible display flags, changed settings during a request, expired
  data and an undersized cache.
- The new shutdown test failed before the fix. Progress saved at 45 seconds
  and advanced to 53 seconds during the write throttle now reloads at 53.
- The concurrent inventory probe verified separate wait measurements for
  two successful readers of one revision while a third reader disconnected.
  See [the timing definitions](../../docs/architecture.md).
- Syntax checks covered the changed Python and PowerShell programs, three
  configuration JavaScript files and the patched item module.

## Boundaries

HTTP providers, user sessions, tool processes and media were simulated.
The assembly test used real Emby binaries in a local process. The run did
not start an Emby server or test a live Google account, Linux, real TVs,
end-to-end playback, full-disk injection or browser interaction. The
large-library latency and extension paging questions in [TODO](../../TODO.md)
remain open. No broader isolation or release-readiness claim follows from
these results.

## Follow-up for the text-only Setup Guide

All 20 selected steps passed with the dashboard, native assemblies and
stress tests enabled. The updated DLL has SHA-256
`585E5AF541E95075ACAAF80E1187C302A617106EF92C3A77F103BC25F10C5136`.
The profile suite now includes two checks for the embedded guide. The native
assembly check resolved 38 page names, including all 36 earlier aliases.

The strict baseline test expects identical resources. For this change a
separate comparison against the clean candidate above checked the removal
of seven guide PNGs and the public image service and request type. Of the
remaining non-DLL resources, only the administrator HTML and JavaScript
changed. All six dashboard module transformations still matched.

Local browser checks at widths of 390 and 1,060 pixels covered opening and
closing the guide, saving a simulated key and adding a channel. The five
README screenshots use sample data and local Emby Web components. No
Google Cloud operation or live server configuration was performed.
