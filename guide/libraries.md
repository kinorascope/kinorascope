# Libraries

A [library](glossary.md#library) is a folder of films or of series that Kinorascope catalogues. On this page you add libraries,
scan them, bring the catalogue up to date with **Sync libraries**, set how each library is analysed and scored, and follow how
much space your libraries take over time. The folders are only read — Kinorascope never changes anything inside them.

<!-- screenshot: libraries-overview.png | The Libraries page: the Storage over time card at the top, then the demo libraries Movies, Movies HD and Series, each with its kind, its statistics, its AI settings and weights, and the buttons Scan, settings and remove -->

## What you see

- **The header**: **Sync libraries** (while it runs: **Cancel sync**), **Add library** and the round arrow that reloads the page.
- **The sync progress** while a sync runs — the library being read and what it is doing — and afterwards the card
  **Libraries synchronised** with the result.
- **The add form** after **Add library**.
- **Storage over time** — a chart and tables of the libraries' size and the drives' free space.
- **A card per library**: its name, folder, kind and scoring profile; a line with its items, missing items, analysed, assessed
  (with an AI verdict) and screen-recording suspects; the AI mode, frames and model; the last scan; the score weights and the
  priority. On the right **Scan** (while it runs: **Cancel scan**), the gear (**Edit**) and the bin (**Remove**).

## Common tasks

### Add a library

1. Click **Add library**.
2. Under **Folder**, type the folder or pick it with **Browse…** — for example `D:\Movies`. When you pick it with
   **Browse…**, an empty **Name** is filled in from the folder name; type or change the name as you like.
3. Choose the **Kind**: **Movies** or **Series**. A series library expects one folder per show (see
   [below](#how-the-scanner-reads-your-folders)).
4. Choose the **Scoring profile**: **SD-oriented** (the AI verdict weighs most — for DivX-era copies) or **HD-oriented**
   (resolution and HDR weigh more).
5. Click **Add**, then **Scan** on the new card (or **Sync libraries**).

The folder must exist, must not overlap a library you already have (one inside the other) and must not contain the data folder.
Kind, folder and profile cannot be changed later — remove the library and add it again.

### Bring the catalogue up to date

Click **Sync libraries** whenever you have added, replaced, moved or deleted files. It reads every enabled library and analyses
what changed — see [Sync libraries in detail](#sync-libraries-in-detail).

**Scan** on one card reads only that library. It updates the catalogue the same way, but it does not queue anything for
analysis and runs none of the follow-up checks; a message in the corner reports what it found ("… items (… new, … changed, …
missing), … probed, … probe errors, … extras skipped").

### Change how a library is analysed

Click the gear, change the settings (see [Library settings](#library-settings)) and click **Save library settings**. Closing the
editor with the gear again discards unsaved changes.

### Remove a library

Click the bin and confirm. The library's catalogue entries and its cached frames are deleted from the data folder; the media files
are not touched.

## Library settings

| Setting | What it does |
|---|---|
| **Name** | The name shown everywhere in the app. |
| **Enabled** | A disabled library is left out of **Sync libraries** and is not offered as the scope of a new analysis job. |
| **AI mode** | Which titles get an AI verdict: **All items**, **Suspects only** (a technical score below 7.0, warning signs in the measurements or a picture that looks like a screen recording) or **Off**. Needs Claude. |
| **Frames per item** | How many frames an analysis captures per title, 1 to 5. |
| **Model** | The Claude model for this library's verdicts: **Default (…)** — the default model of [Settings → Claude & quota](settings.md#claude--quota), named in brackets — or *sonnet*, *opus* or *haiku* for this library alone. Needs Claude. |
| **Priority** | **High**, **Normal** or **Low** — the order in which an analysis job takes the libraries, and the order of a sync. |
| **Series sampling** | Series libraries only: **Every episode**, **1 episode per season** or **1 episode per encode group per season** (episodes of a season with the same resolution, codec and a similar bitrate — usually one release). |
| **Score weights** | How the final score is put together: **AI**, **Technical** and **Metrics** for titles with an AI verdict, and **Technical** and **Metrics** for titles *without AI verdict*. Each group must add up to 1.0; you can type `0.7` or `0,7`. |

The default weights are AI 0.70 · technical 0.20 · metrics 0.10 for an SD-oriented library and 0.50 · 0.40 · 0.10 for an
HD-oriented one; without an AI verdict both use technical 0.85 · metrics 0.15. *Technical* is the score from the file's facts
(resolution, codec, bitrate), *Metrics* the score from the measured frames — see [Analysis](analysis.md#what-an-analysis-does).

**Rescore now** recomputes the final scores of this library from what is already stored — no file is read, no AI call is made.
When you save changed weights, Kinorascope offers to do it at once.

<!-- screenshot: libraries-edit.png | The card of the demo library "Movies" with its settings editor open: Name, Enabled on, AI mode All items, 5 frames per item, Model Default (sonnet), Priority High and the score weights 0.7 / 0.2 / 0.1 -->

## Sync libraries in detail

A sync reads every enabled library, one after another (by priority, then by name), and compares what is on disk with the
catalogue. A file counts as changed when its size or its last-modified time differs.

| What it finds | What happens |
|---|---|
| **New** titles | Added to the catalogue and queued for analysis. |
| **Changed** titles — a file of a title has another size or date, or files were added to or removed from it | The earlier analysis is set aside and the title is analysed anew. A decision you made for the old file (for example *To replace*) is cleared — the new file starts without one; the result says how many. |
| **Replaced** films and episodes — a changed title whose size changed, or a title that is gone with exactly one new title of the same name and year (or the same episode) in its place | Also recorded in **Storage over time**, with the size and codec before and after. Only a change of size counts as a replacement. |
| **Moved** titles — a film moved or renamed to another folder | Seen as gone in the old place and new in the new one: the new entry is analysed anew, the old one is hidden as missing. |
| **Missing** titles — files no longer on disk | **Hidden, never deleted.** They come back by themselves if the files return to the same place. Remove them from the catalogue only with **Remove missing items (N)…**. |
| Titles in folders that **could not be read** (for example a permission problem) | Left exactly as they were — an unreadable folder proves nothing. |
| Films that were **never analysed** | Queued for analysis as well. |

If a library loses more than 20 % of its titles at once (at least ten), the result warns you: more likely a drive that is not
connected than deleted films. A library whose folder is not available at all is reported as not synchronised and left unchanged.

**After a sync:**

- The new, changed and never-analysed titles are queued for analysis — in a new job named "Library changes — *date time*" that
  starts at once, or in the job that is already open (a paused job stays paused; the result tells you to resume it on the
  [Analysis](analysis.md) page). With Claude connected the job includes the AI verdict.
- Then the checks run in the background, one after the other, each on its own page: in the Full edition
  [Film series](film-series.md) (**Check films**), then [Completeness](completeness.md) (**Check series**) — both check what is
  due, which includes the new films and shows — and last [Health](health.md), which checks the new and replaced titles. The sync
  result names the pages, for example *The 3 new and replaced titles are checked now in the background — Completeness, then
  Health (each page shows its progress).* in the Store edition (in the Full edition *— Film series, Completeness, then Health*).
  An online check is skipped quietly while none of the services it needs is on — the film series check needs TMDB (with your
  key); the completeness check TVmaze or TMDB.
- Their [bitrate graphs](bitrate.md) are measured too, if **Measure the new and replaced films and episodes after Sync libraries**
  is on ([Settings → Storage](settings.md#storage), on by default).

A running analysis job pauses during the sync and continues afterwards. **Cancel sync** stops it; the libraries read so far are up
to date. A sync cannot start while a single-library scan runs, or while another Kinorascope process runs analysis jobs.

<!-- screenshot: libraries-sync-result.png | The Libraries synchronised card after a sync of the demo libraries in the Store edition: 2 new · 1 replaced or changed · 1 no longer on disk, one line per library, Queued for analysis: 3 with the job Library changes, the replaced film, Hidden because their files are no longer on disk: 1. Nothing was deleted., The 3 new and replaced titles are checked now in the background — Completeness, then Health, and the button Remove missing items (1)… -->

## Remove missing items

Titles whose files are gone stay in the catalogue, hidden, so that nothing disappears because a drive was not connected. When you
really deleted them, take them out:

1. Click **Remove missing items (N)…** on the sync result (the same action is in [Settings → Storage](settings.md#storage) as
   **Remove missing items**).
2. The dialog **Remove missing items** lists every entry that will be removed: its title, library, last score (or *not analysed*),
   when it was last seen, your decision if you made one, and its folder. An entry whose title is still in the catalogue elsewhere
   says so in green ("In the catalogue now: …") — typical for a film you moved or replaced.
3. Check the list. If a library lost many titles at once, the dialog warns you to check its drive first.
4. Click **Remove** — or **Cancel** to keep everything.

Only the entries in the list are removed, together with their analyses, frames and bitrate graphs in the data folder. A title that
goes missing while the dialog is open is not included. This cannot be undone; the media folders are never touched.

<!-- screenshot: libraries-remove-missing.png | The Remove missing items dialog with one demo entry, The Harbour Clock (2014): Movies · last score 3.8 Bad (recorded off a screen) · last seen with its date, its folder below it, and the buttons Remove and Cancel -->

## Storage over time

Every scan and sync records each library's size and the free space of its drive. A scan that finds nothing changed adds no record;
the line then simply continues to the last scan.

The list at the top right switches the chart:

| View | Shows |
|---|---|
| **Change since the first record** (default) | How many GB each library grew or shrank since its first record. |
| **Free space on the drives** | The free space of each drive that holds a library, in TB. |
| **Library size** | Each library's size in TB. |

Hover over the chart to read every line at that moment. The summary above the chart shows how much replacing films has saved
("Saved by replacing films: … GB — … film(s), … from Kinorascope encodes · since …").

Two tables below it:

- **Replaced films (N)** — **Date**, **Film**, **Library**, **Before** and **After** (size and codec), **Saved** and **From**:
  *Kinorascope encode* when the new file is one of your finished [encodes](encode.md) with exactly that size, otherwise
  *other source*. Hover over a row to see the old and new files.
- **Records (N)** — **Date**, **Library**, **Items**, **Files**, **Size**, **Change** (from the library's previous record; *first
  record* for the first) and **Drive** (its free and total space). A library's starting record is marked *baseline*; it has no
  drive numbers.

To replace a film, put the new file into the library yourself — Kinorascope never writes there — and run **Sync libraries**.

<!-- screenshot: libraries-storage-over-time.png | The Storage over time card in the view "Change since the first record": one line per library, the crosshair tooltip on the record of 24.08.2026 with each library's change, items and files, and the closed tables Replaced films (9) and Records (57) -->

## How the scanner reads your folders

Kinorascope follows the folder conventions that Plex and similar media servers use. The folder name is the main source of the
title; the file name is used when the folder name has no year.

**Films**

| On disk | Read as |
|---|---|
| `D:\Movies\Sintel (2010)\Sintel.mkv` | One film, *Sintel* (2010). The folder is the film. |
| `D:\Movies\Big Buck Bunny (2008)\Big Buck Bunny CD1.avi` and `… CD2.avi` | One film in two parts. Part endings understood: `CD`, `Disc`, `Disk`, `DVD`, `Part` and `Pt` with a number (`CD1`, `CD 2`, `Part 1`, `Disc2` …). |
| `…\Tears of Steel (2012)\Tears of Steel.avi` and `Tears of Steel.mkv` | Two versions of one film (same name, other extension) — two catalogue entries. |
| `D:\Movies\Blender Open Movies\Sintel (2010)\…` | A film inside a *collection* folder; the collection name is kept. |
| `D:\Movies\Blender Open Movies\` holding several film files side by side | A flat collection: every file is its own film. |
| Files directly in `D:\Movies\` | One film per file, titled from the file name. |
| `01_Elephants Dream (2006)` | Ordering prefixes such as `01_` are ignored. |
| `Example Film (2020) {edition-Director's Cut}` or `Example Film (2020) Extended` | The edition is kept apart from the title. |

The year is a four-digit year in brackets, `(2010)`; a range such as `(2018-2021)` is understood too.

**Series** (libraries of the kind *Series*)

| On disk | Read as |
|---|---|
| `E:\Series\Example Show (2019)\Season 01\Example Show S01E01 - Pilot.mkv` | Show *Example Show* (2019), season 1, episode 1, titled *Pilot*. |
| `S01E01-E02` | One file holding episodes 1 and 2. |
| `1x02` | Season 1, episode 2. |
| `Season 01`, `Series 2` | Season folders (the same word in a few other languages is understood too). |
| `Specials` | Season 0 — specials, which are not compared on the Completeness page. |

The first folder below the library is the show. The season and episode numbers in the file name win over the season folder.

**Skipped**

- Extras folders, with everything below them: `Featurettes`, `Featurette`, `Bonus`, `Extras`, `Behind The Scenes`,
  `Deleted Scenes`, `Interviews`, `Scenes`, `Shorts`, `Trailers`, `Other`, `Sample` and `Samples` — and folders whose name *ends*
  in a space plus `Extras`, `Featurettes`, `Featurette`, `Bonus`, `Bonus Features`, `Special Features`, `Behind The Scenes`,
  `Deleted Scenes` or `Interviews` (such as `Season 01 Extras`). Only whole names and endings count: a show folder such as
  `Bonus Example (2021)` is still read.
- Extras named by a suffix next to the film: `-trailer`, `-featurette`, `-behindthescenes`, `-deleted`, `-interview`, `-scene`,
  `-short` and `-other` (for example `Sintel (2010)-trailer.mkv`).
- Sample files: `sample.avi`, `Sintel-sample.mkv`, `Sintel.sample.mkv`, `Sintel sample.mkv`.

**Also picked up**: subtitles beside the video (`.srt`, `.sub`, `.idx`, `.ass`, `.ssa`, `.smi`, `.vtt`, with a language code such
as `Sintel (2010).en.srt`) and a poster (`poster`, `folder` or `cover`, or an image named like the film).

Video files are recognised by their extension: `.avi`, `.mkv`, `.mp4`, `.m4v`, `.mpg`, `.mpeg`, `.wmv`, `.flv`, `.mov`, `.divx`,
`.ts`, `.m2ts`, `.vob` and `.webm`.

## Dialogs

- **Remove library?** — after the bin: the library's catalogue entries and cached frames are deleted; the media files are not
  touched. **Remove** or **Cancel**.
- **Apply the new weights?** — after saving changed weights: **Rescore** recomputes the scores now (seconds, no AI calls);
  **Later** leaves them until you click **Rescore now**.
- **Remove missing items** — the confirmation list described [above](#remove-missing-items).

## Good to know

- **Nothing is deleted by a scan or a sync.** The only way an entry leaves the catalogue is the confirmed list of
  **Remove missing items**, or removing a whole library.
- The catalogue does not watch the folders: changes you make in Explorer show up at the next sync.
- A library's AI settings are greyed out while Claude is not connected.
- The data folder must never be inside a library, and libraries may not overlap — Kinorascope refuses such a folder when you add
  it.
