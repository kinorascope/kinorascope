# Kinorascope — Privacy Policy

_Last updated: 29 November 2026_

Kinorascope is a desktop application. It has no user account, shows no advertising and collects **no telemetry or analytics**. It
sends **nothing to its developer**.

## What stays on your computer

- **The catalogue** (`catalog.db3`, a SQLite database), the captured still frames, exports, logs and temporary files live in the data
  folder you choose at the first start.
- **Your settings** (`settings.json` in the data folder). A TMDB API key you enter is stored encrypted with Windows DPAPI for your
  Windows account.
- **The logs** (`logs` in the data folder) contain file paths and the app's activity. They never leave your computer unless you send
  them yourself, for example with a bug report.
- **Your media libraries are only read.**

## What is sent, and only when you use the feature

| Feature | Sent to | What is sent |
|---|---|---|
| AI picture assessment (optional) | Anthropic (`api.anthropic.com`), with your own Anthropic API key | Up to a few still frames of a film or episode (JPEG), its technical facts (resolution, codec, bitrate …) and — unless you turn it off in Settings — its title and year. Your Anthropic API account and Anthropic's terms and privacy policy apply. *Test key* asks for Anthropic's list of models. |
| AI picture assessment (optional, the Full edition) | Anthropic, through the Claude Code command-line tool you installed and signed in to | The same as above. Your Anthropic account and Anthropic's privacy policy apply. The app also asks the tool whether you are signed in and how much of your usage limit is left. |
| Series completeness and the length of episodes (optional) | TVmaze (`api.tvmaze.com`) — no account or key | Titles and years of your shows, and their IMDb ids when known. TVmaze's privacy policy applies. |
| Running times of films (optional) | Wikidata (`query.wikidata.org`) — no account or key | The TMDB and IMDb ids of your films (from Plex Media Server, or in the Full edition from TMDB's match); no titles. The Wikimedia Foundation's privacy policy applies. |
| Series completeness, film series and running times (optional, the Full edition) | TMDB (`api.themoviedb.org`) | Titles, years and TMDB / IMDb ids of your series and films, with your own API key. TMDB's privacy policy applies. |
| Downloading helper tools (on your click) | GitHub (`api.github.com`, `github.com` and its download hosts) and `mkvtoolnix.download` | An ordinary download request for FFmpeg, MKVToolNix, dovi_tool or hdr10plus_tool. |
| Links you click (TMDB, TVmaze, IMDb pages) | Your web browser | The page address. |

When you turn on *Film ids from Plex* (off by default), the app reads your local Plex Media Server database **read-only**; nothing is
sent.

## Your choices and your data

- **Claude** is used only when a way to it is ready — your Anthropic API key entered in Settings (stored encrypted with Windows DPAPI
  for your Windows account), or, in the Full edition, Claude Code you installed and signed in to — **and you agreed** in the app's question
  *Send frames to Claude?*; before that, without it, or with the AI stage of a job turned off, nothing is sent. The API is never asked
  beyond the daily and monthly limits you set. Settings → *Claude & quota* turns Claude off again at any time (*Turn off Claude*), removes
  the API key and controls whether titles are sent with the frames. Signing out of Claude Code turns it off too.
- **Every online service can be turned off** in Settings → *Online services*: the app then stops calling it; what it found stays in your
  data folder and is used again when you turn it on (TMDB's data still goes when it is six months old).
- **TMDB** (the Full edition) is used only with a key you enter; Settings → *Online services* → *Remove key* deletes the stored key. What TMDB answered (episode
  lists, film series, runtimes) is kept in your data folder for less than six months: after five and a half months it is refreshed
  automatically, or — when that does not succeed before six months — removed (the TMDB ids and your own choices stay).
- **Everything the app stored** is in your data folder. Close the app and delete the folder to remove all of it; uninstalling the app
  does not delete it. Settings → *Storage* removes parts of it (frames, temporary files, graphs) and Settings → *Media tools* →
  *Remove downloaded tools…* the downloaded helper tools, each after showing exactly what goes. The only file outside the data folder,
  a small one that remembers where the data folder is, is removed with the Microsoft Store app.

## Microsoft Store

When you install the app from the Microsoft Store, Microsoft may collect installation and diagnostic data under its own privacy
statement; the developer may see aggregate reports from Microsoft (for example install counts and crash summaries), not data about you.

## The website

The website kinorascope.com sets no cookies and has no analytics, advertising or tracking. It is hosted by Cloudflare, which processes
the technical data of each request (such as your IP address and browser) to deliver the pages and protect the site, under its own
privacy policy. Your choice of light or dark theme is kept only in your own browser. Donations go through the donation platform's own
pages (Ko-fi or GitHub Sponsors) under their privacy policies; the developer sees only what those platforms show to the recipient.
Mail to the support address is forwarded to the developer's inbox and used only to answer you.

## Children

The app is not directed at children.

## Changes

Changes to this policy are published with the app and in its repository, with a new date at the top.

## Contact

Questions about privacy: write to support@kinorascope.com, or open an issue in the project's GitHub repository (github.com/kinorascope/kinorascope).
