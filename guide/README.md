# Kinorascope user guide

Kinorascope catalogues your film and series folders, rates the picture quality of every title from 0.0 to 10.0 and helps you find
the copies worth replacing. It checks files for damage, finds duplicates and missing episodes or sequels, shows how the bitrate and
the loudness of a file change over time, and re-encodes films to H.265 or AV1 at a quality it measures.

**Your libraries are only read.** Kinorascope never changes, moves, renames or deletes a file in a library. Everything it creates
goes to its own data folder, and re-encoded files go to an encode folder you choose. The one exception is a wrong file extension,
which the Health page can correct — only after you confirm each file.

## Start here

- [Getting started](getting-started.md) — install, the first start, your first library, the helper tools, a tour of the window,
  uninstalling.
- [Glossary](glossary.md) — bitrate, CRF, VMAF, HDR and the other terms in a few words.
- [Troubleshooting](troubleshooting.md) — logs, common problems, reporting a bug.

## The pages

| Page | What it is for |
|---|---|
| [Dashboard](dashboard.md) | Your collection at a glance, with cards you arrange yourself. |
| [Catalog](catalog.md) | Every film and episode with its score, filters, search and exports. |
| [Film page](film-page.md) | One title in detail: frames, score, technical facts, health, bitrate, encodes. |
| [Review](review.md) | Go through the suspect copies with the keyboard and record your decision. |
| [Analysis](analysis.md) | Analyse many titles unattended, in the background. |
| [Libraries](libraries.md) | Add libraries, scan them, sync changes, storage over time. |
| [Completeness](completeness.md) | Missing episodes of your series. |
| [Duplicates](duplicates.md) | The same film or episode twice, and which copy to keep. |
| [Film series](film-series.md) | Missing parts of film series. |
| [Health](health.md) | Damaged, unfinished or mislabelled files. |
| [Bitrate](bitrate.md) | Bitrate and loudness of a file over time. |
| [Encode](encode.md) | Re-encode films to H.265 or AV1 into the encode folder. |
| [Claude usage](claude-usage.md) | How much of your Claude plan the AI assessment uses. |
| [Settings](settings.md) | Every option, the helper tools and storage. |
| [About](about.md) | Version, credits and notices. |

The Encode area has its own pages: [Encode settings](encode-settings.md), [Analyse & suggest](analyse-and-suggest.md),
[Compare window](compare-window.md), [Encode details](encode-details.md) and [GoPro clips](gopro-clips.md).

## Optional services

Kinorascope works on its own. Three services add features when you choose to use them, each with your own account or key:

- **Claude** — an AI verdict on sampled frames (source type such as screen recording or Blu-ray, visible defects). It uses your own Claude Code
  installation and your Claude plan's usage limits. Without it, titles are rated by Kinorascope's own measurements.
- **TMDB** — episode lists for [Completeness](completeness.md) and film collections for [Film series](film-series.md), with your own
  TMDB API key.
- **Plex Media Server** — if you use it, Kinorascope can read which film each of your files is, to match film series more reliably.
  The Plex database is only read.

This product uses TMDB and the TMDB APIs but is not endorsed, certified, or otherwise approved by TMDB.
