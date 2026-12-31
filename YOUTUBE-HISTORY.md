# Experimental YouTube history sync

This branch adds an opt-in account mode to **Personal YouTube**. The server
API key remains the default. A personal API key overrides that key for one
profile. Both key modes keep playback local. A linked account uses OAuth for
personal catalog requests and for the experimental history integration.

## Server setup

Open **Dashboard → Plugins → YouTube → Server settings**. Enable Personal
YouTube and restart Emby if the worker is stopped. Use a secure connection
when entering credentials. History sync starts automatically for linked
Google accounts, including accounts using a personal OAuth client when
shared sign-in is off. API keys alone keep watch status local.

To offer shared sign-in, open **Server OAuth & watch history** and enable
**Allow sign-in with the server’s OAuth client**. Enter the client ID and
secret for a TV and limited-input device client and choose **Save and apply**.
The server stores the credentials encrypted. Leave the secret blank to keep
the saved value for the same ID. Changing the ID requires users to reconnect.

Disabling shared sign-in keeps the saved credentials. Removing the credentials
also turns off shared sign-in. In either case, shared users stop syncing history
and use the server API key for their catalog if available. Personal OAuth
clients keep syncing. Removing server credentials does not revoke Google consent.

For automated deployments, valid environment settings take precedence.

| Variable | Value supplied by the operator |
| --- | --- |
| `EMBY_YOUTUBE_OAUTH_ENABLED` | Set to `false` to disable shared sign-in |
| `EMBY_YOUTUBE_OAUTH_CLIENT_ID` | Google OAuth client ID for TVs and limited-input devices |
| `EMBY_YOUTUBE_OAUTH_CLIENT_SECRET` | Secret for that client, supplied through the server's secret manager |

Enable YouTube Data API v3 for the OAuth project. Device authorization requests
the YouTube scope (`https://www.googleapis.com/auth/youtube`). User consent and
authorization for the player interface are separate requirements. Creating an
OAuth client alone does not grant access to the undocumented player interface.
Use only a client identity and interfaces you are authorized to use. The
plugin uses your OAuth credentials and the user's own authorization.

