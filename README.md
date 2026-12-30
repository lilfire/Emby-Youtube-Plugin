# Emby YouTube Plugin

> **Alpha build: 2.0.11-alpha.1.** This branch contains an experimental personal
> YouTube feature for controlled testing on **Emby Server 4.10.1.0**. It is not
> a general production release or a guarantee of complete isolation between users.

## Changes in 2.0.11-alpha.1

- Reuse a native source inventory between library changes, avoiding repeated full database scans for ordinary lists.
- Guard native writes and recheck owner/source authority before responses are written. Persist private source roots and historic aliases; uncertain or corrupt state denies access.
- Improve administrator settings validation and loading feedback, and handle server API keys correctly in the item-list gate.

The source candidate passed 1,351 native observations and 69 component checks on
Emby 4.10.1.0 for Windows. With 62,566 native items, warm sequential Items requests
took about 0.56–0.57 seconds; six concurrent home requests had route medians of
0.65–1.11 seconds. These measurements are from an isolated fixture. See the
[implementation and evidence](verification/FollowUp/PrivateInventory/IMPLEMENTATION.md)
and [remaining work](TODO.md). On Lilflix's Linux installation the native source
barrier is unavailable, so full-scan fallback remains active. Linux source
inventory support and other Emby builds require separate verification; the
access gaps described below remain open.

## Personal YouTube — closed alpha

Enable **Personal YouTube** in the plugin settings and restart Emby. Users
save channel IDs under **YouTube** in their Emby user menu. A saved personal
API key takes priority over the server key. Keys remain on the server.

Select **Skjul Shorts** and **Lagre** in your YouTube user settings
to hide Shorts in shared and personal channels for your account. You can use
this without adding personal channels or an API key. Shorts are visible by
default. Each account keeps its own choice, and older server-wide settings
are ignored. For personal channels, the filter checks short videos with
YouTube and skips those it cannot classify.

Personal channels appear alongside shared channels in the owner's YouTube
view. Each refresh reads YouTube metadata one channel at a time, up to the
server's video limit per channel. The client receives the same official
YouTube watch sources as shared content. No video downloads, media tools or
local video library are required.

**Lagre** reuses your cached lists and fetches only new or missing channels.
Removing a channel or switching keys keeps the other loaded lists. Changing
**Skjul Shorts** filters cached videos and can check short clips with YouTube
without spending Data API units. Hiding Shorts can leave fewer videos until the
next refresh. To fetch every channel immediately, use **Flere valg → Oppdater
alle kanaler**. This uses API quota. Emby channel
scans refresh personal lists in the background at most once per 30 minutes.
After the first fetch, the plugin stores encrypted metadata for each channel
in the owner's private data directory. Restarts and compatible plugin updates
reuse these lists for up to seven days from the last successful fetch. Only
missing, expired, damaged or incompatible lists need a new request at startup.
A failed background refresh leaves the current view available. Removing a
channel or deleting the profile removes its cached lists. Personal videos
are excluded from global search, offline Sync and native watch history.

Use Emby's **Mark played** or **Mark unplayed** on a personal video or channel.
Marking a channel applies to all videos in its current listing, including those
on other pages. A new unwatched video makes the channel unwatched again.
The plugin saves these marks in your private profile across refreshes and
restarts. Removing a channel clears its marks. Deleting the profile clears all
personal marks.

### YouTube video details in Emby Web

The detail page shows the uploader, publication date, engagement counts and a
separate description. Available channel artwork, subscriber count, category,
language and YouTube links come from the existing catalog requests. Shared
artwork may load from YouTube's image CDN. Personal artwork uses the existing
authenticated Emby image route. If a banner or high-resolution image is
unavailable, the page can fall back to the video thumbnail.

**More from** uses Emby's horizontal card list to show up to 16 other videos
in the user's accessible channel listing, newest first. It skips the current
video and duplicates. Videos opened from a mixed feed need a matching saved
channel for this row. Opening a detail page makes no YouTube Data API calls.
After a server restart, some shared metadata is available only after the
next channel refresh.

