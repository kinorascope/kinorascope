# Kinorascope

**A Windows app for people with a large local film and series library.** It catalogues your folders, rates the picture quality of
every title from 0.0 to 10.0 and finds the weak copies — recordings made off a screen, old tape copies, blocky low-bitrate files — so you know what to replace. It
checks files for damage, finds duplicates and missing episodes or sequels, and re-encodes films to H.265 or AV1 at a quality it
measures. **Your libraries are only read.**

**Website and user guide: [kinorascope.com](https://kinorascope.com)**

## What it does

- **Catalogue** — scans film and series folders (Plex-style names, films in several parts, extras folders skipped); *Sync libraries*
  finds new, changed, replaced and missing files; filters, search and CSV / HTML exports.
- **Picture quality score** — the file's technical facts, picture metrics on sampled frames (HDR tonemapped) and, optionally, an AI
  verdict on the frames by Claude. Works without Claude.
- **Unattended analysis** — jobs that run in the background, survive closing the app and never go over your API spending limits or
  your Claude plan's usage limits.
- **Review** — go through the suspects with the keyboard and record your decision.
- **File health** — unfinished downloads, cut-off files, broken indexes, damaged pictures, missing sound, a length that does not
  match the film; remux to MKV or fix a wrong extension (the only change inside a library, confirmed by you).
- **Duplicates** — the same film or episode twice, with the copy worth keeping.
- **Series completeness and film series** — missing episodes from TVmaze (no key needed) or, in the Full edition, TMDB with your own
  API key; missing sequels from TMDB (the Full edition); film ids from Plex if you use it and turn it on.
- **Re-encoding** — x265 or SVT-AV1; *Analyse & suggest* finds the setting that reaches the quality you ask for; resumable encodes in
  parts; every frame verified against the original; a compare window. GoPro clips get their own settings.
- **Bitrate & sound** — the bitrate and the loudness of a file over time, zoomable down to single frames.
- **Dashboard, storage over time, light and dark theme, tray icon.**

## Requirements

- Windows 10 (version 2004) or Windows 11, 64-bit.
- FFmpeg and FFprobe — downloadable from Settings → *Media tools*; MKVToolNix for re-encoding (downloadable there too).
- Optional: an Anthropic API key (the AI assessment; Anthropic charges your API account); Plex Media Server (film ids). In the Full
  edition also the Claude Code command-line tool signed in with a Claude plan (the AI assessment) and a TMDB API key (series and film
  series).

## Install

- **Microsoft Store** — [Kinorascope in the Microsoft Store](https://apps.microsoft.com/detail/9N91VZ0GXMH9). Kinorascope is
  installed and updated through the Store; there is no separate download.
- How to start: [Getting started](https://kinorascope.com/guide/getting-started/).

At the first start you choose a data folder; the catalogue, frames, logs and settings live there. **Uninstalling keeps the data
folder** (catalogue, frames, logs, downloaded tools) — remove it yourself when you no longer need it; Settings → *Media tools* →
*Remove downloaded tools…* frees the tools first.

## Editions

The source holds two editions of the app, chosen when it is built:

- **Store edition** — the app in the Microsoft Store, and what a plain build of this source makes. It has **no TMDB and no Claude
  Code**: their parts are not built into it at all — not merely turned off. Its online services are TVmaze (missing episodes, the
  length of episodes), Wikidata (the length of films, by the ids Plex Media Server gives) and Claude through **your own Anthropic API
  key** (charged to your API account, never above the daily and monthly limits you set).
- **Full edition** (`-p:KinorascopeEdition=Full`) — adds TMDB and the use of your own Claude Code and Claude plan. The developer never
  publishes it as a program; it exists for builds made for one's own personal use.

You may build the source and run what you build for your own private, non-commercial use only ([LICENSE](LICENSE) §1 b and §3): a
program you build is for you alone — it may not be given to anyone else, distributed or used commercially, and changing the source still
needs the copyright holder's permission. A Full build uses TMDB with your own API key under
[TMDB's terms](https://www.themoviedb.org/api-terms-of-use), and Claude through your own, unmodified Claude Code and your own plan under
Anthropic's terms. Donations support the project and its
Store edition, which uses neither.

## Privacy

No account, no advertising, no telemetry; nothing is sent to the developer. Frames go to Anthropic only when you use the AI
assessment, through your own API key (or, in the Full edition, your own Claude Code); show titles, years and ids go to TVmaze for the
series check, film ids to Wikidata for the films' running times, and — in the Full edition — titles and years to TMDB. Every online
service can be turned off in Settings → Online services. See
[PRIVACY.md](PRIVACY.md).

## Feedback and support

Bug reports and ideas: [Issues](../../issues) — see [CONTRIBUTING.md](CONTRIBUTING.md). Questions: support@kinorascope.com or the
[support page](https://kinorascope.com/support/). Security problems: [SECURITY.md](SECURITY.md).

## Support the project

Kinorascope is free, with no ads. If it helps you, a donation keeps it going: [Ko-fi](https://ko-fi.com/kinorascope).

## Licence

Kinorascope is free to use under the [End-User License Agreement](EULA.md). The source code is published to be read and to be built for
your own private use; it is **not open source** — see [LICENSE](LICENSE). Components by others: [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md). How it is built:
[ARCHITECTURE.md](ARCHITECTURE.md).

## Notices

Show and episode data from [TVmaze](https://www.tvmaze.com), licensed under CC BY-SA 4.0. Film data from
[Wikidata](https://www.wikidata.org), available under CC0. This product uses TMDB and the TMDB APIs but is not endorsed, certified, or
otherwise approved by TMDB.

The AI verdict uses your own Anthropic API key or, in the Full edition, your own Claude Code installation and your own Claude plan;
Anthropic's terms apply to that use. Kinorascope is not
affiliated with or endorsed by Anthropic. Claude is a trademark of Anthropic.

Kinorascope is an independent program, not affiliated with, sponsored or endorsed by any company named here. Plex and Plex Media Server
are trademarks of Plex and used under a license. GoPro and HERO are trademarks or registered trademarks of GoPro, Inc. Dolby and Dolby
Vision are trademarks of Dolby Laboratories Licensing Corporation. HDR10+ is a trademark of HDR10+ Technologies, LLC. IMDb is a
trademark of IMDb.com, Inc. x265 is a registered trademark of MulticoreWare, Inc. FFmpeg is a trademark of Fabrice Bellard. Blu-ray is
a trademark of the Blu-ray Disc Association. Microsoft, Microsoft Store and Windows are trademarks of the Microsoft group of companies.
These names only describe the files, formats and services Kinorascope works with.

Video formats such as H.265 (HEVC) may be covered by patents in some countries. Kinorascope includes no encoder and grants no patent
licence; the tools you download come with their own terms.

Copyright (c) 2026 Ivan Stanojkovski. All rights reserved.