The plugin uses the built-in `TVHTML5` client for the [TV history profile](https://github.com/anxdpanic/plugin.video.youtube/blob/8a1e55c86c0528e1cf251f9b41cf1986acea77d8/plugin.video.youtube/resources/lib/youtube/innertube.py#L44-L51).
It uses Samsung UKS9800 / Tizen 2.4.0 compatibility metadata and the
bundled version `5.20260901`. Legacy player settings are ignored. If the player explicitly requests a page reload and
returns no tracking addresses, the plugin checks the public TV page and
the corresponding player script for the [TV timestamp](https://github.com/anxdpanic/plugin.video.youtube/blob/8a1e55c86c0528e1cf251f9b41cf1986acea77d8/plugin.video.youtube/resources/lib/youtube/sts.py#L3-L10).
These two requests carry no cookies, OAuth credentials or video identifiers.
The plugin reads text only and caches the numeric timestamp in memory
for up to 24 hours. It retries the metadata lookup at most once with
version `5.20260707` and the timestamp when available. The retry never
sends a playback event.

The TV history page uses a separate TVHTML5 browse profile. If YouTube
rejects this read with HTTP 400 and `INVALID_ARGUMENT`, the plugin tries
one simpler TV browse request within the same three-second deadline.
Authorization failures and missing history entries do not trigger retries.
The lookup log distinguishes a missing video (`NoMatch`) from a matching
entry without usable progress (`NoPosition`). Neither result erases local
progress or reports playback.

## User controls

1. Open **YouTube** in your Emby user menu. If a personal key is saved, remove
   it and save first. Save any pending channel edits.
2. Choose **Egen OAuth-klient** and enter your credentials, or use
   **Serverens OAuth-klient** if available. Sign in, open the link, and enter
   the short code. Emby checks approval in the background. Reopen settings
   in the same session to see the current code or the result. Logging out,
   cancelling, or restarting Emby ends a pending attempt.
3. Play a video from your personal channels or a shared YouTube channel.
   Open the video details again to request the current YouTube position.
   Reload the settings page to see the last report status.
4. Select **Synkroniser nå** to request a deeper history
   refresh. It shares any active channel refresh and follows the available
   pages up to the safety limits below.
5. Select **Koble fra YouTube** to remove local credentials and personal resume
   positions. Local played marks remain. Disconnecting does not erase YouTube
   history or revoke consent in Google account settings. The existing quota
   reset rule may delay access to the server key.

## What sync covers

- The server receives playback events from Emby. Virtual items require the
  play session issued for that user and item. Clients that skip PlaybackInfo,
  omit the play session ID, or handle playback externally without reporting
  progress cannot be tracked reliably. Live streams are excluded.
- After actual progress, the server requests tracking URLs for the video and
  sends playback once, then watchtime for observed intervals at roughly
  15-second intervals and on pause or stop. Seeking skips the gap.
  A 95% stop marks a personal video played
  and increments its local completion count. This count is independent of
  YouTube's public views and does not import historical play counts.
- For an individual personal video, marking it played reports the end
  position. Marking it unplayed requests removal from YouTube watch history.
  Whole-channel marks stay local. If YouTube rejects an edit, the next
  successful lookup can restore the YouTube state in Emby.
- Every linked profile automatically imports available history once its
  channel listings are ready. This includes profiles linked before the
  upgrade. Adding a channel, unhiding Shorts or reconnecting starts a new
  import. YouTube may limit which entries and positions it returns.
- The server saves page, entry and match counts after the final page.
  The YouTube account section shows progress and local video counts.
  A missing position cannot establish that a video has never been watched.
  Each pass pauses after 20 pages or approximately 2,000 positions, with a
  35-second deadline. It resumes automatically after a minute. Continuations
  stay in memory. If a server restart interrupts the initial import, it
  restarts at the newest page and keeps positions already saved.
- Regular sync reads the newest page after five
  minutes of active use or 30 minutes of inactivity. Activity is checked
  every 15 seconds. Session start and channel visits reuse an ongoing
  read and skip data less than a minute old.
- Navigation returns local data immediately. An independent detail lookup
  checks the player response and, if needed, the first history page for
  the same video. The lookup has a three-second timeout.
  An exact start position is preferred. The TV tile's selection command
  identifies the video for the progress overlay in that tile's header.
  A percentage from the thumbnail is approximate. The plugin supplies
  both position ticks and percentage for Emby's Resume button and bar.
  Missing data leaves local state intact. During playback, the local
  session takes priority. Older background requests cannot override a
  newer detail lookup. Compatible clients receive user-specific
  `UserDataChanged` updates for videos and personal channel counts.
  Only video IDs and positions are cached from history in memory per
  profile. Full history responses are discarded.
- Shared videos use the more advanced position in authenticated list and
  detail responses. Native Emby data is unchanged. Personal videos keep up to 2,000
  recent checkpoints per profile. Resume depends on client support.
- The refresh credential is encrypted in the server's personal profile store.
  Access credentials, device codes and tracking URLs stay in memory. The
  device flow needs no exported browser cookies. The adapter restricts tracking
  destinations to HTTPS YouTube playback and watchtime endpoints.
- A successful HTTP response means the request was accepted. On the next
  independent lookup, an exact timestamp within two seconds of the last
  report for the same video yields a separate matching-position status.
  Neither status guarantees public view credit. Changes to the undocumented
  interface, account permissions, disabled history or delayed updates can
  prevent a round trip.

## Verification

Run the synthetic transport checks from the repository root.

```powershell
dotnet run -c Release --project verification/PersonalYouTubeStore/PersonalYouTubeVerification.csproj -- --history
```

These exercise the production C# adapter with an isolated HTTP handler.
They do not establish that YouTube accepts a deployment's credentials or
persists its reports. Real-client validation requires an authorized test
deployment and account. A useful acceptance check is to stop at 05:00 in
Emby, verify the position on another device, continue to 08:00 there, and
reopen the detail page in Emby.

The interval flush behavior follows the [SmartTube tracking change](https://github.com/yuliskov/MediaServiceCore/commit/4e0f0f40370836c3388721b7b781da6d5ece173b).
There is no Kodi or SmartTube runtime dependency.