Personal videos keep the latest reported playback start for up to 500 videos
per channel in the owner's private profile. Manual played marks are independent.
Removing a channel or deleting the profile clears its playback dates.

The layout was tested with Emby Web 4.10.1.0. If the expected item module
hooks are missing, the plugin leaves the module unchanged. Native TV clients
use their own layouts.

### Earlier alpha builds

Earlier alpha builds created local libraries. Keep their access controls
installed until any existing libraries have been removed and cleanup verified.
The deployment and playback reports below describe those older builds.

Lilflix was updated to 2.0.11-alpha.1 on 2026-10-15. The installed DLL hash,
startup controls, HA integration and selected server-key/user API calls were
verified; the user list calls returned HTTP 200 in about 1.5–1.8 seconds. See the
[deployment record](verification/PersonalChannels/LILFLIX-ALPHA-DEPLOYMENT.md).
Later isolated investigations found access gaps in recommendations, metadata,
playlists, Sync, audio/HLS and cache content. Use controlled test content;
the alpha acceptance applies only to its recorded tests. The
[evidence index and approval levels](verification/FollowUp/K/INDEX.md)
separate the deployed DLL, later test builds and unverified clients.

Verified scope includes Chrome playback, actual Emby AndroidTv **1.8.54g** video
playback and active audio output, and Docker checks with real Google metadata,
two channels, account access checks, restart recovery, interrupted buffering
and deletion. Android mobile and other clients remain unverified. All Emby
routes, offline/Sync and client caches are not covered by a universal privacy
guarantee. Use controlled test accounts and content. See the
[alpha acceptance report](verification/PersonalChannels/CLOSED-ALPHA-ACCEPTANCE.md).

An Emby channel plugin for browsing YouTube content with the official YouTube Data API v3.

The plugin adds a YouTube entry to Emby and lets you browse saved channels, playlists, Watch Later-style playlists, trending videos, categories, and Shorts from one place.

## Changes in this fork

