# Plugin architecture

The server loads one `Emby.YouTubePlugin.dll`. The [project](../Emby.YouTubePlugin.csproj)
stays at the repository root to keep build and packaging commands stable.
Only `src/**/*.cs` is compiled into the main project. The adapter has its own
project and is embedded alongside Harmony. The server-facing target is .NET 6.

## Source map

| Directory | Responsibilities |
| --- | --- |
| [Plugin](../src/Plugin) | Plugin registration, startup, shutdown, configuration and settings pages |
| [Configuration](../src/Configuration) | Server endpoints, validation, channel lookup and shared content settings |
| [Channels](../src/Channels) | Shared channel tree, folder mapping, Shorts detection, polling and repairs |
| [YouTube](../src/YouTube) | API requests, retries, shared responses, video metadata and quota accounting |
| [Personal](../src/Personal) | Profiles, background jobs, virtual catalogs, private caches and recovery |
| [Emby](../src/Emby) | Native access decisions, Harmony hooks, source inventory, events, Sync and transport |
| [Home](../src/Home) | Row layout, exclusion tracking, synchronization and folder watch state |
| [Playback](../src/Playback) | Playback intent, device classification, source selection and resume |
| [Web](../src/Web) | Emby dashboard interception and JavaScript module transformations |
| [Infrastructure](../src/Infrastructure) | Logging, HTTP client creation and embedded dependency loading |

The top-level [Configuration](../Configuration) directory holds browser assets.
Emby menu links use a content suffix on `YouTubeConfiguration` and
`YouTubePersonalSettings`. The original paths remain available for bookmarks.
After editing either HTML or JavaScript, use the suffix reported by
`MappingChecks.CheckPages` in the HTML controller name and in `Plugin.ConfigurationPages`.
This keeps both URLs fresh when Emby reuses a cache validator across releases.
The player HTML has an explicit manifest name. Keep the adapter resource name
consistent with [EmbeddedDependencyLoader](../src/Infrastructure/EmbeddedDependencyLoader.cs).

## Startup and request paths

1. [PluginEntryPoint](../src/Plugin/PluginEntryPoint.cs) coordinates the lifetime
   of the poller, resume coordinator, image repairs, playback hooks and Home sync.
2. [PersonalYouTubeBootstrap](../src/Personal/PersonalYouTubeBootstrap.cs) installs
   access checks before starting the catalog worker. Account cleanup can run
   when personal browsing is disabled.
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
   [HomeSectionStore](../src/Home/HomeSectionStore.cs) records the exclusions added
   by the plugin so disabling a row preserves the user's own settings.

## Storage and runtime boundaries

- Each account has a separate publication journal under `publication-owners`.
  The store verifies its owner, digest and required markers before use.
  Recovery can isolate a damaged owner record from other accounts.
- [Fixtures](../src/Personal/Fixtures) provides the local job used by isolated
  server tests. The personal catalog plays directly through YouTube.
- Harmony callbacks, native service names and runtime property names depend
  on the Emby server build. Check the bindings against the target assemblies.

## List performance and paging

The `Emby.YouTubePlugin.Lists` diagnostic listener reports timings in milliseconds.
`OwnerLeaseMs` and `SourceLeaseMs` accumulate time entering their respective
leases. `CaptureWaitMs` measures explicit waiting for the background capture.
`BuildMs` records the worker's construction time for the returned inventory
revision. It can recur on warm requests and overlap the wait. A zero value can
also mean that a path did not use that worker. Do not sum these with `ScanMs`.

`PlaylistMs` includes `PlaylistWaitMs`, the time spent waiting to read playlist
batches while Emby writes to the library. This happens before the inventory
lease. Batches share five seconds for retries, with at least one 250 ms
turn per batch. A busy writer can otherwise turn a single batch of 128
playlists into 128 individual checks. `Unstable` counts playlists that
needed individual checks because the batch could not be verified. `Detailed`
also includes mixed batches and single playlists. Each request reads current
membership because membership edits can leave the inventory revision unchanged.

For extension-provided pages the plugin counts only cards checked for the
current user. Returning the provider's unfiltered total could expose hidden
items. The remaining client paging limitation and the large-library test plan
are documented in [TODO](../TODO.md).
