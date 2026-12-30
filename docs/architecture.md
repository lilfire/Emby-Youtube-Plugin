# Plugin architecture

The server loads one `Emby.YouTubePlugin.dll`. The [project](../Emby.YouTubePlugin.csproj)
stays at the repository root to keep build and packaging commands stable.
Only `src/**/*.cs` is compiled into the main project. The adapter has its own
project and is embedded alongside Harmony. The server-facing target stays
on .NET 6 for existing Emby installations.

## Source map

| Directory | Responsibilities |
| --- | --- |
| [Plugin](../src/Plugin) | Plugin registration, startup, shutdown, configuration and upgrades |
| [Configuration](../src/Configuration) | Server endpoints, validation, channel lookup and shared content settings |
| [Channels](../src/Channels) | Shared channel tree, folder mapping, Shorts detection, polling and repairs |
| [YouTube](../src/YouTube) | API requests, retries, shared responses, video metadata and quota accounting |
| [Personal](../src/Personal) | Profiles, background jobs, virtual catalogs, private caches and recovery |
| [Emby](../src/Emby) | Native access decisions, Harmony hooks, source inventory, events, Sync and transport |
| [Home](../src/Home) | Row layout, backup and restoration, synchronization and folder watch state |
| [Playback](../src/Playback) | Playback intent, device classification, source selection and resume |
| [Web](../src/Web) | Emby dashboard interception and JavaScript module transformations |
| [Infrastructure](../src/Infrastructure) | Logging, HTTP client creation and embedded dependency loading |

The top-level [Configuration](../Configuration) directory holds browser assets.
Page aliases, type names and embedded resource names are compatibility contracts.
The player HTML has an explicit manifest name. Keep the adapter resource name
consistent with [EmbeddedDependencyLoader](../src/Infrastructure/EmbeddedDependencyLoader.cs).

## Startup and request paths

1. [PluginEntryPoint](../src/Plugin/PluginEntryPoint.cs) coordinates the lifetime
   of the poller, resume coordinator, image repairs, playback hooks and Home sync.
2. [PersonalYouTubeBootstrap](../src/Personal/PersonalYouTubeBootstrap.cs) installs
   access checks before starting the catalog worker. Cleanup of prior publications
   can still run when personal browsing is disabled.
3. Emby indexes the shared channel globally. Personal items are projected into
   authorized responses by [Discovery](../src/Emby/Discovery). The session and
   the current profile determine access. A virtual item ID alone grants no access.
4. [Jobs](../src/Personal/Jobs) coalesces owner updates. A refresh reuses channel
   metadata for successive pages within one channel and one owner. The request
   policy verifies the snapshot and accounts for each outbound attempt.
5. [VideoMetadataReader](../src/YouTube/VideoMetadataReader.cs) handles the display
   fields for both catalogs. The shared response cache and private listing store
   have separate lifetimes and ownership. Personal listings retain their original
   fetch capacity and display flags, including after a Shorts preference change.
6. [HomeSectionLayout](../src/Home/HomeSectionLayout.cs) defines managed rows.
   [HomeSectionStore](../src/Home/HomeSectionStore.cs) records the original layout
   and exclusions before the manager modifies user settings.

## Compatibility and historical code

- [Legacy](../src/Personal/Legacy) isolates the older local publication path.
  `StartLocalFixture` is still invoked by verification through reflection. The
  normal catalog uses `Start`. The cleanup path still uses the tool-process helper.
  Keep journal, recovery and native access checks available for old collections.
- [Caption metadata](../verification/Legacy/YouTubeCaptionMetadata.cs) was already
  excluded from compilation. The active caption guard remains in Playback.
- Private Harmony callbacks and runtime property names require explicit checks
  before renaming. The public `YouTubeChannel.LogPublic` entry remains available
  for previous callers. Internally, services log through `PluginLog`.

## List performance and paging

The `Emby.YouTubePlugin.Lists` diagnostic listener reports timings in milliseconds.
`OwnerLeaseMs` and `SourceLeaseMs` accumulate time entering their respective
leases. `CaptureWaitMs` measures explicit waiting for the background capture.
`BuildMs` records the worker's construction time for the returned inventory
revision. It can recur on warm requests and overlap the wait. A zero value can
also mean that a path did not use that worker. Do not sum these with `ScanMs`.

For extension-provided pages the plugin counts only cards checked for the
current user. Returning the provider's unfiltered total could expose hidden
items. The remaining client paging limitation and the large-library measurements
are documented in [TODO](../TODO.md).
