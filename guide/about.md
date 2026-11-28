# About

The **About** page, at the foot of the navigation bar, shows which version of Kinorascope you run, where its data folder is, what
the app does, and the data sources and tools it relies on.

<!-- screenshot: about.png | The About page: Kinorascope with its version and data folder, the What it does list, the sentence that your libraries are only read, Data and tools with the TMDB logo and its notice, and the Notices -->

## What you see

The page is one card, from top to bottom:

- **Kinorascope** and the subtitle *Picture-quality analyzer*.
- **The version**, for example *Version 0.1.161*. Give this number when you report a problem.
- **The data folder**, for example *Data folder: D:\KinorascopeData* — where the catalogue, frames, settings and logs are kept (see
  [Settings → General](settings.md#general)).
- **A one-line description**: *Catalogues your film and series libraries and rates the picture quality of every title from 0 to
  10.*
- **What it does** — a short list of the app's main areas:
  - *Catalogue* — reads your film and series folders, keeps them in sync and finds duplicates.
  - *Quality* — a technical analysis and a score from 0 to 10 for every title; optionally an AI verdict on frames (Claude) that spots
    screen recordings, old tape copies and upscaled copies.
  - *Review* — your own decisions on the suspects, reports and CSV exports.
  - *Collections* — the missing films of a film series and the missing episodes of a series (TMDB; film ids from Plex optional).
  - *File health* — damaged, cut-off or mislabelled files; a remux to MKV.
  - *Re-encode* — H.265 or AV1 to a quality target (VMAF): a suggestion, test segments, a side-by-side compare and a check after
    every encode.
  - *Dashboard* — cards of your own choice; the storage of your libraries over time on the Libraries page.
  - Long jobs run in the background, pause and continue; a tray icon shows what runs.
- **The promise about your files**, in bold: *Your libraries are only read — nothing is moved or deleted; a wrong file extension is
  fixed only when you confirm it.* (See [Health](health.md#change-extension-to-x).)
- **Data and tools**: the TMDB logo with the notice *This product uses TMDB and the TMDB APIs but is not endorsed, certified, or
  otherwise approved by TMDB.*, and the tools Kinorascope downloads on your request (FFmpeg with x265, SVT-AV1 and VMAF, MKVToolNix,
  dovi_tool, hdr10plus_tool) with their licences; Claude Code is your own installation.
- **Notices**: that the AI verdict uses your own Claude Code and Claude plan under Anthropic's terms, the trademarks of the companies
  whose formats and services Kinorascope names, a note on video patents, and the copyright.

The page has no buttons and no links; it scrolls when the window is small.

## Licences and notices

The licence of Kinorascope, its end-user licence, its privacy notice and the list of third-party components with their licences
are published with Kinorascope's source code: [LICENSE](../LICENSE), [EULA](../EULA.md), [Privacy](../PRIVACY.md) and
[Third-party notices](../THIRD-PARTY-NOTICES.md).

The helper tools (FFmpeg, MKVToolNix, dovi_tool, hdr10plus_tool) are separate programs with their own licences. Kinorascope uses
them as they are; when you let it download one (see [Settings → Media tools](settings.md#media-tools)), it comes from the tool's
official source. Claude Code is your own installation and is used under your own Claude plan.

## Good to know

- TMDB and Plex are only used when you set them up: TMDB with your own API key, Plex only by reading its database on this PC.
