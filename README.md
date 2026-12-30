# Emby YouTube Plugin

Browse YouTube channels, playlists and saved searches in Emby. Administrators
choose what everyone can watch. With **Personal YouTube** enabled, each viewer
can add their own channels, hide Shorts and see new uploads alongside shared
videos on the Emby Home screen.

The plugin uses the YouTube Data API v3 for listings and plays videos directly
from YouTube. You do not need a local video library or a downloader. The plugin
does not sign in to a Google account, import private Watch Later playlists or
sync YouTube watch history.

> [!IMPORTANT]
> **Personal YouTube is in closed alpha.** This branch still uses version
> `2.0.11-alpha.1`. Use controlled test accounts and content. The current
> [regression run](verification/Regression/REPORT.md) used Emby Server
> **4.10.1.0** components on Windows. Complete isolation across all Emby
> routes and clients has not been verified.

[Installation](#installation) · [Personal YouTube](#personal-youtube) ·
[Home and playback](#home-and-playback) · [Quota](#quota) ·
[Development](#development)

## Installation

### Install the plugin

1. Get `Emby.YouTubePlugin.dll` from the build you want to run. To use the
   exact code on this branch, [build it from source](#development). Earlier
   builds can share the same version number.
2. Stop Emby Server, copy the DLL into the `plugins` folder in Emby's program
   data directory, then start the server.
3. Open **Server settings → YouTube** in Emby Web. If you still see the
   previous settings page after an upgrade, refresh the browser cache.

> [!WARNING]
> Some earlier alpha builds created local media libraries. Keep their access
> controls in place until you have removed those libraries and verified cleanup.
> See the [earlier alpha reports](verification/FollowUp/K/INDEX.md) before
> upgrading an installation that used local personal libraries.

### Set up shared content

1. Open **Setup Guide** in the plugin settings. Enable the
   [YouTube Data API v3](https://console.cloud.google.com/apis/library/youtube.googleapis.com)
   in Google Cloud and [create an API key](https://console.cloud.google.com/apis/credentials).
   Follow the guide to restrict the key.
2. Enter the server key and choose **Save key**.
3. Under **Shared Content**, enter a channel, playlist or search and select
   **Add**. You can paste multiple entries separated by commas, semicolons or
   line breaks.
4. Wait for **Saved**, then open **YouTube** in Emby.

![Shared Content with two channels, a saved search and a playlist that refreshes automatically](docs/screenshots/shared-content.png)

*The screenshots show this branch's settings pages rendered locally with
Emby Web 4.10.1.0 components and sample data.*

| What to add | Accepted input |
| --- | --- |
| Channel | A handle such as `@NASA`, a channel ID starting with `UC`, or a channel link |
| Playlist | A public playlist link or an ID starting with `PL`, `UU` or `OL` |
| Saved search | Plain text such as `space telescope` |

Use **Appearance** to select a region, show Trending and Categories, choose
the channel sort order and display like or comment counts. **Advanced Settings**
controls the number of videos per channel, playlist or search. The default
is 50 and the range is 1–150. The channel limit also applies to personal channels.

<details>
<summary>View the built-in Setup Guide</summary>

![Five steps to enable the YouTube API, create and restrict a key, save it in Emby and try a channel](docs/screenshots/setup-guide.png)

</details>

## Personal YouTube

An administrator can turn on **Personal YouTube → Enable Personal YouTube**
in the plugin settings. Restart Emby and use **Check running server** to
confirm the new setting is active.

Each viewer can then open **YouTube** from their Emby user menu. The personal
settings page uses Norwegian labels.

1. Under **Finn en kanal**, search by channel name or `@handle`, or paste a
   channel link. Select **Søk**.
2. Choose **Legg til** for each channel you want. **Mine kanaler** lists your
   selections. You can save up to 100 channels.
3. Optionally select **Skjul Shorts** to hide Shorts in both shared and personal
   channels for your account. You can save this preference without adding a
   channel or a personal API key.
4. Select **Lagre**. Your channels appear in the YouTube view as their listings
   finish loading.

<details>
<summary>View a channel search and the viewer's saved channels</summary>

![Personal YouTube showing a viewer's quota, Hide Shorts, a search for Nordlys and two saved channels](docs/screenshots/personal-channels.png)

</details>

Personal channels use the server key unless you save a personal key. See
[quota sharing](#quota) for how this affects your allowance. Personal videos
are excluded from global search, offline Sync and native Emby watch history.

### Refresh and storage

| Action | What happens |
| --- | --- |
| **Lagre** | Reuses compatible listings and fetches new or missing channels. |
| **Skjul Shorts** | Filters cached videos. The listing can be shorter until the next refresh. |
| **Flere valg → Oppdater alle kanaler** | Fetches every saved channel immediately and uses API quota. |
| Emby channel scan | Triggers a background refresh at most once every 30 minutes. |
| Server restart | Reuses compatible, encrypted channel listings for up to seven days from the last successful fetch. |
| Remove a channel | Clears that channel's cached listing, played marks and playback dates. |
| **Flere valg → Slett samlingen** | Deletes your personal collection and its saved state. |

The server stores encrypted metadata separately for each user and channel.
A failed background refresh leaves the current listing available. Changing
the API key preserves compatible listings. When Shorts filtering is on,
the plugin checks short clips with YouTube and skips clips it cannot classify.

## Home and playback

### Home screen

On Emby 4.10+, open **Server settings → YouTube → Appearance**.

- Enable **Show Latest YouTube on Home** for one row of recent uploads from
  shared channels and the viewer's personal channels. The row sorts by
  publication date and defaults to **Unplayed**. Mark a video unplayed to
  make it eligible again.
- Leave **Show a separate folder and Home row for each shared channel** off
  to keep one YouTube tile in **My Media**. Enable it to give each shared
  channel its own folder and Home row.
- Turn both options off to restore the previous **Latest Media** settings.

<details>
<summary>View the settings for a single Latest YouTube row</summary>

![Appearance with Show Latest YouTube on Home enabled and individual channel rows disabled](docs/screenshots/appearance.png)

</details>

### Watched status

**Shared channels.** A channel and its Videos, Shorts or Live folders count
as watched for a viewer when the current listing contains at least one
accessible video and that viewer has watched all of them. A new unwatched
video brings the folder back into the unwatched view. Incomplete scans defer
updates. Empty folders remain unwatched.

The plugin updates only the folder's played flag, preserving favorites, ratings
and playback position. It does not propagate a folder-only change to the
videos inside it. Playlists, searches, Trending and Categories are excluded.
See the [folder verification notes](docs/folder-watch-state-verification.md).

**Personal channels.** Use **Mark played** or **Mark unplayed** on a video or
channel. A channel action covers the current listing across all pages, up to
the configured limit. A new unwatched upload makes the channel unwatched
again. Marks survive refreshes and restarts. The profile also keeps the latest
reported playback start for up to 500 videos per channel, separately from
manual marks.

### Video details in Emby Web

Open a video to see its description, uploader, publication date and available
channel and engagement information. **More from this channel** shows up to
16 other accessible videos, newest first. Videos opened from a mixed feed
need a matching saved channel for this row.

Opening the page uses existing catalog data and makes no extra YouTube Data
API calls. Some shared details may take a channel refresh to reappear after
a restart. Shared artwork can load from YouTube's image servers. Personal
artwork uses Emby's authenticated image route.

Native TV apps use their own layouts. Resume, player cleanup and the request
to start with captions off depend on the client. If the expected Emby Web
item module is unavailable, the plugin leaves it unchanged.

## Refresh schedule

- **Shared channels.** Set Emby's **Refresh Internet Channels** scheduled
  task to run hourly if you want hourly checks. The plugin caches upload
  lists for 55 minutes and leaves the Emby schedule unchanged.
- **Playlists.** Ordinary playlists have a six-hour cache. To check a playlist
  more frequently, select **Automatically check for new videos**. The poll
  interval defaults to three minutes and can be set to 1–60 minutes.
- **Personal channels.** See [refresh and storage](#refresh-and-storage)
  for background scans, manual refreshes and restart behavior.

## Quota

Open **Server quota distribution** to see estimated API units and searches
for the day. The plugin records outbound attempts, including retries. Cache
hits do not consume quota. Google Cloud shows project-wide usage, which can
include other applications.

To reduce search usage, add channels by handle, ID or link and keep **Newest
first** as the channel sort order. Saved text searches and other channel sort
orders use the search allowance.

| Setting | Effect |
| --- | --- |
| **Automatic** reserve | Reserves the highest daily shared usage from the previous seven Pacific calendar days plus 20%, capped at the daily limit. A required bucket without history starts at 20%. |
| **Manual** reserve | Lets the administrator specify separate amounts for API units and searches. |
| **Equal** distribution | Divides the remaining quota equally among eligible accounts using the server key. |
| **Weighted** distribution | A weight of 2 receives twice the share of 1. A weight of 0 blocks further personal use of the server key. |

<details>
<summary>View an example with three accounts and a weighted quota</summary>

![Server quota distribution with an automatic reserve and three accounts weighted 2, 1 and 1](docs/screenshots/server-quota.png)

</details>

A saved personal key takes priority. If YouTube rejects it, the plugin does
not retry with the server key. Removing a personal key restores eligibility
for a server share at the next daily reset. If neither key is available,
your channels stay saved until a key is configured and a refresh runs.
For an independent quota, use a key from a separate Google Cloud project.

<details>
<summary>How the server calculates each viewer's allowance</summary>

Shared channels, playlists, saved searches, Trending and Categories use the
server key. The server can use the full budget while nobody shares it.
With no shared content, automatic reserves start at zero.

Enabled accounts with personal channels using the server key share the
remaining allowance. A first lookup also includes the caller for that day,
even before they save a channel. Weights range from 0 to 100 and default
to 1. Whole units go to the largest fractional remainders, with account IDs
breaking ties. Accounts cannot borrow another viewer's unused share.

Changing membership or settings recalculates limits while retaining usage
already charged that day. Deleting and recreating a profile does not bypass
the reset. Personal settings show only the viewer's usage. The plugin stores
counts in `youtube-quota.json` under Emby's data directory and resets them
at midnight Pacific time.

</details>

## Development

Build from the repository root with the .NET 8 SDK and the .NET 6 targeting
pack. The solution builds the event adapter and embeds it in the plugin.

```sh
dotnet build Emby-Youtube-Plugin.sln -c Release
```

The installable file is `bin/Release/net6.0/Emby.YouTubePlugin.dll`.
Run the standard regression suite from PowerShell with the following command.

```powershell
./verification/Run-Regression.ps1
```

The [regression report](verification/Regression/REPORT.md) covers the original
refactor and the [text-only Setup Guide](verification/Regression/REPORT.md#follow-up-for-the-text-only-setup-guide).
All 20 selected steps passed for the guide update. The tests used real Emby
4.10.1.0 assemblies and dashboard modules with simulated sessions and providers.
They did not exercise a running server, live Google account, Linux or physical
TV clients.

- [Architecture and source map](docs/architecture.md)
- [Regression commands and optional Emby checks](verification/README.md)
- [Open issues and verification scope](TODO.md), including large libraries and **Show all** paging

## License

Released under the [MIT License](LICENSE).

## Credits

**[Elias Bruno](https://github.com/eliasbruno124-dev)** created the
[original Emby YouTube Plugin](https://github.com/eliasbruno124-dev/Emby-Youtube-Plugin).
This project began as a fork of [his version 2.0.9.3](https://github.com/eliasbruno124-dev/Emby-Youtube-Plugin/tree/V2.0.9.3).
Thank you, Elias, for building the original plugin and sharing its source code.

[Support Elias Bruno on PayPal](https://paypal.me/eliasbruno123)
