# Duplicates

The Duplicates page lists the films and episodes that are in your libraries more than once, suggests which copy to keep and shows
how much space the other copies take. Kinorascope never deletes a copy: you remove the one you do not want in Explorer, and the
next **Sync libraries** takes note of it.

<!-- screenshot: duplicates-overview.png | The Duplicates page: the summary line, and groups of the same film, each with a Keep copy in Movies HD (HD, H264 or HEVC, Good (HD)) and a Could go copy in Movies (an MPEG4 AVI, Standard (SD)), with Keep all copies and Open folder -->

## How duplicates are found

Kinorascope compares every title that is present on disk, across all libraries:

| Group | When titles belong together |
|---|---|
| **same film** | The same title and the same year. Case, accents, punctuation, a leading *The* and a trailing *, The* are ignored, so `The Example Film (2020)` and `Example Film, The (2020)` are one film. |
| **different editions — no recommendation** | The same title and year, but in different editions — a Plex `{edition-…}` tag or text after the year in the folder name, such as `Example Film (2020) Director's Cut`. Both are probably wanted, so none is marked. |
| **same episode** | The same show, the same season and overlapping episode numbers. A double episode `S01E01-E02` meets a single `S01E02`. |
| **overlapping episodes (a double episode) — no recommendation** | Episodes that overlap but are not exactly the same (the double episode also holds an episode the single file lacks), so no copy can simply go. |
| **possible duplicate** | The same title one year apart — often a wrong year in a folder name, sometimes really two different films. Check it yourself; no copy is marked. |

Titles that are only hidden as missing do not count. Extras that the scanner skips (trailers, featurettes — see
[Libraries](libraries.md#how-the-scanner-reads-your-folders)) never show up here.

## How the copy to keep is chosen

For the same film, or exactly the same episodes, the copies are ranked and the first one is marked **Keep**, the others
**Could go**:

1. A copy you marked **Confirmed bad** or **To replace** (on the [Review](review.md) page or a [film page](film-page.md)) goes
   last.
2. The higher final [score](glossary.md#score-and-tier).
3. The larger picture (width × height).
4. The newer codec: AV1, then H.265 or VP9, then H.264, then older ones such as MPEG-4, DivX, Xvid or VC-1.
5. The larger file.

**frees …** next to a group is the space of its *Could go* copies. A title that was never analysed has no score, so it ranks by
the other rules — analyse it first if the choice matters (see [Analysis](analysis.md)).

## What you see

- **The summary**: the number of groups, how much space keeping only the best copy of each would free, and how many groups you
  keep as they are. Below it a reminder of how to remove a copy.
- **The filter** (top right): **All**, **Films** (same films and editions), **Episodes**, **Possible duplicates** and
  **Kept as they are**.
- **A card per group**: the title (with the episode code for episodes), what kind of group it is, the space it would free, and
  **Keep all copies** — or **Show again** in the *Kept as they are* view.
- **A row per copy**: **Keep** or **Could go** (nothing for editions and possible duplicates), the library, the folder and file
  name(s) — hover for the full folder —, the picture (for example `1920×1080 · H264`), the size, the score with its tier colour
  (or *not analysed*), your decision if you made one, and **Open folder**.

Groups with a recommendation come first, the ones that free the most space at the top; then editions, then possible duplicates.

## Common tasks

### Remove a copy you do not want

1. Find the group and decide which copy goes — usually the one marked **Could go**.
2. Click **Open folder** on that row. Explorer opens the folder with the file selected.
3. Delete the file (or its folder) in Explorer yourself.
4. Go to [Libraries](libraries.md) and click **Sync libraries**. The copy is now hidden as missing and the group disappears
   when only one copy is left.
5. To take the entry out of the catalogue too, click **Remove missing items (N)…** on the sync result and confirm the list.

### Keep two versions on purpose

Click **Keep all copies** on the group. It moves to **Kept as they are** and no longer counts in the summary. It comes back by
itself when a copy is added to the group or one is gone. To undo it, choose **Kept as they are** in the filter and click
**Show again**.

<!-- screenshot: duplicates-kept.png | The filter set to "Kept as they are" with one demo group "Tears of Steel (2012)" and its Show again button -->

### Export the list

**Export CSV** writes `duplicates.csv` into a new folder in the exports folder of the data folder and opens it in Explorer. It has
one line per copy — the kept groups included — with the group, its kind, the suggestion, library, title, year, edition, season and
episode, format, codec, picture size, file size, score, tier, your decision, the folder and the files. The separator follows your
Windows list separator, so the file opens directly in a spreadsheet.

## Buttons

| Button | What it does |
|---|---|
| **Export CSV** | Writes the export described above. |
| Round arrow | Finds the duplicates again (also done each time you open the page). |
| **Keep all copies** | Hides the group as wanted the way it is. |
| **Show again** | Brings a kept group back. |
| **Open folder** | Opens the copy in Explorer, with its file selected. |

## Good to know

- **Nothing is deleted from here.** The page only reads the catalogue; deleting a copy is always your own step in Explorer.
- A copy you delete in Explorer stays on this page until the next **Sync libraries** — the catalogue does not watch the folders.
- The recommendation is only a suggestion. Look at the score, the picture and your own decisions before you delete anything.
