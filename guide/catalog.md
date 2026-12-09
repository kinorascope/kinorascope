# Catalog

The Catalog lists every film and episode of your libraries with its format, its scores and your decision. Here you search and filter
the collection, sort it, start analyses for the titles you choose, send films to the encode queue, export the list and open a title on
its own [film page](film-page.md).

## What you see

- At the top: the page title with the number of items in the current filter, and the toolbar.
- Below it: the filter panel — a search box, drop-down filters, two check boxes and preset buttons.
- The table of titles, worst first.
- While a batch of captures or assessments runs, a progress bar at the bottom with **Stop**.

<!-- screenshot: catalog-overview.png | The Catalog of the demo libraries, worst first: invented titles with the red Suspect badge, final scores from 1.2 to 1.7 with the red Unwatchable tier, Screen recording as their source and AI assessed as their state; a few rows carry your verdict (Ignore, To replace, Confirmed OK) -->

### Columns

| Column | What it shows |
|---|---|
| (picture) | A thumbnail of the first captured frame, once frames are captured. |
| **Title** | The title in bold, with a red **Suspect** badge when the title is a suspected screen recording. Under it: the library, and the collection and edition when there is one. |
| **Year** | The year from the folder or file name. |
| **Format** | The [resolution](glossary.md#resolution) and, for HDR, its kind — for example *1080p* or *2160p HDR10*. |
| **Codec** | The video [codec](glossary.md#codec) of the file. |
| **kbps** | The overall [bitrate](glossary.md#bitrate) of the file in kilobits per second. |
| **Parts** | How many files the title has (a film on CD1 and CD2 has two parts). |
| **Tech** | The technical score, from the file's facts. |
| **Metrics** | The metrics score, from measurements on the captured frames. |
| **AI** | The score of the AI verdict, when Claude has assessed the title. |
| **Final** | The final score from 0.0 to 10.0 with its [tier](glossary.md#score-and-tier) as a coloured badge. |
| **Source** | The [source type](glossary.md#source-type) of the AI verdict. |
| **State** | **Not analysed**, **Provisional** (scored without an AI verdict) or **AI assessed**. |
| **Verdict** | Your decision from the [Review](review.md) or the film page: **Confirmed bad**, **Confirmed OK**, **To replace** or **Ignore**. |

How the scores are made is explained on the [film page](film-page.md#how-the-score-is-built).

## Search, filter and sort

**Search** — type into the box *Search title, episode or collection…*. The list follows a moment after you stop typing. It finds
the text anywhere in a title, an episode title or a collection name.

**Filters** — each drop-down starts at **Any** (the library filter at **All**) and narrows the list as soon as you change it:

| Filter | Shows only |
|---|---|
| **Library** | One library. |
| **Tier** | One quality tier, for example **Bad (recorded off a screen)**. |
| **Source** | One source type of the AI verdict. |
| **Resolution** | One resolution class, from below SD to 4K. |
| **HDR** | SDR or one HDR kind (HDR10, HDR10+, Dolby Vision, HLG). |
| **State** | One analysis state (see the **State** column). The filter also offers **Fewer than 5 frames**: titles analysed with fewer than five frames, worth capturing again (in a library set to fewer frames per title, that is every analysed title). |
| **Verdict** | Titles with one of your decisions. |
| **Screen-recording suspects only** | Suspected screen recordings — not the ones you marked **Confirmed OK** or **Ignore**. |
| **Include missing** | Also titles whose files are no longer on disk. After a sync these are hidden, never deleted; see [Libraries](libraries.md). |

**Presets** set several filters at once (they first reset the search and the other filters; the library choice stays):

| Preset | Shows |
|---|---|
| **Not analysed** | Titles that have no analysis yet. |
| **To replace** | Titles you marked **To replace**. |
| **HD below 1080p** | 720p titles. |
| **4K without HDR** | 4K titles in SDR. |
| **Clear filters** | Everything again (all libraries, no search). |

**Sorting** — the list starts with the lowest scores first (a title without a final score is placed by its technical score; titles
with no score at all come last). Click a column header to sort by that column, click again to reverse. You can also drag a column
header to another place. Kinorascope keeps the sort and your place in the list while the app runs: when you come back from a film
page, the film you looked at last is selected again.

## Select titles

Click a row to select it. Hold `Ctrl` and click to add single rows, or hold `Shift` and click to select a range. Most actions work on
the selected rows; **Analyse filter as job…** works on the whole filter.

## Buttons and actions

### Toolbar

| Button | What it does |
|---|---|
| **Analyse filter as job…** | Opens the [Analysis](analysis.md) page with a new job for every title of the current filter, with the series sampling of each library. Nothing runs before you have seen the job's pre-flight check and started it. |
| **Capture frames** | Captures frames of the selected titles now and scores them. Titles that already have frames keep them. |
| **Assess with Claude** | Captures frames where needed and asks Claude for a verdict on the selected titles. Titles that already have an AI verdict are skipped. Greyed out while Claude is not connected. |
| Export (arrow icon) | Writes the rows of the current filter to a CSV file — see [Export](#export). |
| ↻ | Reloads the list. |

**Capture frames** and **Assess with Claude** run one title after another, right here on the page. The bar at the bottom shows how far
they are; **Stop** ends the batch (the titles already done keep their results). When the batch ends, a message sums it up:
processed, captured, assessed and failed. For many titles, an [analysis job](analysis.md) is the better choice: it runs unattended,
survives closing the app and pauses before your spending limits (API key) or your Claude plan's usage limits (Claude Code, the Full
edition).

### Right-click menu

Right-click a row for:

| Item | What it does |
|---|---|
| **Open detail** | Opens the title's [film page](film-page.md). |
| **Analyse selection as job…** | Opens the [Analysis](analysis.md) page with a new job for exactly the selected titles. |
| **Add to encode queue** | Adds the selected titles to the queue on the [Encode](encode.md) page and opens it. With no row selected, it adds every title of the filter. |
| **Capture frames** | As the toolbar button. |
| **Re-roll frames** | Captures new frames at new random positions — useful when the first frames were unlucky (credits, dark scenes). The earlier analyses of the selected titles are deleted with their frames and AI verdicts; when titles with a verdict are selected, it asks first. |
| **Assess with Claude** | As the toolbar button. |
| **Open folder** | Opens the title's folder in Explorer. |
| **Copy path** | Copies the title's folder path to the clipboard. |

Titles whose files are missing are left out of jobs and the encode queue.

## Open a film

Double-click a row, or right-click it and choose **Open detail**. The [film page](film-page.md) opens. There `↑` and `↓` go through
the titles of the list in the order you see them, and `Esc` brings you back to the list.

## Export

The export button (tooltip: *Writes the rows of the current filter to a CSV file in the exports folder.*) writes `catalog.csv` into
a new folder named with the date and time in the `exports` folder of your [data folder](glossary.md#data-folder), and shows it in
Explorer. It contains the rows of the current filter and search with the library, title, year, episode, edition, collection,
format, resolution, HDR, codec, picture size, bitrate, bits per pixel, duration, size, parts, all scores, tier, source type, the
screen-recording suspect flag, the AI's flags, the analysis state, your decision, whether the files are present, and the folder.
The file uses the list format of your Windows region, so a spreadsheet program opens it in columns.

The HTML report of titles to replace is on the [Dashboard](dashboard.md#reports); the labelled set of your decisions is exported
from the [Review](review.md) page.

<!-- screenshot: catalog-context-menu.png | The Catalog with three rows selected (Sintel, Spring, Cosmos Laundromat) and the right-click menu open: Open detail, Analyse selection as job…, Add to encode queue, Capture frames, Re-roll frames, Assess with Claude, Open folder, Copy path -->

## Good to know

- The Catalog only reads your libraries. Capturing frames reads each file around the chosen moments; the frames are stored in the
  data folder.
- An empty list says *No items match the filters. Add a library and scan it on the Libraries page.* — clear the filters, or scan a
  library first.
- The list reloads by itself when the data changes, for example after **Sync libraries** or when an analysis job stops (finishes,
  pauses or is cancelled).
