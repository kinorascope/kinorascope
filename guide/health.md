# Health

The **Health** page finds files that will not play well: unfinished downloads, cut-off files, missing seek indexes, damaged
pictures, silent or odd sound and files with the wrong extension. Each finding comes with a sentence that says what it means and
what to do. The check only reads your files.

<!-- screenshot: health-overview.png | The Health page with the filter "Problems": 30 problems among 2,206 checked files, the list of files whose picture stops early or ends before the length the file states, and A Compass in Harrowmere (2015) selected with its two findings and the action buttons -->

## What a check looks at

For every file, the quick check reads a few small pieces instead of the whole file:

- **The container's structure and index.** Kinorascope recognises the real format from the first bytes (AVI, MKV, MP4 and others),
  looks for the seek index (the table a player uses to jump to a time), and checks whether the data the file announces is really
  there or ends early.
- **Zero blocks.** It reads 64 evenly spread blocks plus the first and the last ones. Blocks full of zeros are data that never
  arrived — typical of a download that was stopped.
- **The stream ends.** It reads the last two minutes and compares where the picture and the sound really end with the length the
  file states.
- **Decode samples.** It decodes six short pieces (4 seconds each) spread over the file and notes damaged pictures. In the same pieces
  it measures the first sound track: its [loudness](glossary.md#loudness) and the difference between the left and the right channel,
  to find silent, very quiet or mono sound.
- **The length against the known running time.** A film whose length differs by more than 10 % from its known running time, and
  an episode shorter than 70 % of it, get a warning. The running time comes from the [online services](online-services.md) that
  are on, the first in their order that has one:
  - for films, TMDB (the Full edition, read by the [Film series](film-series.md) check) or Wikidata, read at the start of this
    check by the films' ids from Plex Media Server — turn on **Film ids from Plex** in
    [Settings → Online services](settings.md#online-services) for it (it is off by default); in the Full edition Wikidata also
    uses the films' TMDB ids;
  - for episodes, TVmaze or TMDB (the Full edition), from the [Completeness](completeness.md) check of a show that uses the
    numbering *Numbers in the file names*.

  Without a running time this step is skipped. The warning follows the data: when a running time changes, it is judged again with
  the new one, and when a film's or show's TMDB data is removed (the Full edition, see
  [How long TMDB data is kept](completeness.md#how-long-tmdb-data-is-kept)), the warning goes with it — no file is read for that.

A **Full check** decodes the whole file instead of the six samples and reports every damaged frame with its position. It takes
minutes per file.

FFmpeg reports some messages that are harmless (for example when a sample starts in the middle of an HEVC picture group). Kinorascope
leaves those out, so a finding means real damage.

## What you see

- **The buttons at the top right:** **Check files**, **Check all** (both replaced by **Cancel** while a check runs), **Export CSV**
  and a refresh button.
- **The progress card** while a check runs: first *Reading the films' running times…*, then for example
  *120 of 6,800 · running 4:10 · about 3 h 50 min left · 2.1 s per file — Example Film (2020) · Sintel (2010)*. The files
  after the dash are the ones being read right now.
- **The summary line**, for example *6,800 of 6,800 files checked · 14 problems · 37 warnings · 120 notes*.
- **Search**, a library choice (**All libraries** or one library) and **the filter**.
- **The list of files** on the left and **the detail panel** of the selected file on the right.

### The filter

| Filter | What the list shows |
|---|---|
| **Problems** | Files whose worst finding is a problem (the default). |
| **Warnings** | Files whose worst finding is a warning. |
| **Notes** | Files whose worst finding is a note. |
| **All with findings** | Every file with an open finding. |
| **Ignored** | Files with at least one finding you ignore. |
| **Could not be checked** | Files whose last check failed (for example a file that could not be opened). |
| **Not checked yet** | Files never checked. |

**Search** finds a title or any part of the file's path.

### The list

| Column | What it shows |
|---|---|
| **File** | The title; a dot shows the worst finding: red for a problem, orange for a warning, grey for a note or none. |
| **Library** | The library that holds the file. |
| **Finding** | The most serious finding, or why the check failed. |

The worst files come first. A film split into several files appears once per file, for example *Example Film (2020) · part 2 of 2*.

### The detail panel

- The title, the file's path and size.
- When it was checked and how far: *Checked … (samples)* for the quick check, *(whole file decoded)* after a **Full check** — or
  *The check failed: …*, or *not checked yet*.
- For a part of a film: *Part 2 of 2 — the film's parts are checked together; the length of all of them and a missing part are told
  on the last part.*
- The findings, each with its severity (**problem**, **warning**, **note**), its sentence and **Ignore**.
- The action buttons (see below) and, at the end, the findings you ignore under **Ignored**, each with **Show again**.

<!-- screenshot: health-detail.png | The detail panel of A Compass in Harrowmere (2015): its size, the line "Checked … (samples)", two findings marked problem, each with Ignore, and the buttons Play, Open folder, Full check, Add to encode queue and Open in catalogue -->

## The findings

The texts below are the app's own; `…` stands for the numbers and times of the file.

### Problems

| Finding | What to do |
|---|---|
| *The file starts with zeros — none of it can be played. Delete it in Explorer and get it again.* | As it says. |
| *… of the file is zeros, from … — a download that never finished. Play it; if it is broken, delete it in Explorer and get it again.* | Play it from that time; replace the file if it is broken. |
| *The picture stops early — … MB that the file says it has are missing at the end. Watch the end; get it again.* | The end is missing; get another copy. |
| *The picture ends at …, the file says ….* | The picture stops before 97 % of the stated length; watch the end. |
| *No readable picture.* | The video cannot be read at all; get another copy. |
| *Damaged picture in … of … samples (the first at …): …* | Two or more damaged samples (one is a warning). Play from the time given; a **Full check** shows how many frames are hit. |
| *… damaged frames in the whole file, the first at …: …* | The result of a **Full check**. A little damage can be cleaned up by re-encoding; a lot needs another copy. |
| *The sound cannot be decoded (…) — FFmpeg-based players (Plex, VLC) play the picture in silence. A remux copies the same track; only another copy of the film helps.* | Get another copy. |

### Warnings

| Finding | What to do |
|---|---|
| *Zeros at the very end (from …) — the index was never written, the picture is whole. Remux to MKV makes a good file of it.* | Click **Remux to MKV**. |
| *No seek index — seeking is slow. Remux to MKV builds one.* | Click **Remux to MKV** (only offered for a file that is otherwise complete). |
| *The sound ends at …, the picture at ….* | The sound stops more than a minute (and more than 5 %) before the picture. Watch the end. |
| *… min — its known running time is … min.* | Perhaps a different cut, a sample, or a wrong match; check the film. |
| *The … parts together: … min — its known running time is … min.* | The same for a film in several files. |
| *The file names count to part …, but part … is not in the folder.* | A part (CD1, CD2 …) is missing. |
| *The file is named as part … — no other part is in the folder.* | For example a lone `CD2` file. |
| *The sound is silent in every sample.* | Play it; the sound track may be empty. |

### Notes

| Finding | What to do |
|---|---|
| *Only the end of the index is missing (… bytes) — the picture is whole, it plays fine.* | Nothing; **Remux to MKV** makes it complete. |
| *… MB of unknown data after the end — it plays.* | Nothing needed. |
| *It is a … file named .… — some players go by the name. Change extension makes it .….* | Click **Change extension to .x** if you want. |
| *Both sound channels are the same (mono in stereo).* | For information. |
| *Mono sound.* | For information. |
| *Very quiet sound (… LUFS in the samples).* | For information; turn the volume up, or re-encode the sound. |

## Common tasks

### Check your files

1. Click **Check files**. The first time it checks every file — a few hours for a large collection, in the background. Several
   files are read at once, within the limit of **Concurrent reads per physical disk** in
   [Settings → Media tools](settings.md#media-tools).
2. Watch the progress card or go to other pages meanwhile.
3. When it ends, a message tells how many files were checked, how long it took and how many have problems, warnings or notes.
4. Go through **Problems** first, then **Warnings**.

Later, **Check files** checks only the files never checked, changed since (another size or last write time) or whose last check
failed. **Check all** checks every file again. After **Sync libraries** (see [Libraries](libraries.md)), Kinorascope checks the new
and replaced titles by itself, after the film series check (the Full edition) and the completeness check.

**Cancel** stops the check; what was checked until then is kept.

### Deal with a finding

- **Play** opens the file in your default player, so you can see for yourself.
- **Open folder** shows the file in Explorer — for example to delete a broken file yourself. Kinorascope never deletes a file; after
  you delete or replace one, run **Sync libraries**.
- **Ignore** hides one finding of one file (for example a film that really is longer than its known running time). The file then
  leaves the filter of that finding; the finding stays under **Ignored** in the detail panel, and a later check keeps it ignored.
  **Show again** undoes it.

## Buttons and options

| Label | What it does |
|---|---|
| **Check files** | Checks the files not checked yet or changed since. |
| **Check all** | Checks every file again. |
| **Cancel** | Stops the running check; what was checked is kept. |
| **Export CSV** | Writes every finding to a CSV file and shows it in Explorer. |
| **Play** | Opens the file in your default player. |
| **Open folder** | Shows the file in Explorer. |
| **Full check** | Decodes the whole file (minutes) and reports every damaged frame with its position. |
| **Remux to MKV** | Copies the picture and sound into a new MKV with a fresh index, in your encode folder. |
| **Change extension to .x** | Gives the file the extension of its real format, after you confirm. |
| **Add to encode queue** | Opens the [Encode](encode.md) page with the film added to the queue. |
| **Open in catalogue** | Opens the film's page. `↑` `↓` there go through the titles in the order of this list. |
| **Ignore** / **Show again** | Hides one finding of the file, or shows it again. |

### Remux to MKV

**Remux to MKV** is offered only where it helps: a missing seek index, a missing end of the index, or zeros only at the very end
(the index was never written). It copies the picture and the sound unchanged into a new MKV file with a fresh index — no quality is
lost — and writes it into your encode folder as `<file name>.mkv` (or `<file name> (remux 2).mkv` when that name is taken). The
original is only read. When it is done, a message shows where the new file is and its size, and Explorer opens it; you replace the
original yourself when you are happy with it.

A remux cannot fix a damaged picture, data missing from the file or a sound track that cannot be decoded — it copies the same data.
For a little damage, **Add to encode queue** writes a clean new file; otherwise only another copy helps.

The encode folder must be chosen first (on the [Encode](encode.md) page or in [Settings → Encode](settings.md#encode)).

### Change extension to .x

When a file's extension does not match its real format — an MKV file named `.avi`, for example — the button reads
**Change extension to .mkv** (or whatever the right extension is). This is **the only change Kinorascope ever makes inside a
library**, and it asks for every file:

> **Change the extension?**
> The old and the new path, then: *The file is a Matroska (MKV) file. This is the only change Kinorascope makes in a library: the
> same file gets its right extension (Plex sees it as a new file). Nothing else is touched.*

- **Change extension** renames the file; nothing else in it changes. The catalogue follows at once: the title keeps its analysis
  and score.
- **Cancel** leaves the file as it is.

The change is refused when the library does not scan files with the new extension — for example `.ogm` — because the renamed
file would vanish from the catalogue: *The library '…' does not scan '.ogm' files, so the renamed file would vanish from the
catalogue — the extension stays as it is.* (The extensions a library scans are listed in
[Libraries](libraries.md#how-the-scanner-reads-your-folders).)

## Export

**Export CSV** writes `file-health.csv` into a new folder under `exports` in your data folder (for example
`D:\KinorascopeData\exports\file-health-20261122-101500\file-health.csv`) and opens it in Explorer. It has one line per finding of
every checked file: title, library, path, severity, finding, position, share, value, expected value, detail, whether you ignore it,
and the part (for example `2/2`) of a film in several files. The columns are separated by your Windows list separator.

## Films in several parts

A film split into several files (`CD1`, `CD2`, `Part 1` …) is checked as one: when one part is due, all its parts are checked, one
after another. What belongs to the whole film is told on its last part — the length of all parts together against its known
running time, and a part that is missing from the numbering. A **Full check** of one part also decodes the other parts of the film.

## The film page's Health tab

Every film and episode page has a **Health** tab. It lists what the check found for the title's files, one line per finding
(*warning · Example Film (2020).avi: No seek index — seeking is slow. Remux to MKV builds one.*), or *…: no finding (…)* for a
file without findings. **Check now** runs the quick check for this title's files at once. The page **Health** lists every file and
has the actions.

<!-- screenshot: health-film-tab.png | The film page of Tears of Steel (2012) on the Health tab: the Check now button, its hint, and the line "Tears of Steel (2012).mkv: no finding (Checked … (samples))" -->

## Good to know

- The check only reads your files. It never deletes, moves or repairs anything; the remux goes to your encode folder.
- Deleting a broken file is always your own step in Explorer — then run **Sync libraries**.
- A file that changed (another size or last write time) is checked again at the next **Check files**.
- The checks need FFmpeg and FFprobe (see [Settings → Media tools](settings.md#media-tools)).
