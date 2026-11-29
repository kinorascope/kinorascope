# Film series

The **Film series** page shows which films of a film series you do not have yet. It is part of the Full edition: it needs TMDB
(The Movie Database), which the Store edition does not have, so the Store edition does not show the page. Kinorascope matches
each of your films with TMDB, reads the collection the film belongs to there — TMDB calls a film series a *collection* — and
compares its films with the ones in your libraries. It needs your own TMDB API key (see
[Settings → Online services](settings.md#online-services)).

<!-- screenshot: film-series-overview.png | The Film series page (Full edition) with the filter With gaps: five invented series with their missing films, The Lighthouse Collection selected — four films you have, each with Not this film, and two missing ones with I have it… and Ignore; the TMDB logo and notice at the foot -->

## What you see

- **The buttons at the top right:** **Check films**, **Check all** (both replaced by **Cancel** while a check runs), **Export CSV**
  and a refresh button.
- **A note without a key:** until a TMDB key is stored, a card says *Enter your TMDB key in Settings → Online services to check the
  film series.* With TMDB switched off in Settings → Online services, the card says *Missing films of a film series (Film series)
  is off: none of the services it needs is turned on. Turn on TMDB in Settings → Online services.* and the checks wait.
- **The progress card** while a check runs: a bar and a line such as *Films 120 of 540 — Example Film (2020)*, later
  *Series 12 of 85 — Caminandes*.
- **The summary line**, for example *540 of 540 films checked · 85 series · 9 with gaps · 14 missing · 6 to confirm*.
  When film ids come from Plex, it adds *· 512 matched from Plex*. The films to confirm include the films TMDB did not find. When the
  TMDB data of some films or series was removed because it could not be refreshed, it adds, for example, *· 3 films and 1 series to
  check again* — see [How long TMDB data is kept](#how-long-tmdb-data-is-kept).
- **The filter** on the right of the summary (see below).
- **The list of series** on the left and **the detail panel** of the selected series on the right. The filter **Films to confirm**
  replaces both with the list of your films that wait for a decision.
- **At the foot**: the TMDB logo with *This product uses TMDB and the TMDB APIs but is not endorsed, certified, or otherwise
  approved by TMDB.* and *TMDB data is refreshed automatically after five and a half months, or removed before it is six months
  old when it cannot be refreshed.*

### The filter

| Filter | What the list shows |
|---|---|
| **With gaps** | Series with at least one missing film (the default). Ignored series are left out. |
| **All series** | Every series you have at least one film of, except the ignored ones. |
| **Complete** | Series without a missing film. |
| **With upcoming films** | Series with a film that is not released yet. |
| **Films to confirm** | Your films whose TMDB match waits for you — see [Films to confirm](#films-to-confirm). |
| **Ignored** | The series you ignore. |

### The series list

Only series of which you have at least one film are listed; series with gaps come first, then by name. You can sort by any column.

| Column | What it shows |
|---|---|
| **Series** | The series' name; an orange dot marks a series with gaps. |
| **Have** | How many of its films you have. |
| **Released** | How many of its films are released and count (films you ignore are left out). |
| **Missing** | The titles of the released films you do not have. |
| **Upcoming** | How many of its films are not released yet (or have no release date on TMDB). |

### The detail panel

The panel shows the series' name, how many of its films you have (for example *2 / 3*) and two buttons: **TMDB** opens the series'
page on the TMDB website, **Ignore series** hides the series from the gaps (**Show series again** brings it back).

Below, every film of the series is listed with its year and its state:

- **have** — you have it. Under the title you see which of your films it is, its libraries and where the match came from:
  *from Plex* when the id came from your Plex Media Server, *your choice* when you decided it yourself. **Not this film** is next to
  it — see [When a match is wrong](#when-a-match-is-wrong).
- **missing** — released, and none of your films is matched to it. It has **I have it…** and **Ignore**.
- **upcoming** — not released yet, or without a release date on TMDB. It does not count as missing.
- **ignored** — you ignore this one film; **Show again** counts it again.

<!-- screenshot: film-series-detail.png | The detail panel of The Lighthouse Collection (Full edition, 4 / 6): four films marked have, each with the film of yours it is matched to and its library below it and Not this film, and two marked missing with I have it… and Ignore -->

## Common tasks

### Check your films for the first time

1. Store your TMDB key in **Settings → Online services** and click **Save**.
2. Open **Film series** and click **Check films**. The first check reads every film — about half an hour for several thousand
   films, in the background. You can go to other pages meanwhile.
3. When it ends, a message tells how many films were checked, how many got a TMDB film, how many wait for you, how many TMDB did not
   find, how many failed and how many series were read.
4. Choose **Films to confirm** in the filter and decide the films Kinorascope was not sure about.

### Check again

- **Check films** checks only what is due: films never checked, films whose last check failed and films whose id in Plex changed.
  Series read more than 30 days ago are read again, so new or newly announced films appear.
- **Check all** checks every film and reads every series again. Films TMDB did not find and films waiting for you (unless you
  decided them) are searched again — a later version may find them.
- After **Sync libraries** (see [Libraries](libraries.md)), Kinorascope runs **Check films** by itself — it checks what is due,
  which includes the new films. Without a TMDB key, or with TMDB switched off, this step is skipped quietly.

**Cancel** stops a check. What was found until then is kept (each film is saved as soon as it is checked); the next **Check films**
goes on with the rest.

## How long TMDB data is kept

TMDB's terms allow an app to keep TMDB's data for six months at most, so Kinorascope looks after it by itself:

- **After five and a half months it is refreshed automatically**, in the background — a few minutes after the start and then
  about once a day, at TMDB's pace, only with your key. Each film's details (its TMDB title, series and runtime) are read again, a
  film waiting for you after a search is searched again, then each series one of your films belongs to. Films no longer in your
  libraries are not refreshed. The background refresh never runs while a check of this page runs, and it steps aside when you
  start a check or decide a film (what it read so far is kept; it goes on later).
- **When it cannot be refreshed** — no key, TMDB cannot be reached, or the film or series is no longer on TMDB — it is tried
  again for up to 14 days, never past six months. Then only that film's or series' TMDB data is removed: the TMDB title, the
  series' name and its films, the runtime and the candidates of a search. Such a series disappears from the list until it is read
  again, and the summary counts what is to check again.
- **What always stays**: the film's link to its TMDB film (and to its series), where the match came from (*from Plex*, *your
  choice*), *Not this film*, *Not on TMDB*, every series and film you ignored, and your files.

The next **Check films** reads the films to check again and their series at once (with a key).

### Say that you have a missing film

Sometimes you have a film, but it is filed under another title, for example in another language, so Kinorascope could not match it.

1. Select the series and click **I have it…** next to the missing film.
2. A box opens under the film: *Which of your films is …?* It lists up to twelve of your films, the most similar title and the
   nearest year first. Each shows its libraries and its current match (*now …*, *matched — check again*, *to confirm*, *not found*,
   *not on TMDB* or *not checked*).
3. Type in **Search your films** to narrow the list — every word you type must be in the title.
4. Click **This one** next to the right film. The film now counts as *have*, marked *your choice*. **Close** closes the box without
   a change.

### Ignore what you do not want

- **Ignore** next to a missing film: you do not want this film (a short film, a documentary of the series). The series no longer
  shows it as a gap.
- **Ignore series**: you do not collect this series at all. It moves to the filter **Ignored**, and its films no longer count in the
  summary.

Both can be undone with **Show again** / **Show series again**.

## Films to confirm

When Kinorascope is not sure which TMDB film one of your films is — two films of the same title, a title spelled differently — the
film waits here as *to confirm*. A film TMDB did not find at all is listed as *not found*.

The list shows each film with its **Libraries** and **State**. Select a film to see, on the right:

- **TMDB candidates** — the films the search found, each with how alike the titles are (for example *92 % alike*). Click
  **This one** next to the right one.
- **Or paste a TMDB or IMDb link of the film** — paste the film's address from the TMDB or IMDb website and click **Use link**.
- **Search on TMDB** opens TMDB's search for the title in your browser, so you can find the film and copy its link.
- **Not on TMDB** — the film is not listed on TMDB. It moves to the end of the list, marked *not on TMDB*, and is never searched
  automatically again; **Search again** undoes the choice.
- **Search again** — forgets the decision; the next **Check films** matches the film again (by Plex or by the search).

A choice is saved at once (*…: saved*). Kinorascope reads the chosen film and its series right away, so the series appears
without another check.

<!-- screenshot: film-series-confirm.png | The filter Films to confirm (Full edition): Starling Avenue (2019) selected, two TMDB candidates of that name with 100 % alike and This one, the link box with Use link, Search on TMDB, Not on TMDB and Search again -->

## When a match is wrong

If a film of a series shows one of your films that is a different film, click **Not this film** under it. The match is removed, the
film waits in **Films to confirm**, and it is never matched automatically again — until you click **Search again** there.

Your own decisions always win: neither the Plex ids nor a later check change a film you confirmed, linked, marked *Not on TMDB* or
rejected with **Not this film**.

## Film ids from Plex

If you use Plex Media Server on the same PC, Kinorascope can take each film's TMDB id from Plex's library database, found by the
film's file path. Those films need no search, which makes the matches more reliable. This is off until you turn it on; the database is
found automatically and only read, never changed. Reading the database directly is not supported by Plex — after a Plex update it may
find nothing, and the films are then searched as without Plex. The order is: your own decision, then Plex, then the search. To turn it
on or off, set another database path or test it, see [Settings → Online services](settings.md#online-services).

## Buttons and options

| Label | What it does |
|---|---|
| **Check films** | Matches the films not checked yet on TMDB and reads their series (and the series older than 30 days). |
| **Check all** | Every film and every series again. |
| **Cancel** | Stops the running check; what was found is kept. |
| **Export CSV** | Writes every film of every series to a CSV file and shows it in Explorer. |
| **TMDB** | Opens the selected series' page on the TMDB website. |
| **Ignore series** / **Show series again** | Hides the whole series from the gaps, or counts it again. |
| **Ignore** / **Show again** | Hides one missing film, or counts it again. |
| **I have it…** | Tells which of your films a missing film is. |
| **Not this film** | Removes a wrong match; the film waits in **Films to confirm**. |
| **This one** | Chooses a TMDB candidate, or (under **I have it…**) one of your films. |
| **Use link** | Matches the film with a pasted TMDB or IMDb link. |
| **Search on TMDB** | Opens TMDB's search for the film's title in your browser. |
| **Not on TMDB** | Marks the film as not listed on TMDB. |
| **Search again** | Forgets the decision; the next check matches the film again. |

## Export

**Export CSV** writes `film-series.csv` into a new folder under `exports` in your data folder (for example
`D:\KinorascopeData\exports\film-series-20261122-101500\film-series.csv`) and opens it in Explorer. It has one line per film of
every series: the series, whether you ignore it, the film, its release date, its state (owned, missing, upcoming, ignored), the
libraries that hold it and its TMDB id. The columns are separated by your Windows list separator, so a spreadsheet program opens it
directly.

## Good to know

- A film is known by its title and year. The same film in two libraries (for example an SD and an HD copy) counts once.
- The search tries the title with its year, then without the year (TMDB's year filter is exact), then other forms of the title:
  *Part 3* as *3*, a first part without its number, and the parts before and after a ` - `.
- Only titles, years and ids are sent to TMDB. Your files and libraries are not touched.
- The series are kept in the data folder and read again by **Check films** when they are more than 30 days old, or with **Check
  all**; TMDB data that is five and a half months old is refreshed by itself (see
  [How long TMDB data is kept](#how-long-tmdb-data-is-kept)).
- The health check's *length differs* finding follows the known running time — from the first service in the order of
  Settings → Online services that has one (TMDB by default): when it changes, the finding is judged again with it, and it goes
  when the film's TMDB data is removed.
- This product uses TMDB and the TMDB APIs but is not endorsed, certified, or otherwise approved by TMDB.
