# Completeness

The Completeness page shows which seasons and episodes of your series are missing. It compares the episode files in your series
libraries with the episode lists of TMDB, an online database of films and TV shows. Your libraries are only read; only show
titles, years and ids are sent to TMDB.

<!-- screenshot: completeness-overview.png | The Completeness page with the filter "With gaps" before a TMDB key is entered: the note to enter it in Settings → Online data, shows that are Not checked with the gaps between your own files ("episodes: 1 (own files only)"), and the detail panel of A Comet in Brannock (2008) with its missing episode S02E04 and its seasons -->

## Before you start: the TMDB key

The comparison needs your own TMDB API key, entered in [Settings → Online data](settings.md#online-data). Until then the page
shows only the gaps it can see in your own files — seasons missing between the ones you have, and episode numbers missing before
the highest one of a season — marked "(own files only)". New seasons and missing last episodes cannot be seen that way.

## What you see

- **The header**: **Check series** (while it runs: **Cancel check**), **Check all again**, **Export CSV** and the round arrow.
- **The progress** of a running check: "12 of 85 — *show*".
- **The summary**: how many shows there are, how many are checked, running, complete, with new seasons, with gaps (and how many
  episodes), to confirm, not on TMDB, not checked and ignored — and, when there are any, how many are *to check again* (their TMDB
  data was removed, see [How long TMDB data is kept](#how-long-tmdb-data-is-kept)).
- **The filter** and **Search show…** (searches your folder's title and TMDB's name).
- **The show list**: **Show** (an orange dot when something is missing or needs your confirmation), **Status**, **Have**,
  **Aired**, **Missing** and **Next episode**.
- **The detail panel** of the selected show, on the right.
- At the foot: "This product uses TMDB and the TMDB APIs but is not endorsed, certified, or otherwise approved by TMDB." and "TMDB
  data is refreshed automatically after five and a half months, or removed before it is six months old when it cannot be
  refreshed."

### The list

| Column | Shows |
|---|---|
| **Status** | The show's status on TMDB — *Running*, *Ended*, *Cancelled*, *Planned* — or, without TMDB data, the state of its match: *Not checked*, *Please confirm*, *Not found on TMDB*, *Not on TMDB*; *Check again* when its TMDB data was removed because it could not be refreshed. |
| **Have** | The aired episodes you have (without TMDB data: your episode files). |
| **Aired** | The regular episodes aired up to today. |
| **Missing** | For example "new: S05 · seasons: S02 · episodes: 3", or *complete*. "numbering differs?" means your files are probably numbered differently from TMDB — see [Episode numbering](#episode-numbering). |
| **Next episode** | The next announced episode: "S03E01 on 12.01.2027", or "…, date not announced". |

### Filters

**With gaps** (selected when the page opens), **All shows**, **New seasons**, **Running**, **To confirm**, **Not on TMDB** (also
the shows TMDB did not find), **Complete**, **Not checked** (also the shows to check again) and **Ignored**. Ignored shows appear
only under **Ignored**.

## Common tasks

### Check your series

1. Click **Check series**. Kinorascope downloads TMDB's data for the shows that need it
   (see [How often shows are checked again](#how-often-shows-are-checked-again)).
2. Shows it can match with certainty are linked by themselves. The others get the status *Please confirm* — choose **To confirm**
   in the filter and settle them one by one (next task).
3. Look through **With gaps**.

**Cancel check** stops; the shows checked so far are saved. A message in the corner sums up the check: checked, updated, to
confirm, not found and failed.

### Confirm which show it is

When TMDB found several possible shows or the title differs, the detail panel shows **Which show is it?** with the candidates —
name, first year and how well the title matches (for example "Example Show (2019) — title match 92 %"):

- **This one** links the show to that candidate and downloads its episodes at once.
- Or paste the show's TMDB or IMDb link into the box and click **Use link**.
- **Not on TMDB** marks a show TMDB does not have; it keeps only the own-files check.
- **Search again** forgets the link and searches at the next check.

The link box and the last two buttons are also there for a show that is already linked — use them when the link is wrong.

<!-- screenshot: completeness-confirm.png | The detail panel of a show in "Please confirm" with two candidates and their "This one" buttons, the link box with "Use link", and the buttons "Not on TMDB" and "Search again" -->

### Ignore what you do not want

- **Ignore** next to a missing season or episode leaves it out of the count — for example a season you do not plan to collect.
- **Ignore show** hides the whole show from every filter except **Ignored**; on an ignored show the button reads
  **Stop ignoring**.
- Everything you ignored is listed under **Ignored by you** in the detail panel; **Restore** takes it back.

### Export the gaps

**Export CSV** writes `series-gaps.csv` into a new folder in the exports folder of the data folder and opens it in Explorer: one
line per new season, missing season and missing episode, with the library, show, year, status, season, episode, episode title, air
date and the number of aired episodes of a season. Ignored shows are left out. The separator follows your Windows list separator.

## The detail panel

From top to bottom:

- **The title** — with TMDB's name when it differs from your folder's.
- **Status lines**: the status with the first and last air date; "Checked *date*" or "Not checked yet" — or, when the show's TMDB
  data was removed, "TMDB data removed on *date* — it could not be refreshed within six months. Check this show or Check series reads it
  again."; "Last check failed: …"; the note that only your own files are compared; the number of announced episodes without a date
  or with a future date.
- **Notes on numbering and shared shows** — see [Episode numbering](#episode-numbering).
- **Buttons**: **TMDB** and **IMDb** open the show's pages in your browser; **Check this show** downloads its data again now;
  **Ignore show** / **Stop ignoring**.
- **Which show is it?** or the link box — see above.
- **IMDb id (yours)** — type an IMDb id (`tt…`) or paste an IMDb link and click **Save**. The **IMDb** button then opens your page
  instead of TMDB's, for example when TMDB lists the show as a season of another show. Leave it empty to use TMDB's.
- **New seasons** — aired seasons after your last one; **Missing seasons** — aired seasons before your last one that you do not
  have; **Missing episodes** — gaps inside the seasons you have, with title and air date. Each line has **Ignore**.
- **Probably inside a double-length file** — see below.
- **Seasons** — every season you have, for example "Season 2: 9 of 10", with an orange dot when something of it is missing.
- **Episode numbering** and **Season table**.
- **Ignored by you**.

## What counts

- Only **regular episodes aired up to today** count. Announced episodes (no date yet, or a date in the future) are listed
  separately.
- **Specials** (season 0, a `Specials` folder) are never compared.
- A file holding several episodes (`S01E01-E02`) covers all of them.
- The gap list is never stored: it is worked out from the files present each time, so a file you add disappears from the list
  after the next **Sync libraries**.

### Double-length episodes

A two-part pilot is often one file named `E01`. When the file before a missing episode lasts at least 1.6 times as long as one
episode (the shorter of TMDB's runtime for that episode and the season's usual length), the missing episode is listed under
**Probably inside a double-length file** — "The previous file is about twice as long as an episode — it most likely contains this
one too." It counts as present, not as missing.

## Episode numbering

Sometimes your files are numbered differently from TMDB: another season split, another order, or a folder that holds what TMDB
calls another season. Then the list says "numbering differs?" and the panel explains: you have at least as many episodes as have
aired, so the files are probably numbered differently. Choose another way to compare under **Episode numbering**:

| Way | How your files are matched with TMDB |
|---|---|
| **Numbers in the file names** (the default) | By the season and episode numbers in the file names: `S01E05` is TMDB's season 1, episode 5. |
| **Episode titles** | By the episode title in the file name (`… S01E05 - The Harbour.mkv`). Case, accents, punctuation and a title in brackets are ignored; a nearly identical title counts when it is the only one. Titles TMDB uses more than once (such as *Pilot*) are not used. Good when the order or the season split differs. |
| **In order** | All your files, one after another, fill TMDB's episodes in aired order. Good when everything is there but the seasons are cut differently. |
| **Your season table** | The rows you enter below. |

Each way shows what it finds, for example "Episode titles — 120 of 120 · best match":

- **120 of 120** — aired episodes you have, of all aired, when compared this way.
- **N files not placed** — files this way could not match (a title not found, or more files than episodes); they are not counted.
- **best match** — the way with the fewest missing episodes (then the fewest unplaced files). It is marked only when it is better
  than the way in use.
- **in use** — the way the show is compared by now, in bold.

Click **Use** on a way to switch to it. The choice is kept per show.

<!-- screenshot: completeness-numbering.png | The Episode numbering section of "Harbour Street (2015)": four ways with their counts, "Episode titles — 26 of 26 · best match" with a Use button, "Numbers in the file names — 13 of 26 · in use", and the Season table with two rows below -->

### The season table

When a folder holds another TMDB season or a season is split differently, describe it row by row: "your season 1 from episode 1 =
TMDB season 2 from episode 1". From that episode on, your files of that season are counted as TMDB's season from that episode.

- For example, your `Season 1` folder of *Harbour Street* holds 26 episodes that TMDB splits into two seasons of 13: enter
  "Your season 1 ep. 1 = TMDB season 1 ep. 1" and "Your season 1 ep. 14 = TMDB season 2 ep. 1".
- **Add row** adds a row; the cross removes one.
- **Save and use** saves the table and switches the show to **Your season table**.
- Files no row covers keep their numbers. Every field needs a whole number, seasons and episodes from 1.

When you have no table yet, one suggested row is shown to start from.

### Two folders, one TMDB show

If two of your folders are linked to the same TMDB show — say one folder per season — the show's seasons are split between them,
so a season kept in one folder is not missing in the other. The panel says which TMDB seasons are counted in the other folder; if
both folders still claim the same seasons, it asks you to set the numbering so that each folder has its own.

## How often shows are checked again

| Click | Which shows it downloads |
|---|---|
| **Check series** | Shows never checked, and running, planned or unknown shows every time; ended and cancelled shows when their data is six months old. |
| **Check all again** | Every show again, including those TMDB did not find before (a few minutes). |
| **Check this show** | Only the selected show. |

**Check series** and **Check all again** pass over shows waiting for your confirmation, shows marked **Not on TMDB** and ignored
shows — use **Check this show** for one of them. After **Sync libraries**, a **Check series** runs by itself in the background
(quietly skipped without a key).

## How long TMDB data is kept

TMDB's terms allow an app to keep TMDB's data for six months at most, so Kinorascope looks after it by itself:

- **After five and a half months it is refreshed automatically**, in the background — a few minutes after the start and then about once a day,
  at TMDB's pace, only with your key. A linked show is read again (its status, dates and episodes); a show waiting for your
  confirmation is searched again. Ignored shows are refreshed too; shows no longer in your libraries are not. The background refresh
  never runs while a check of this page runs, and it steps aside when you start a check or confirm or link a show (what it read so far
  is kept; it goes on later).
- **When it cannot be refreshed** — no key, TMDB cannot be reached, or the show is no longer on TMDB ("Last check failed: …") — it
  is tried again for up to 14 days, never past six months. Then only that show's TMDB data is removed: its TMDB name, IMDb id, status, dates, episode list and the
  candidates of a search. The show reads *Check again*; until it is checked again, only your own files are compared.
- **What always stays**: the link to the TMDB show, your confirmations and *Not on TMDB*, everything you ignored, your episode
  numbering and season table, your IMDb id, and your files. A show that waited for your confirmation lost its candidates — it is
  searched again at the next check.

**Check series** reads the shows to check again at once (with a key), and so does **Check this show**.

## Good to know

- **Your decisions stay.** A check never changes a show you confirmed, marked *Not on TMDB* or ignored, nor your numbering or your
  IMDb id. The numbering and the IMDb id also survive **Search again**, **Not on TMDB**, a new link and the removal of old TMDB data.
- A key TMDB rejects stops the check; any other problem is noted on the show ("Last check failed: …") and the check goes on.
- Only series libraries are compared. Missing parts of film series are on the [Film series](film-series.md) page.