This fork builds on [the original Emby YouTube Plugin](https://github.com/eliasbruno124-dev/Emby-Youtube-Plugin), version 2.0.9.3, and adds:

- **Automatic watched channel folders.** A saved channel and its Videos/Shorts/Live folders become watched when their displayed listing contains at least one accessible video and every accessible video is watched. They disappear from Emby's unwatched filter and reappear when a new unwatched video arrives or a video is marked unwatched.
- **Separate state for each Emby user.** Folder status follows that user's existing video history. Synchronization changes only the folder's watched flag; it preserves favorites, ratings, playback position and other user data.
- **Migration of existing channel folders.** Existing folders gain the ownership marker needed for synchronization after their owning YouTube provider is verified. Migration runs on startup and after successful channel refreshes.
- **Correct handling of filtered and bounded listings.** Confirmed unavailable videos, including age-restricted videos and videos that disable embedding, no longer incorrectly leave a channel's load marked incomplete. Reaching the deliberate pagination limit after successful requests also counts as a completed listing. Actual fetch failures and unresolved playable videos still defer folder updates.
- **Fresher channel uploads.** Upload-list cache duration is reduced from six hours to 55 minutes to support hourly channel refreshes. Set **Refresh Internet Channels** to run every hour in Emby's scheduled tasks; installing the fork does not change that schedule automatically. Ordinary playlists retain their six-hour cache.

The changes have passed 25 local regression groups and server-side checks on Emby 4.10.1.0, including existing-folder migration and watched/unwatched filter transitions. See [verification results and remaining client checks](docs/folder-watch-state-verification.md).

## Highlights

- Add YouTube channels by `@handle` or channel ID.
- Add playlists as their own Emby folders.
- Add search folders for occasional YouTube searches.
- Create Watch Later-style folders from playlist IDs.
- Show Trending and category folders for a selected region.
- Split channels into Videos and Shorts when those folders have content.
- Hide Shorts for your own account in shared and personal channels.
- Hide empty playlists, categories, and Shorts folders.
- On Emby 4.10+, open **Server settings → YouTube → Appearance** and enable **Show Latest YouTube on Home**. Each viewer gets one **Latest YouTube** row with the newest uploads from shared channels and their own personal channels, sorted by publication date. The row defaults to **Unplayed**. Mark a video unplayed to make it eligible again. Personal videos appear as the viewer's channels finish refreshing. The plugin manages this row separately from Emby's **Latest Media** library picker.
- Leave **Show a separate folder and Home row for each shared channel** off to keep a single YouTube tile in **My Media**. Enable it if you also want individual shared channel folders and rows. Turning both options off restores the original Latest Media settings.
- Track estimated daily YouTube API quota usage.
- Derive saved-channel and Videos/Shorts/Live folder watched state from each user's accessible videos.


## Screenshots

### Setup Guide

<img width="740" alt="Setup guide 1" src="docs/screenshots/setup%201.png" />
<br>
<img width="740" alt="Setup guide 2" src="docs/screenshots/setup%202.png" />
<br>
<img width="740" alt="Setup guide 3" src="docs/screenshots/setup%203.png" />
<br>
<img width="740" alt="Setup guide 4" src="docs/screenshots/setup%204.png" />
<br>
<img width="740" alt="Setup guide 5" src="docs/screenshots/setup%205.png" />

### Emby Root Folder

<img width="900" alt="Emby root folder" src="docs/screenshots/Root%20Folder.png" />

### Channel Folders

<img width="900" alt="Channel folder layout" src="docs/screenshots/channel%20folder.png" />

### Video Listing

<img width="900" alt="Trending video listing" src="docs/screenshots/trending%20videos.png" />

## Requirements

- An Emby Server.
- A YouTube Data API v3 key from Google Cloud. The built-in Setup Guide walks you through creating one.
- .NET 8 SDK, only if you want to build the plugin from source.

The API key only needs access to public YouTube data. After installation, open the plugin settings and use the built-in **Setup Guide** to create and restrict the key.

## Development

Build with `dotnet build Emby-Youtube-Plugin.sln -c Release`. The solution builds
the runtime adapter before embedding it in the plugin DLL. See the
[source map](docs/architecture.md) and [regression guide](verification/README.md)
for the component boundaries, test commands and optional Emby checks.

## Installation

For **2.0.10-alpha.1 personal libraries**, use the alpha instructions above.
The following steps describe the existing shared YouTube channel feature;
that feature uses the administrator's settings and key.

1. Download the latest `Emby.YouTubePlugin.dll` release.
2. Copy the DLL into Emby's  `programdata/plugins` folder.
3. Restart Emby.
4. Open the YouTube plugin settings.
5. Use the **Setup Guide** tab to create a YouTube Data API v3 key.
6. Paste the API key into the **Settings** tab.
7. Add at least one channel, playlist, or search entry.
8. Save the settings.

Useful Google Cloud pages:

- YouTube Data API v3: https://console.cloud.google.com/apis/library/youtube.googleapis.com
- Credentials: https://console.cloud.google.com/apis/credentials

## Saved Content

The **My YouTube Content** field accepts:

- `@handle`, for example `@MrBeast`
- Channel IDs starting with `UC...`
- Playlist IDs starting with `PL...`
- Plain search text

Handles, channel IDs, and playlist IDs are the best options because they avoid the separate daily `search.list` limit. Plain search text works too, but each result page uses one Search Queries call.

The **Watch Later Playlists** field accepts playlist IDs. Each playlist becomes its own top-level folder and can be checked regularly for new videos.


## Watched channel folders

Saved channels and their Videos/Shorts/Live folders are watched when they contain
at least one accessible, materialized video and every such video is watched for
that Emby user. A new unwatched video or an unwatched mark makes the folder
unwatched again. Empty folders default to unwatched. Incomplete loads defer the
calculation until a successful refresh. Updates wait for scanning to settle.

This uses Emby's existing video history, separately for each user, and only
changes the folder's `Played` field. It does not sync Google watch history or
describe videos beyond the configured listing limit.

If a client's manual folder action changes its videos, those video states drive
the result. If it changes only the folder, the derived state is restored. The
plugin never interprets a folder update as a command to mark videos.

Ownership is verified with the plugin's provider marker and stable external ids.
On startup and after a completed channel refresh, folders from older versions
acquire that marker only after their parent channel is mapped to this plugin's
registered provider. Emby does not reliably merge provider markers into existing
folders during refresh, so the plugin saves and reads back the marker explicitly.
Playlists, search folders, trending and categories are excluded.

Build and local checks are described in
[folder-watch-state verification](docs/folder-watch-state-verification.md).

## Quota

Most browsing uses low-cost YouTube API endpoints:

| Action | Endpoint | Typical cost |
| --- | --- | --- |
| Channel uploads | `playlistItems.list` | 1 unit |
| Playlist videos | `playlistItems.list` | 1 unit |
| Video details | `videos.list` | 1 unit per batch |
| Categories | `videoCategories.list` | 1 unit |
| Search folders | `search.list` | 1 Search Queries call |

The plugin caches responses on disk. Channel upload lists expire after 55
minutes so an hourly Emby channel refresh can discover new videos. The refresh
schedule itself is controlled by Emby's **Refresh Internet Channels** task;
changing its interval does not change ordinary media-library disk monitoring.
Other playlists retain their six-hour cache. Search results are cached longer because
`search.list` has a separate default limit of 100 calls per day, while most
other endpoints share the regular 10,000-unit daily bucket.

### Sharing the server quota

Open **Server quota distribution** in the plugin settings to review usage and
change the split. Shared channels, playlists, saved searches, Trending and
Categories use the server key. The server can use the entire daily budget
when nobody is sharing it. Otherwise the plugin reserves a separate allowance
for shared tasks in each bucket.

- **Automatic** uses the highest daily server consumption in the preceding
  seven Pacific calendar days plus 20%, rounded up and capped at the daily
  limit. A required bucket with no recorded demand starts at 20%. With no
  shared content, both reserves start at zero. **Manual** sets explicit
  limits for units and searches.
- **Equal** divides the rest among enabled accounts with personal channels
  using the server key. A first lookup also joins the caller for that day,
  even before they save a channel. **Weighted** accepts whole numbers from
  0 to 100. The default is 1. A weight of 2 gets twice the share of 1,
  and 0 prevents further personal use of the server key.
- Limits adjust when membership or settings change. Today's usage stays
  charged to each Emby account. Whole units go to the largest fractional
  remainders, with account IDs breaking ties. Nobody can borrow another
  user's unused allowance. Personal settings show only the owner's usage.
- Personal keys do not receive a server share. Removing one allows access
  at the next reset, including after profile deletion and recreation.
  Use a separate Google Cloud project for an independent quota.

The plugin records each outbound attempt, including retries, before sending
it. Cached responses cost nothing. Counts are stored in `youtube-quota.json`
under Emby's data directory. Usage recorded before upgrading counts against
today's total without being attributed to a user. Quotas reset at midnight
Pacific time. Other applications using the same project can exhaust the
Google quota earlier.

## Notes

- The existing shared channel feature uses the official YouTube API and player.
  Personal channels also use remote YouTube playback.
- Personal libraries use the server's YouTube API key and quota when the user has no
  personal key. A saved personal key takes priority. Leaving the field blank keeps
  it, and clearing it permits server-key use from the next daily reset. If neither key
  is configured, the channels stay saved until a key is available and a refresh starts.
  A rejected personal key does not trigger a retry on the server's quota.
- The plugin requests captions off, but some TV and Android players may ignore this.
- Resume and player cleanup depend on the Emby client. Bundled players may not use the server-side fixes.
- Private account data is not supported. Use channels and playlists accessible with your API key.
- After updating, restart Emby. If the web app still looks outdated, clear its browser cache.

## License

This project is licensed under the MIT License. See [LICENSE](LICENSE) for details.

## Support the Developer

This plugin is free and open-source, maintained with a lot of love in my spare time. If it brings value to your Emby setup, a small donation would mean the world to me.

<p align="center">
  <a href="https://paypal.me/eliasbruno123">
    <img src="https://img.shields.io/badge/Donate%20with-PayPal-0070BA?style=for-the-badge&logo=paypal&logoColor=white" alt="Donate with PayPal">
  </a>
</p>
