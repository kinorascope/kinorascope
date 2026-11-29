# Completeness

The Completeness page shows which seasons and episodes of your series are missing. It compares the episode files in your series
libraries with the episode lists of an online service: TVmaze, which needs no account or key, or — in the Full edition — TMDB,
with your own key. When both are on, the first one in the order of [Settings → Online services](settings.md#online-services)
that has the show answers for it (see [Online services](online-services.md)). The page's buttons and notes name the service that
answers for each show — **TVmaze** or **TMDB**. Your libraries are only read; only show titles, years and ids are sent.

<!-- screenshot: completeness-overview.png | The Completeness page in the Store edition with the filter With gaps: six shows compared with TVmaze, A Comet in Brannock (2008) selected with the buttons TVmaze, Check this show and Ignore show, the link box with Not on TVmaze, its two missing episodes, its seasons and the episode numbering; the TVmaze credit at the foot -->

## Before you start: the services

TVmaze needs nothing. TMDB (the Full edition) needs your own API key, entered in
[Settings → Online services](settings.md#online-services); without a key TMDB is passed over and TVmaze answers. A show not
matched yet is looked up at each service by its IMDb id when one is known (yours, or the one another service gave), else by its
title (a folder written *Example Show - The Return* is searched at TVmaze as *Example Show The Return*). TVmaze counts each half
of a two-part episode on its own; a file of double length then counts for both numbers, so it is not reported as missing.

When no service that knows shows is turned on, the page says so at the top — *Missing episodes (Completeness) is off: none of
the services it needs is turned on. Turn on … in Settings → Online services.* — and its checks wait. When one is on but cannot
answer yet (in the Full edition: TMDB alone, without a key), it says *No online service for shows is ready — turn one on in
Settings → Online services (and enter its key, if it needs one). Until then only gaps between the seasons and episodes you have
are shown.* Either way the page shows only the gaps it can see in your own files — seasons missing between the ones you have,
and episode numbers missing before the highest one of a season — marked "(own files only)". New seasons and missing last
episodes cannot be seen that way.

## What you see

- **The header**: **Check series** (while it runs: **Cancel check**), **Check all again**, **Export CSV** and the round arrow.
- **The progress** of a running check: "12 of 85 — *show*".
- **The summary**: how many shows there are, how many are checked, running, complete, with new seasons, with gaps (and how many
  episodes), to confirm, not listed, not checked and ignored — and, when there are any, how many are *to check again* (their
  TMDB data was removed, the Full edition — see [How long TMDB data is kept](#how-long-tmdb-data-is-kept)).
- **The filter** and **Search show…** (searches your folder's title and the show's name at the service).
- **The show list**: **Show** (an orange dot when something is missing or needs your confirmation), **Status**, **Have**,
  **Aired**, **Missing** and **Next episode**.
- **The detail panel** of the selected show, on the right.
- At the foot: *Show and episode data from TVmaze (tvmaze.com), licensed under CC BY-SA 4.0.* In the Full edition also the TMDB
  logo with *This product uses TMDB and the TMDB APIs but is not endorsed, certified, or otherwise approved by TMDB.* and *TMDB
  data is refreshed automatically after five and a half months, or removed before it is six months old when it cannot be
  refreshed.*

### The list

| Column | Shows |
|---|---|
| **Status** | The show's status at the service that answers for it — *Running*, *Ended*, *Cancelled*, *Planned* — or, without its data, the state of its match: *Not checked*, *Please confirm*, *Not found*, *Not listed*; in the Full edition *Check again* when its TMDB data was removed because it could not be refreshed. |
| **Have** | The aired episodes you have (without online data: your episode files). |
| **Aired** | The regular episodes aired up to today. |
| **Missing** | For example "new: S05 · seasons: S02 · episodes: 3", or *complete*. "numbering differs?" means your files are probably numbered differently from the service — see [Episode numbering](#episode-numbering). |
| **Next episode** | The next announced episode: "S03E01 on 12.01.2027", or "…, date not announced". |

### Filters

**With gaps** (selected when the page opens), **All shows**, **New seasons**, **Running**, **To confirm**, **Not listed** (also
the shows the service did not find), **Complete**, **Not checked** (also the shows to check again) and **Ignored**. Ignored shows
appear only under **Ignored**.

## Common tasks

### Check your series

1. Click **Check series**. Kinorascope downloads the online data of the shows that need it
   (see [How often shows are checked again](#how-often-shows-are-checked-again)).
2. Shows it can match with certainty are linked by themselves. The others get the status *Please confirm* — choose **To confirm**
   in the filter and settle them one by one (next task).
3. Look through **With gaps**.

**Cancel check** stops; the shows checked so far are saved. A message in the corner sums up the check: checked, updated, to
confirm, not found and failed.

### Confirm which show it is

When the service found several possible shows, the title differs or the show was not found, the detail panel shows **Which
show is it?** with a hint that names the service (*TVmaze found several possible shows or the title differs — …*) and the
candidates — name, first year and how well the title matches (for example "Example Show (2019) — title match 92 %"):

- **This one** links the show to that candidate and downloads its episodes at once.
- Or paste the show's link into the box (*TVmaze or IMDb link of the show*, with the service's name) and click **Use link**: at
  TMDB its TMDB link, at TVmaze its TVmaze page (`tvmaze.com/shows/…`); an IMDb link works at both.
- **Not on TVmaze** or **Not on TMDB** (the button names the service) marks the show as not listed there. At the next check the
  next service in the order is asked; when none has the show, only your own files are compared.
- **Search again** forgets the link and searches at the next check.

The link box and the last two buttons are also there for a show that is already linked, under the line *Wrong show, or not
found? Paste its … or IMDb link, or mark it as not on ….* (with the service's name) — use them when the link is wrong.

<!-- screenshot: completeness-confirm.png | The filter To confirm: The Glasswing Archive (2016) selected — TVmaze found two shows of that name, each with This one — with the link box and Use link, Not on TVmaze and Search again -->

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

- **The title** — with the show's name at the service when it differs from your folder's.
- **Status lines**: the status with the first and last air date; "Checked *date*" or "Not checked yet" — or, when the show's TMDB
  data was removed (the Full edition), "TMDB data removed on *date* — it could not be refreshed within six months. Check this
  show or Check series reads it again."; "Last check failed: …"; *No online data — only gaps between your own seasons and
  episodes are shown.*; the number of announced episodes without a date or with a future date.
- **Notes on numbering and shared shows** — see [Episode numbering](#episode-numbering).
- **Buttons**: the service's button — **TVmaze** or **TMDB** — opens the show's page there and **IMDb** its IMDb page, in your
  browser; **Check this show** downloads its data again now; **Ignore show** / **Stop ignoring**.
- **Which show is it?** or the link box — see above.
- Your own IMDb id — the box *tt… or IMDb link* with **Save**, under a note that names the service. Type an IMDb id (`tt…`) or
  paste an IMDb link and click **Save**: the **IMDb** button then opens your page instead of the one the service gives, for
  example when the service lists the show as a season of another show. Leave it empty to use the service's.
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
episode (the shorter of the service's runtime for that episode and the season's usual length), the missing episode is listed
under **Probably inside a double-length file** — "The previous file is about twice as long as an episode — it most likely
contains this one too." It counts as present, not as missing.

## Episode numbering

Sometimes your files are numbered differently from the service that answers for the show: another season split, another order,
or a folder that holds what the service calls another season. Then the list says "numbering differs?" and the panel explains:
you have at least as many episodes as have aired, so the files are probably numbered differently (the note names the service,
for example *…numbered differently from TVmaze …*). The section **Episode numbering** says how your files are compared with the
service; choose another way there:

| Way | How your files are matched with the service |
|---|---|
| **Numbers in the file names** (the default) | By the season and episode numbers in the file names: `S01E05` is the service's season 1, episode 5. |
| **Episode titles** | By the episode title in the file name (`… S01E05 - The Harbour.mkv`). Case, accents, punctuation and a title in brackets are ignored; a nearly identical title counts when it is the only one. Titles the service uses more than once (such as *Pilot*) are not used. Good when the order or the season split differs. |
| **In order** | All your files, one after another, fill the service's episodes in aired order. Good when everything is there but the seasons are cut differently. |
| **Your season table** | The rows you enter below (listed once you have saved a table). |

Each way shows what it finds, for example "Episode titles — 120 of 120 · best match":

- **120 of 120** — aired episodes you have, of all aired, when compared this way.
- **N files not placed** — files this way could not match (a title not found, or more files than episodes); they are not counted.
- **best match** — the way with the fewest missing episodes (then the fewest unplaced files). It is marked only when it is better
  than the way in use.
- **in use** — the way the show is compared by now, in bold.

Click **Use** on a way to switch to it. The choice is kept per show.

<!-- screenshot: completeness-numbering.png | The Episode numbering section of A Comet in Brannock (2008): Numbers in the file names — 36 of 38 · in use, in bold; Episode titles — 36 of 38 and In order — 36 of 38, each with Use; and the Season table with one row: Your season 1 ep. 1 = TVmaze season 1 ep. 1 -->

### The season table

When a folder holds another season of the service or a season is split differently, describe it row by row: "your season 1
from episode 1 = TVmaze season 2 from episode 1" (the row and its hint name the service that answers for the show). From that
episode on, your files of that season are counted as the service's season from that episode.

- For example, your `Season 1` folder of *Harbour Street* holds 26 episodes that the service splits into two seasons of 13:
  enter "Your season 1 ep. 1 = TVmaze season 1 ep. 1" and "Your season 1 ep. 14 = TVmaze season 2 ep. 1".
- **Add row** adds a row; the cross removes one.
- **Save and use** saves the table and switches the show to **Your season table**.
- Files no row covers keep their numbers. Every field needs a whole number, seasons and episodes from 1.

When you have no table yet, one suggested row is shown to start from.

### Two folders, one show

If two of your folders are linked to the same show at the service — say one folder per season — the show's seasons are split
between them, so a season kept in one folder is not missing in the other. The panel says which of the service's seasons are
counted in the other folder (for example *TVmaze seasons S02 are counted in your folder Example Show (2019).*); if both folders
still claim the same seasons, it asks you to set the episode numbering so that each folder has its own.

## How often shows are checked again

| Click | Which shows it downloads |
|---|---|
| **Check series** | Shows never checked, and running, planned or unknown shows every time; ended and cancelled shows when their data is six months old. |
| **Check all again** | Every show again, including those the service did not find before (a few minutes). |
| **Check this show** | Only the selected show. |

**Check series** and **Check all again** pass over shows waiting for your confirmation, shows you marked as not listed (**Not on
TVmaze** or **Not on TMDB**) and ignored shows — use **Check this show** for one of them. After **Sync libraries**, a **Check
series** runs by itself in the background (quietly skipped while no service that knows shows is on, or when TMDB is the only one
and has no key).

## How long TMDB data is kept

This section is about TMDB, the Full edition's service. TMDB's terms allow an app to keep TMDB's data for six months at most, so
Kinorascope looks after it by itself (TVmaze's data has no such limit; the checks read it again as described above):

- **After five and a half months it is refreshed automatically**, in the background — a few minutes after the start and then
  about once a day, at TMDB's pace, only with your key. A linked show is read again (its status, dates and episodes); a show
  waiting for your confirmation is searched again. Ignored shows are refreshed too; shows no longer in your libraries are not. The
  background refresh never runs while a check of this page runs, and it steps aside when you start a check or confirm or link a
  show (what it read so far is kept; it goes on later).
- **When it cannot be refreshed** — no key, TMDB cannot be reached, or the show is no longer on TMDB ("Last check failed: …") —
  it is tried again for up to 14 days, never past six months. Then only that show's TMDB data is removed: its TMDB name, IMDb id,
  status, dates, episode list and the candidates of a search. The show reads *Check again*; until it is checked again, only your
  own files are compared.
- **What always stays**: the link to the TMDB show, your confirmations and **Not on TMDB**, everything you ignored, your episode
  numbering and season table, your IMDb id, and your files. A show that waited for your confirmation lost its candidates — it is
  searched again at the next check.

**Check series** reads the shows to check again at once (with a key), and so does **Check this show**.

## Good to know

- **Your decisions stay.** A check never changes a show you confirmed, marked as not listed or ignored, nor your numbering or
  your IMDb id. The numbering and the IMDb id also survive **Search again**, **Not on TVmaze** / **Not on TMDB**, a new link and the
  removal of old TMDB data.
- If TMDB rejects your key (the Full edition), TMDB is left out of the rest of the check and the next service answers; the check
  stops only when no service is left. Any other problem is noted on the show ("Last check failed: …") and the check goes on.
- Only series libraries are compared. Missing parts of film series are on the [Film series](film-series.md) page (the Full
  edition).
