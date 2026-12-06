# Getting started

This page takes you from downloading Kinorascope to your first scanned library: installing the app, choosing its data folder,
getting the helper tools it needs, adding a library, connecting the optional services, and a short tour of the window.

## What you need

- Windows 10 (version 2004 or later) or Windows 11, 64-bit.
- **FFmpeg and FFprobe** — free tools that Kinorascope uses to read your video files. You can download them from inside the app
  (see [Get FFmpeg and FFprobe](#get-ffmpeg-and-ffprobe) below).
- **MKVToolNix** — only if you want to re-encode films. It can be downloaded from inside the app too.
- Optional: for the AI verdict on frames, your own **Anthropic API key** (charged to your API account, never above the limits you
  set) or, in the Full edition, your own **Claude Code** installation with your Claude plan's usage limits; **Plex Media Server** (so
  the Health page can check the running times of films — off until you turn it on); in the Full edition, your own **TMDB API key**
  (missing episodes and film series). Kinorascope works without all of them.

## Install Kinorascope

Kinorascope comes from the **Microsoft Store**: open [Kinorascope in the Microsoft Store](https://apps.microsoft.com/detail/9N91VZ0GXMH9)
and choose **Get**, then start it from the Start menu; it needs no separate .NET runtime.

**Updates** come through the Microsoft Store as well. An update keeps your data folder and your settings, so the new version opens your
catalogue as it was.

**Only one copy runs at a time.** If you start Kinorascope while it is already running — for example hidden in the notification
area — the running copy simply shows its window again.

## The first start: choose the data folder

Kinorascope keeps everything it creates in one folder of its own, the [data folder](glossary.md#data-folder): the catalogue, the
captured frames, the settings, the logs, exports, downloaded helper tools and temporary work files. It never stores anything inside
your libraries.

At the first start a dialog asks **Where should Kinorascope keep its data?** It proposes a `Kinorascope` folder in your
`Documents` folder and tells you that the data folder takes a few GB for a large library.

<!-- screenshot: getting-started-data-folder.png | The first-start dialog "Where should Kinorascope keep its data?" with the proposed Documents\Kinorascope folder and its three buttons -->

| Button | What it does |
|---|---|
| **Use the proposed folder** | Uses the proposed folder in `Documents`. |
| **Choose folder** | Opens a folder picker so you can choose another place, for example `D:\KinorascopeData`. If you pick an existing Kinorascope data folder, it is used as it is — your earlier catalogue and settings come back. A folder inside your `AppData` folder is refused (*Choose another folder*): the helper tools Kinorascope starts would not see the files it writes there. |
| **Close** | Ends Kinorascope without choosing; the question comes back at the next start. |

Choose a drive with some free space. The frames of a large library and the temporary files of re-encoding can take several GB.

**If the data folder's drive is missing** at a later start (an external disk that is not connected, for example), Kinorascope does
not silently start with an empty catalogue. It shows **Data folder not available** with **Choose folder** (use another folder),
**Retry** (try again after you connect the drive) and **Close**.

You can see the current data folder on the **About** page and in [Settings → General](settings.md#general). To move it later, see
[Troubleshooting](troubleshooting.md#move-the-data-folder).

## Get FFmpeg and FFprobe

Kinorascope needs **FFmpeg** and **FFprobe** for almost everything: reading a file's technical facts during a scan, capturing
frames, checking file health, measuring bitrate and encoding. **Get them before you scan your first library**: without FFprobe a
scan only lists the files and says how many it could not read; the next scan reads them (see
[Troubleshooting](troubleshooting.md#ffmpeg-or-ffprobe-not-found)).

The easiest way is to let Kinorascope download them:

1. Open **Settings → Media tools**.
2. Under **Helper tools of the encoder**, find the row **FFmpeg / FFprobe**. If it says **Not found**, click **Download…**.
3. The app looks up the tool at the official source and shows a dialog **Download a helper tool** with the version, where the file
   comes from, its size and whether the publisher's checksum is checked. Click **Download**. For FFmpeg it offers the newest release of
   the version this version of Kinorascope was tested with; if a newer FFmpeg exists, the row also says so — see
   [Settings → Media tools](settings.md#helper-tools-of-the-encoder).
4. When it is done, the status line says the tool is ready and where it is.

The download is unpacked into the `tools` folder inside your data folder. Nothing is installed system-wide and nothing else on your
PC is changed. A later click on **Download newer…** adds a newer version next to the old one; the newest one is used.

**Encoding needs FFmpeg 9 or newer.** FFmpeg 8 plays the AAC sound of an MP4 film about 43 ms late in the encode. If the FFmpeg
Kinorascope finds is older — for example one you installed earlier — scans, checks and graphs still work with it, and **Start queue**
offers to download a newer one first (see [Encode](encode.md#ffmpeg-too-old-to-encode-with)).

**For re-encoding** you also need **MKVToolNix (mkvmerge, mkvpropedit)** — download it from the same list, or install it yourself;
Kinorascope finds it in its usual installation folder in Program Files. If its publisher no longer offers the file Kinorascope
downloads, the app says so and opens the official MKVToolNix download page instead: install it from there, then click **Refresh** (or
enter its folder as **MKVToolNix folder**).

If you prefer to install FFmpeg yourself (for example with winget), Kinorascope finds it on your `PATH`. You can also type the full
path into **ffmpeg.exe path** and **ffprobe.exe path** on the same tab. All the options are described in
[Settings → Media tools](settings.md#media-tools).

<!-- screenshot: getting-started-media-tools.png | Settings → Media tools: FFmpeg / FFprobe and MKVToolNix found in the tools folder with Download newer…, dovi_tool and hdr10plus_tool "Not found" with their Download… buttons -->

## Add your first library

A library is one folder of films or one folder of series. Kinorascope only reads it.

1. Open **Libraries** in the navigation rail.
2. Click **Add library**.
3. Next to **Folder**, click **Browse…** and pick the folder, for example `D:\Movies`.
4. Check the **Name** (the folder's name is filled in) and choose its **Kind**: **Movies** or **Series**. Choose its
   **Scoring profile**: **SD-oriented** for older, standard-definition copies (the AI verdict counts most) or **HD-oriented** for HD
   and 4K files (resolution and HDR weigh more).
5. Click **Add**, then **Scan** on the new library's card.

The scan lists every film or episode and reads its technical facts. After that the titles appear in the [Catalog](catalog.md), and
you can analyse them. Everything about libraries — scanning, *Sync libraries*, settings per library — is on the
[Libraries](libraries.md) page.

<!-- screenshot: getting-started-add-library.png | The Libraries page with the "Add library" form open: folder D:\Movies, name "Movies", kind Movies -->

## Optional: Claude for the AI verdict

Kinorascope rates every title by its own measurements. If you want a second, visual judgement, it can ask **Claude** to look at a
few frames of each title and say what kind of copy it is (recorded off a cinema screen, a TV recording, a Blu-ray …) and what defects it
sees. There are two ways to Claude: **your own Anthropic API key** (both editions — Anthropic charges your API account per
call, roughly a cent for an SD film and two for an HD one — an estimate, the real cost varies — and never above the limits you
set), or, in the Full edition, **your own Claude Code installation** with your Claude plan's usage limits. With both, the API
answers first unless you move Claude Code up in [Settings → Online services](settings.md#online-services).

**Setting it up with an API key:** create a key in the Anthropic Console (*API keys*), paste it into **Settings → Claude & quota → API
key**, click **Test key** (it costs nothing), set the daily and monthly limits and click **Save**. Kinorascope then asks **Send frames to
Claude?** as below.

**Setting it up with Claude Code (the Full edition):**

1. Install Claude Code on this PC — either the Claude Code command-line tool or the Claude Code extension for VS Code.
2. Sign in to Claude Code with your Claude account — for example open a terminal, run `claude` and follow its sign-in.
3. Start Kinorascope (or, if it is running, open **Settings → Claude & quota** and click **Check again**).
4. Kinorascope asks **Send frames to Claude?** — it lists what is sent (up to five still frames of a title, its technical facts and,
   unless you turn it off, its title and year), that it goes to Anthropic and that it uses your plan's usage limits. Click
   **Turn on Claude**. Nothing is sent to Claude before you agree.

<!-- screenshot: getting-started-claude-consent.png | The question Send frames to Claude? in the Store edition: what Kinorascope sends through your own Anthropic API key (up to five still frames of the film, its technical facts, its title and year unless you turn that off), that every assessment is charged to your Anthropic API account, never above the limits you set, and the buttons Turn on Claude and Not now -->

**Not now** keeps Claude off, and Kinorascope does not ask again by itself; **Settings → Claude & quota → Turn on Claude…** asks
at any time, and **Turn off Claude** stops it again. Signing out of Claude Code turns Claude off too: after the next sign-in Kinorascope
asks again.

**How Kinorascope finds Claude Code.** It looks for `claude.exe` in this order:

1. the path you typed into **claude.exe path** in **Settings → Claude & quota** (leave it empty for automatic discovery);
2. the Claude Code extension for VS Code (the newest installed version);
3. the `.local\bin` folder in your user profile;
4. the folders on your `PATH`.

**What it checks.** At every start, in the background, Kinorascope asks Claude Code for its version and whether it is signed in. This
makes no request to the AI model, so it uses none of your usage limits. Until this check has finished, Claude counts as not connected.
The check runs again when you click **Check again** and after you change the path.
[Settings → Claude & quota](settings.md#claude--quota) shows the result, for example *Connected — Claude Code …, signed in (…)*, or
what is missing: Claude Code was not found, it is installed but not signed in, or it is signed in but you have not turned Claude on.

**When Claude is not connected or not turned on**, Kinorascope hides the **Claude usage** page and greys out actions such as
**Assess with Claude**. The usage widget in the rail and the quota card on the dashboard appear only with Claude Code, never with an
API key alone. Everything else works: titles are scored from the technical analysis. See [Claude usage](claude-usage.md) for what the
AI assessment uses and how Kinorascope stays within your limits.

## Optional: TVmaze, Wikidata, TMDB and Plex

Which feature uses which service, and how to turn each on or off, is on the [Online services](online-services.md) page.

- **TVmaze** — the [Completeness](completeness.md) page (missing episodes) and the length of episodes on [Health](health.md) compare
  your series with TVmaze. It needs no account or key and is on from the start; only show titles, years and ids are sent.
- **Wikidata** — the length of films on [Health](health.md) comes from Wikidata, found by the films' ids from Plex (below). No account or
  key; only the ids are sent.
- **TMDB** (the Full edition) — the [Completeness](completeness.md) page and the [Film series](film-series.md) page (missing parts of
  a film series) can compare your libraries with TMDB, an online film and TV database. It needs your own API key: create one on
  themoviedb.org under **Settings → API**, then paste the key (or the API Read Access Token) into **Settings → Online services →
  TMDB API key**, click **Test** and then **Save**. The key is stored encrypted for your Windows user, and only show and film titles,
  years and ids are sent to TMDB.
- **Plex** — if you use Plex Media Server on this PC, Kinorascope can read from Plex's library database which film each of your files
  is, so the running times of films on [Health](health.md) can be found by their ids (through Wikidata) and, in the Full edition, the
  film series check needs fewer TMDB searches. It is off until you turn on **Use the film ids of my Plex Media Server** in
  **Settings → Online services**. The database is found automatically (or you enter its path) and is only read, never changed. Reading
  it directly is not supported by Plex, so a Plex update can stop it from working; the length check of films then finds nothing (in the
  Full edition it and the film series check search TMDB as without Plex).

The key and the Plex option are described in [Settings → Online services](settings.md#online-services), the Claude options in
[Settings → Claude & quota](settings.md#claude--quota).

## A tour of the window

<!-- screenshot: getting-started-window.png | The main window in the Store edition: the navigation rail on the left with every page, Settings, About and the theme button at its foot, and the Dashboard on the right (the Full edition adds Film series to the rail and, with Claude Code, the Claude subscription box) -->

### The navigation rail

The rail on the left opens the pages:

| Page | What it is for |
|---|---|
| [Dashboard](dashboard.md) | Your collection at a glance, in cards you arrange yourself, and report exports. |
| [Catalog](catalog.md) | Every film and episode with its scores, filters, search, actions and CSV export. |
| [Review](review.md) | Go through the suspect copies with large frames and record your decision with one key. |
| [Analysis](analysis.md) | Unattended analysis jobs that run in the background, pause and continue. |
| [Libraries](libraries.md) | Add and scan libraries, **Sync libraries**, settings per library, storage over time. |
| [Completeness](completeness.md) | Which seasons and episodes of your series are missing (TVmaze; in the Full edition also TMDB). |
| [Duplicates](duplicates.md) | Films and episodes you have more than once, and which copy is worth keeping. |
| [Film series](film-series.md) | Which films of a film series you do not have (TMDB — the Full edition only). |
| [Health](health.md) | Unfinished downloads, cut-off files, missing indexes, damaged pictures and silent sound. |
| [Bitrate](bitrate.md) | The bitrate and the loudness of a film or an episode from the first to the last frame. |
| [Encode](encode.md) | Re-encode films to H.265 or AV1 into your encode folder. |
| [Claude usage](claude-usage.md) | What the AI assessment uses — your API key's spending against its limits or, in the Full edition, your Claude plan's usage limits; shown only while Claude is connected. |
| [Settings](settings.md) | Every option, the helper tools and the storage of the data folder (at the foot of the rail). |
| [About](about.md) | The version, the data folder, what the app does and the notices (at the foot of the rail). |

Each title opens on its own [film page](film-page.md) with its frames, scores and technical facts. Pages keep themselves current: when
the data changes — after a sync, when a job ends — the page you are looking at reloads, and the others reload when you open them.

### The theme button

Below **Settings** and **About** is a button that switches between the light and the dark theme with one click. It shows the theme it
switches to: **Dark theme** (with a moon) or **Light theme** (with a sun). In **Settings → General → Theme** you can also choose
**Follow Windows**, which changes along with Windows' own light or dark app mode.

### The Claude usage widget

In the Full edition, while Claude Code is connected and turned on, the foot of the rail shows a small box **Claude subscription**
with two bars (with an API key alone there is no box — the [Claude usage](claude-usage.md) page shows what the key used):

- **5h** — how much of the current five-hour window of your Claude plan is used, and when it resets;
- **Week** — the same for the weekly window.

A bar turns from green to amber and red as the use approaches the limit Kinorascope keeps to (set in
[Settings → Claude & quota](settings.md#claude--quota)).
When Kinorascope pauses its AI work to stay below that limit, the box says *AI paused until …* with the time. Before the first Claude
call it shows *Quota unknown — no Claude call yet*. Hover over the box for the details. See [Usage limits](glossary.md#usage-limits).

<!-- screenshot: getting-started-usage-widget.png | The foot of the navigation rail in the Full edition with Claude Code: the theme button, named after the theme it switches to, and the Claude subscription box with the 5h bar at 0 % and the Week bar at 34 % with its reset time -->

### Toasts

Short messages appear in the bottom-right corner of the window — green for success, amber for warnings, red for errors, blue for
information. They disappear by themselves after a few seconds (error messages stay a little longer); click one to close it at once.

### The tray icon

Kinorascope has an icon in the Windows notification area (the tray). Rest the pointer on it to see a panel of what is running now —
an encode, *Analyse & suggest*, an analysis job, a library sync, a check, a download … with the film, the progress and the time left —
or *Nothing is running.* The usage of your Claude plan (Claude Code, the Full edition) appears only while Claude is being
asked. Click the icon, or right-click it and choose **Open Kinorascope**, to show the window. **Exit (stops a running job; it
resumes at the next start)** ends the app.

**Closing the window.** With **Keep running in the notification area when the window is closed** turned on in
[Settings → General](settings.md#general) (the default), closing the window only hides it: an analysis job, an encode or *Analyse &
suggest* keep running in the background. Use **Exit** in the tray menu to really quit. With the setting off, closing the window ends
the app.

**When you quit during an encode or *Analyse & suggest*,** Kinorascope asks first:

- **An encode is running** — it names the film, how far it is and the time left, and what happens if you close: usually the finished
  parts are kept and the encode continues from there when you start the queue again; some films can only be encoded in one piece and
  start again from the beginning. Choose **Keep encoding in the tray**, **Close Kinorascope** or **Cancel**.
- **Analyse & suggest is running** — closing stops the analysis; the suggestions already made are kept with their films. Choose
  **Keep it running in the tray**, **Close Kinorascope** or **Cancel**.

An analysis job does not ask: it pauses when the app ends and continues at the next start. When Windows shuts down or you sign out,
Kinorascope closes without asking.

## Uninstalling

Uninstall Kinorascope like any app from the Microsoft Store: **Start → right-click Kinorascope → Uninstall**, or **Windows Settings →
Apps → Installed apps**. Close it first (right-click the tray icon → **Exit (stops a running job; it resumes at the next start)**).

**Your data folder stays.** Windows removes the app, but not the data folder you chose at the first start: the catalogue, the frames,
the logs, the exports and the downloaded helper tools are still there. That is on purpose — if you install Kinorascope again, choose
the same folder at the first start (**Choose folder**) and your catalogue and settings come back. When you no longer need it:

1. Before uninstalling, you can free the downloaded tools with **Settings → Media tools → Remove downloaded tools…** (see
   [Settings](settings.md#helper-tools-of-the-encoder)), and see the folder with **Settings → Storage → Open data folder**.
2. After uninstalling, delete the data folder yourself in Explorer.

The small file that remembers where your data folder is lives in the app's own Windows folder and is removed with the app. Your
libraries are never touched — neither by the app nor by uninstalling it.

## Where to go next

- [Libraries](libraries.md) — scan your libraries and keep them in sync.
- [Analysis](analysis.md) — analyse a whole library unattended.
- [Catalog](catalog.md) — find the titles with the lowest scores.
- [Review](review.md) — decide what to replace.
- [Film page](film-page.md) — how the score is put together.
- [Troubleshooting](troubleshooting.md) — when something does not work.
