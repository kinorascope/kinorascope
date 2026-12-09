# Settings

The **Settings** page holds every option of Kinorascope, the helper tools and the storage of the data folder. The settings are
stored in `settings.json` in your [data folder](glossary.md#data-folder). The page has eight tabs: **General**, **Media tools**,
**Encode**, **Capture**, **Claude & quota**, **Online services**, **Scoring** and **Storage**.

<!-- screenshot: settings-general.png | The General tab: the data folder with Change…, Log level Info with Open log folder, the switch to keep running in the notification area, the Theme choice, and Cancel and Save at the bottom -->

## Saving your changes

A bar at the bottom of the page has **Cancel** and **Save**:

- **Save** checks the values and stores them. A value out of range is not saved; a message says *Settings are invalid: …* and what
  is wrong. When you changed the tier bounds or the screen-recording threshold on the **Scoring** tab, Kinorascope then asks whether to rescore
  every title now — **Rescore** does it at once (it takes seconds and makes no AI calls), **Later** leaves the scores as they are.
- **Cancel** throws away the changes you have not saved and shows the stored settings again.

Some things take effect at once and need no **Save**: the theme, downloading a helper tool, and every button that opens a folder or
cleans up storage.

## General

| Option | What it does |
|---|---|
| **Data folder** | Where the database, the captured frames, logs, exports, helper tools and temporary files live. **Change…** picks another folder. It must not be inside a library or inside your `AppData` folder (the helper tools Kinorascope starts would not see the files it writes there). The change takes effect after you restart Kinorascope; nothing is copied or moved — at the next start Kinorascope uses what is in the new folder. |
| **Log level** | How much Kinorascope writes into its log files (*Trace*, *Debug*, *Info*, *Warn*, *Error*, *Fatal*; *Info* by default). **Open log folder** shows the logs in Explorer. |
| **Keep running in the notification area when the window is closed** | On by default. Closing the window then only hides it; a long analysis job goes on in the background. The tray icon's menu brings the window back (**Open Kinorascope**) or quits (**Exit (stops a running job; it resumes at the next start)**). |
| **Theme** | **Light**, **Dark** or **Follow Windows** (changes with Windows' app mode in *Settings → Personalisation → Colours*). It changes at once. The button at the foot of the navigation bar switches between light and dark with one click. |

While Kinorascope runs in the notification area, pointing at the tray icon opens a small panel with what is running: an encode,
*Analyse & suggest*, an analysis job, a bitrate measurement, or a sync, scan, check or download started on a page — and, in the Full
edition while Claude is being asked, the usage of your Claude plan.

## Media tools

Kinorascope uses free command-line tools for everything it reads from or writes to a video file. This tab shows where each one was
found and lets you download a missing one.

### FFmpeg and FFprobe

| Option | What it does |
|---|---|
| **ffmpeg.exe path** / **ffprobe.exe path** | Leave them empty to have the tools found automatically: a copy downloaded into the app's tools folder, or one on the Windows `PATH` (for example installed with winget). Type a path to use a particular copy. Below each box, *Found: …* or *Not found*. |
| **Concurrent reads per physical disk** | How many files Kinorascope reads at once from one physical disk (2 by default). Libraries on the same disk share the limit, so a disk is never overloaded; libraries on different disks are read in parallel. |

### Helper tools of the encoder

A list of the four tools, what each is for and where it was found (path, where it came from and its version), or *Not found*:

| Tool | What it is for |
|---|---|
| **FFmpeg / FFprobe** | Probing files, capturing frames, encoding and measuring [VMAF](glossary.md#vmaf) — needed for almost everything. |
| **MKVToolNix (mkvmerge, mkvpropedit)** | Putting every encode together — needed for encoding. |
| **dovi_tool** | Keeping [Dolby Vision](glossary.md#dolby-vision) profile 7 in an encode (converted to 8.1). |
| **hdr10plus_tool** | Keeping [HDR10+](glossary.md#hdr10) in an encode. |

The tools are looked for in this order: the path you set below, the app's tools folder, the Windows `PATH`, and (for MKVToolNix) its
usual folder in *Program Files*.

**Download…** (or **Download newer…** when a copy is already found) fetches a tool for you:

1. Kinorascope looks up the tool at its official source — for FFmpeg the newest release of the FFmpeg version this version of the
   app was tested with, for the other tools their latest release.
2. A dialog, **Download a helper tool**, shows the tool and version, the source and the exact address, the size, whether the
   publisher's SHA-256 checksum is checked (*the publisher's SHA-256 is checked*, or *the publisher gives no checksum for this file*)
   and the folder it is unpacked into.
3. **Download** downloads it over HTTPS, checks it against the publisher's checksum when there is one, and unpacks it into its own
   folder inside the tools folder (for example `D:\KinorascopeData\tools`). A download that does not match the checksum is not
   installed. **Cancel** downloads nothing.

Nothing is downloaded unless you click, nothing is installed system-wide, and nothing else is changed. An older version stays in the
tools folder; the newest one is used.

**A newer FFmpeg than the tested one:** when the lookup finds a newer major version of FFmpeg, the FFmpeg row says so, for example
*FFmpeg 10.0 is available — not tested with this version of the app.*, with a button **Download 10.0 anyway…**. That button shows the
same dialog with a warning first (scans, checks, measurements and encodes may behave differently) and downloads only when you click
**Download**. Once it is in the tools folder, the newest version is used; to go back, remove it with **Remove downloaded tools…** or set
**ffmpeg.exe path** to the other copy.

**An FFmpeg too old to encode with:** encodes need FFmpeg 9 or newer. When the FFmpeg found is older, its row says *Too old to encode
with: encodes need FFmpeg 9 or newer (FFmpeg 8 plays the AAC sound of an MP4 film about 43 ms late in the encode). …* Scans, checks
and graphs keep working with it; **Download newer…** puts a newer one into the tools folder, which is used unless you typed an
**ffmpeg.exe path**.

**MKVToolNix without the download:** if the publisher no longer offers the archive Kinorascope downloads, or does not publish its
checksum, the app does not download anything unchecked. The dialog **Install MKVToolNix yourself** explains it and **Open the download
page** opens the official MKVToolNix download page in your browser. Install it from there; an installation in Program Files is found
when you click **Refresh**, a copy in another folder when you enter that folder as **MKVToolNix folder** and click **Save**.

| Option | What it does |
|---|---|
| **Tools folder** | Where downloaded tools go. **Open folder** shows it; **Refresh** looks for the tools again (for example after you installed one yourself). **Remove downloaded tools…** — see below. |
| **MKVToolNix folder** | The folder of your own MKVToolNix installation. Empty: *found automatically*. |
| **dovi_tool.exe** / **hdr10plus_tool.exe** | The path of your own copy. Empty: *found automatically*. |

**Remove downloaded tools…** shows the list **Remove downloaded tools**: every folder of the tools folder — one per downloaded
version, for example `ffmpeg-9.1` — with its tool and size, and the total. **Remove** deletes exactly those folders; **Cancel** keeps
everything. Tools you installed yourself (on the `PATH`, in Program Files or at a path you entered) are never listed or touched, and a
removed tool can be downloaded again on this tab. While the encode queue, *Analyse & suggest*, an analysis job, a health check or a
bitrate measurement runs, nothing is removed: a message names what is running — try again when it has ended. A folder with a file in use
is named as *not removed*.

<!-- screenshot: settings-media-tools.png | The Media tools tab: the ffmpeg.exe and ffprobe.exe paths left empty and found in the tools folder, and the helper tools — FFmpeg / FFprobe and MKVToolNix found with Download newer…, dovi_tool and hdr10plus_tool "Not found" with Download… -->

## Encode

These are the defaults and rules of re-encoding. The [Encode](encode.md) page explains encoding itself; the editor of a single
film is described in [Encode settings](encode-settings.md) and the search for the right quality in
[Analyse & suggest](analyse-and-suggest.md). Changes take effect for films added to the queue after **Save**.

| Option | What it does |
|---|---|
| **Encode folder** | Where encoded and remuxed files go (**Browse…** picks it). It must be outside your libraries; you replace an original yourself. |
| **Output name and folder** | Each encode is named after its source plus its encoder — `Example Film (2020) [x265].mkv`, `[AV1]` for AV1, `[HEVC]` for Quick Sync — either *in a folder named like the film's folder* or *directly in the encode folder*. |
| **Sound and languages of new films** | How a newly added film's sound is handled (**Keep every track as it is** or **Convert lossless, DTS and large tracks**) and the audio and subtitle languages left out (**Audio languages left out**, **Subtitle languages left out**: language codes separated by commas, for example `ger, fre`). **Default audio languages** and **Default subtitle languages** choose the track a player starts with: the first language in the list that has a kept track (empty = as the file marks it). **No subtitles shown by default** makes the player start with subtitles off. A film's own tracks and languages are ticked in its editor. |
| **Defaults for new films** | Three choices for a newly added film: the goal (**Best quality**, **Balanced (recommended)**, **Smaller file**), the codec for converted sound (AC-3, E-AC-3, Opus or AAC, with the bitrates for surround and stereo), and what happens to HDR10+ and Dolby Vision (**Keep HDR10+ / Dolby Vision** or **Fall back to HDR10**). |
| **Time budget (× film length)** | Guidance for the automatic speed: the slowest [preset](glossary.md#preset) that keeps a film within this many times its length (2 = a two-hour film in at most four hours). |
| **Required saving (%)** | *Analyse & suggest* never suggests a bigger file: the encode must be at least this much smaller than the original (20 % by default). When the quality target is out of reach, it suggests the best quality that still fits, marked as below the target. |
| **Encoders to try** | **x265 and AV1 — the better one wins** (the default), **x265 only** or **AV1 only**. |

**How Analyse & suggest chooses**

| Option | What it does |
|---|---|
| **Suggest** | **Balanced — a better quality while it pays for its size** (the default), or **The smallest file that reaches the target**. |
| **Weakest sample below the target at most** | A [CRF](glossary.md#crf) reaches the target only when its weakest sample (the hardest scene) is at most this far below it (3 by default: 92 for a target of 95). 0 = only the average decides. |
| **Balanced: VMAF per doubling of the file** | The balanced suggestion moves to a better CRF while each doubling of the file buys at least this much VMAF (2 by default). 0 = no balancing. |
| **Balanced: at most above the target** | Balancing stops this far above the target (2 by default). 0 = no ceiling. |
| **Learn from my choices** | On by default. Once three of your encodes tell how much quality you pay for size, the balanced threshold follows your own choices. The line below shows what was learned; **Forget my choices** starts again (it asks first). |
| **Aim higher by what the verifications show** | On by default. After every encode the verification measures VMAF at five places of the film (a video under two minutes whole); the search then aims a little higher by what the analysis's samples overestimated, so that three of four films reach the target. The line below shows the current correction per encoder. |
| **Leave processors free** | How many processors stay free for your own work (0 = use all). |
| **Parts of a film at once** | 0 = the app decides from how much of the processor the first part uses; 1 = one after the other; 2–4 = always that many. Each part needs about 1 GB of memory. |
| **Start encodes only between (hours)** | For example 22 – 7. Empty = any time. A running encode is always finished. |
| **Measure VMAF on 5 samples after the encode** | Part of the check after every encode (on by default). |
| **Remove a film's temporary files when it is encoded without warnings** | On by default. Removes the film's test segments and compare frames (often 100–600 MB per film) once it is encoded cleanly; a film with warnings keeps them for a look. |

**GoPro clips** have their own settings (see [GoPro clips](gopro-clips.md)): **Encoders to try** (AV1 only by default), **Speed**
(the x265 preset with the AV1 preset it stands for — **slow (AV1 preset 4)** by default; **medium (AV1 preset 6)** is about 1.6
times faster for a slightly bigger file) and **Required saving (%)** — a clip that does not get at least this much smaller has its
video copied into the MKV unchanged.

## Capture

How Kinorascope picks and prepares the frames it measures and, with Claude, shows to the AI.

| Option | What it does |
|---|---|
| **Timeline start (%)** / **Timeline end (%)** | Frames are taken from this part of a film (8 % to 92 % by default), so opening titles and end credits are skipped. |
| **Black-frame threshold (mean luma)** | A frame darker than this on average may count as black and is replaced by another one (20 by default). |
| **Black frame only if no pixel is brighter than** | A dark frame with bright details (a night scene with lights) is kept: it counts as black only when no pixel is brighter than this (80 by default). |
| **Retries per rejected frame** | How many other moments are tried when a frame is rejected (3 by default). |
| **Max long edge of AI images (px)** | Frames sent to Claude are scaled down to this size (1280 by default). |
| **Native 1:1 crop for 1080p/2160p** | Also sends unscaled pieces of an HD or 4K film's frames, so fine detail is judged at its real size (on by default). |
| **Native crop size (px)** | The size of each piece (1024 by default). |
| **Native crops per film** | How many pieces (3 by default, 1–5): one from each of the sharpest frames, where that frame shows the most detail. A film analysed with fewer pieces gets the missing ones the next time it is sent to Claude — its frames stay. More pieces judge the detail more surely and use more of your usage per verdict. |
| **Thumbnail width (px)** | The width of the small pictures in the lists (320 by default). |

## Claude & quota

Claude is **optional**: it needs your own Anthropic API key (or, in the Full edition, your own Claude Code installation, signed
in, with your Claude plan's usage limits) and your agreement to send frames to Claude. Without it Kinorascope catalogues, scores
(from its own technical analysis), checks and re-encodes as usual — only the AI verdict on the frames needs it. See
[Claude usage](claude-usage.md).

**Claude and its models** — the rows marked *(Full edition)* are about Claude Code and are shown only in the Full edition.

| Option | What it does |
|---|---|
| **Status** *(Full edition)* | Whether Claude Code is connected, for example *Connected — Claude Code …, signed in (…)*, or why not (not found, not signed in, not turned on). **Check again** checks it after you installed or signed in. |
| **Sending frames to Claude** | *On — you agreed on …* or *Off — nothing is sent to Claude.* **Turn on Claude…** shows the question with everything that is sent; **Turn off Claude** asks first (*Turn off Claude?*), then stops every call to Claude (verdicts already stored stay). Takes effect at once, without **Save**. In the Full edition, signing out of Claude Code turns it off too, and the next sign-in asks again. |
| **claude.exe path** *(Full edition)* | Leave empty to find Claude Code automatically; type a path to use a particular copy. |
| **Default model** | The model that judges the frames (*sonnet* by default) — in every library whose model is *Default* on the [Libraries](libraries.md) page; a library can choose its own model there. |
| **Precise / second-opinion model** | The model asked for a second look (*opus* by default). With precise mode — an option of an [analysis job](analysis.md) — it re-checks every screen-recording verdict and every verdict less sure than the threshold below. |
| **Effort** | How much effort the model spends (*low*, *medium*, *high*; *low* by default). |
| **Parallel workers** | How many titles are sent to Claude at once (1 by default). |
| **Timeout per call (s)** | How long one call may take (180 by default). |
| **Send title and year with the frames** | Whether the title and year go to Claude together with the frames (on by default). |
| **Precise mode: re-check below confidence** | In precise mode, a verdict less sure than this (0.45 by default) gets the second opinion. |
| **Image transport** *(Full edition)* | How the frames are handed to Claude Code: **In the message (default)** or **As files Claude Code reads**. Leave the default unless asked otherwise. |
| **Check Claude CLI** *(Full edition)* | Runs a short self-test and shows *Available*, the *Path* where Claude Code was found, its *Version*, whether it is *Signed in* and the *Self-test* result. |

**Anthropic API — your own key** — Claude through your own Anthropic API key: Anthropic charges your API account per call (roughly a
cent for an SD film and two for an HD one with Sonnet — an estimate, the real cost varies), and Kinorascope never goes over the limits you
set here.

| Option | What it does |
|---|---|
| **API key** | Your key from the Anthropic Console (*API keys*). Type or paste it; it is stored when you click **Save**, encrypted so that only your Windows account can read it. The eye button shows or hides it. **Test key** asks Anthropic for its list of models, which costs nothing. **Remove key** removes it when you click **Save**. |
| **Limits in** | **US dollars** or **Tokens**. |
| **Daily limit**, **Monthly limit** | The most the API may use in a day and in a month of this PC's calendar ($5 and $20, or 2,500,000 and 10,000,000 tokens, by default). A call is made only when the most it could use still fits within both. |

Below them the card says what was used, for example *Used today: $0.42 of $5.00 · this month: $3.10 of $20.00 · 12 calls today, 85
this month*. The models, the effort and the other options above are the same for the API and Claude Code. In the Full edition the
rows about Claude Code and the **Quota guard** below are shown too; which way answers first is set in
[Settings → Online services](#online-services) (the API by default).

<!-- screenshot: settings-claude-api.png | Settings → Claude & quota in the Store edition: the card Claude and its models (Sending frames to Claude on, the default model with its hint — the model of every library set to Default —, the precise model, the effort, the workers, the timeout, title and year, the precise mode) and the card Anthropic API — your own key with a key stored, Limits in US dollars, Daily limit 5 and Monthly limit 20, and the line with what was used today and this month -->

**Quota guard** (Claude Code, Full edition) — the usage limits are shared with your own Claude use; these ceilings keep room for it.

| Option | What it does |
|---|---|
| **Pause at 5-hour utilization (%)** | AI work pauses when the five-hour window reaches this share (70 by default). |
| **Pause at weekly utilization (%)** | AI work pauses when the week reaches this share (80 by default). |
| **Resume delay after reset (min)** | How long it waits after a window resets before it goes on (2 by default). |

## Online services

The tab starts with **Services**: a switch for every online service the app can use, with what it is used for and what it sends;
in the Full edition **Which service answers first** when several services know the same thing; and **What works with these
services** — each feature with *Works* or *Off — turn on …*. A switch and a new order count when you click **Save**; a service
turned off keeps what it found. See [Online services](online-services.md).

Below them come the options. **Film ids from Plex** is in both editions; the TMDB rows, the note on how long TMDB data is kept and
the TMDB logo are only in the Full edition, where TMDB (The Movie Database) supplies episode lists for [Completeness](completeness.md),
the film collections for [Film series](film-series.md) and running times:

| Option | What it does |
|---|---|
| **TMDB API key** | Your own API key or *API Read Access Token* from themoviedb.org → *Settings → API*. Type or paste it; it is stored when you click **Save**, encrypted so that only your Windows account can read it. The eye button shows or hides it. **Test** tries the typed key (or the stored one) with one small call. **Remove key** removes it when you click **Save**. The line below says *A key is stored.*, *No key stored.*, *The new key is stored when you click Save.* or *The key will be removed when you click Save.* |
| **Language of names** | The TMDB language code for show and episode names, for example `en-US`. |
| **Film ids from Plex** | Turn **Plex Media Server** on under **Services** (it is off by default). When Plex Media Server runs on this PC, Kinorascope then reads its library database directly and read-only (it never changes it) and takes each film's TMDB and IMDb ids by its file path: with them the films' running times can be found on Wikidata, and in the Full edition the film series check needs no search for the film. Reading the database is not supported by Plex: a Plex update can change it so that nothing is found, and the check then goes on as without Plex. Your own decisions always win. The box holds the database path; leave it empty to find it automatically (*Plex database — empty: found automatically*). **Test** reads it and says what it found, for example *Read …: 5,900 film files, 5,850 with a TMDB id.*, or that it was not found. |

Only titles, years and ids are sent to TMDB. TVmaze and Wikidata need no options: they are switched on and off under **Services**.

**How long TMDB data is kept.** Below the options the tab says: *TMDB data is kept for less than six months: after five and a half
months it is refreshed automatically in the background, with your key. When that is not possible — no key, TMDB cannot be reached, or the show or film is
no longer on TMDB — it is tried again for up to 14 days (never past six months), then that show's or film's TMDB data is removed. Your links, ignores and choices
stay; the show or film then needs a new check.* There is nothing to set: TMDB's terms allow keeping its data for six months at most.
Removing the key does not remove TMDB data at once — it goes when it can no longer be refreshed. See
[Completeness](completeness.md#how-long-tmdb-data-is-kept) and [Film series](film-series.md#how-long-tmdb-data-is-kept).

The tab ends with the TMDB logo and the notice *This product uses TMDB and the TMDB APIs but is not endorsed, certified, or otherwise
approved by TMDB.*

<!-- screenshot: settings-online-services.png | The Online services tab in the Store edition: the switches of Anthropic API, TVmaze and Wikidata (on) and Plex Media Server (off by default), each with what it is used for and what it sends, What works with these services (Length of films off until Plex Media Server is on), and the start of Film ids from Plex -->

## Scoring

| Option | What it does |
|---|---|
| **Screen-recording confidence threshold** | How sure the AI verdict must be (0.6 by default) before a screen-recording, preview-copy or VHS verdict caps the score. |
| **Tier lower bounds (tenths): Bad, Poor, Standard, Good, Excellent** | Where each [tier](glossary.md#score-and-tier) starts, in tenths of a point (`20, 40, 55, 70, 85` by default: Bad from 2.0, Excellent from 8.5). |
| **Rescore all libraries** | Recomputes every final score from the stored measurements — no file access, no AI calls. |

The score weights are set per library on the [Libraries](libraries.md) page.

## Storage

The **Storage** tab shows what the data folder holds and cleans it up. Nothing here touches your libraries; analysis records stay as
history.

A note at the top says what an uninstall keeps: *Uninstalling Kinorascope keeps the data folder: the catalogue, the frames, the logs and
the downloaded tools stay where they are. Remove the folder yourself when you no longer need it (Open data folder shows it).* See
[Uninstalling](getting-started.md#uninstalling).

The table lists per library the size of its **Frames**, the number of **Superseded analyses** (older analyses replaced by a new one,
for example when an analysis job captured new frames or a file changed — a re-roll deletes the earlier ones instead) and of **Missing items** (catalogue entries whose files are gone). Below it, the
totals and the line *Temporary files: … · … can be removed*.

| Button | What it does |
|---|---|
| **Refresh** | Counts again. |
| **Purge frames of superseded analyses** | Deletes the frame images of superseded analyses; the analysis records and their measurements stay. It asks first and names how many analyses lose their frames (**Purge** / **Cancel**); with none it only says there is nothing to purge. |
| **Remove missing items** | Shows the exact list of catalogue entries whose files are gone and removes only those, with their analyses, frames and bitrate graphs, after you confirm — the same as on the [Libraries](libraries.md) page. |
| **Clean temporary files…** | Shows the exact list of the app's temporary files that may go (each with its kind, size and why) and removes only those after you confirm. Nothing still in use is listed: the kept parts of an encode that continues, the test segments of a waiting film, anything written to in the last hour. |
| **Open data folder** | Shows the data folder in Explorer. |

**Bitrate & sound graphs** (see [Bitrate](bitrate.md)):

| Option | What it does |
|---|---|
| **Keep for new measurements** | **Every second (small — about 30 KB per hour)** (the default) or **Every frame (about 0.25 MB per hour)**. Every second is enough to see the whole film; zooming into single frames then reads that range from the file. |
| **Measure every audio track (otherwise only the default track; the others on request in the graph)** | Off by default. |
| **Measure the original and the encode when an encode finishes** | On by default. |
| **Measure the new and replaced films and episodes after Sync libraries** | On by default. |
| **Remove unneeded graphs…** | Shows the exact list of graphs whose films are in no library any more, and second graphs of one file (an encode measured in the encode folder and again in its library), and removes only those after you confirm. Graphs of a replaced original, an earlier file and an encode stay while the film is in a library. |

The line above the button shows how many graphs there are, their size, and how many may go.

<!-- screenshot: settings-storage.png | The Storage tab: the frames of the libraries Movies, Movies HD and Series in a table, the totals and temporary files lines, the five buttons, and the Bitrate & sound graphs section with its choice, three ticks and Remove unneeded graphs… -->

## Good to know

- Every removal in **Storage** and **Media tools** asks first, and the lists show exactly what will go; your libraries are never
  touched.
- Your Anthropic API key and, in the Full edition, the TMDB key are never stored as plain text. Another Windows account on the same PC
  cannot read them.
