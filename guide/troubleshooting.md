# Troubleshooting

This page helps when something does not work as expected: where Kinorascope writes its logs, what its data folder holds, the most
common problems and their fixes, how to move the data folder and how to report a bug.

## Where the logs are

Kinorascope writes its logs into the `logs` folder inside your [data folder](glossary.md#data-folder). Open it with
**Settings → General → Open log folder**.

| File | What it holds |
|---|---|
| `kinorascope-<date>.log` | Everything the app did that day, at the chosen log level. |
| `errors-<date>.log` | Only the warnings and errors of that day — the quickest place to look first. |
| `encodes\…` | One log per re-encode, with the full output of the encoder. |

**Log level** (in [Settings → General](settings.md#general)) sets how much is written: **Trace**, **Debug**, **Info** (the default),
**Warn**, **Error** or **Fatal**. It takes effect when you click **Save**. To track down a problem, set it to **Debug**, repeat what
went wrong, and set it back to **Info** afterwards — the more detailed levels write large files.

<!-- screenshot: troubleshooting-general.png | Settings → General: the data folder with its Change… button, Log level Info with Open log folder, the notification-area switch and the Theme choice -->

## What the data folder holds

Everything Kinorascope creates lives in the data folder you chose at the first start. Your libraries are never used for this.

| In the data folder | What it is |
|---|---|
| `catalog.db3` | The catalogue: your libraries, every title and file, the analyses and scores, your decisions, the analysis jobs, the encode queue and history, the bitrate graphs, the storage history and the record of Claude calls. While the app runs, two companion files `catalog.db3-wal` and `catalog.db3-shm` belong to it. |
| `settings.json` | Your settings. A TMDB key in it is encrypted for your Windows user. |
| `frames` | The captured frames and their thumbnails. |
| `logs` | The log files (see above). |
| `exports` | The CSV and HTML files written by the export buttons, each in its own folder named with the date and time. |
| `temp` | Work files: parts of an encode that continues later, test segments, compare pictures, the samples of *Analyse & suggest*, bitrate measurements and downloads in progress. |
| `tools` | Helper tools downloaded from **Settings → Media tools**, each version in its own folder. |
| `cli-cwd` | The working folder in which Claude Code is started. |

One small file lives outside the data folder: `bootstrap.json` remembers where the data folder is. The app reads it as
`%LOCALAPPDATA%\Kinorascope\bootstrap.json`; for the Microsoft Store app Windows keeps it in the app's own folder (under
`%LOCALAPPDATA%\Packages`) and removes it when you uninstall the app. The data folder itself stays after an uninstall — see
[Uninstalling](getting-started.md#uninstalling).

Do not change or delete files in the data folder while Kinorascope runs. To see how much space it uses and to clean it up, use
[Settings → Storage](settings.md#storage): every clean-up there shows the exact list of what will be removed and asks first.

## FFmpeg or FFprobe not found

**Signs:** in **Settings → Media tools** the FFmpeg rows say **Not found**; a scan reports probe errors; the **Technical** tab of a
film page shows **Probe error** with *ffprobe.exe was not found (PATH or Settings → Media tools).*; capturing frames fails with a
similar message about `ffmpeg.exe`.

**What to do:**

1. Open [Settings → Media tools](settings.md#media-tools) and click **Download…** in the row **FFmpeg / FFprobe** (see
   [Getting started](getting-started.md#get-ffmpeg-and-ffprobe)).
2. If you typed a path into **ffmpeg.exe path** or **ffprobe.exe path**, check that the file is still there. A path that is set but
   wrong is not replaced by a search elsewhere — correct it, or clear the field to let Kinorascope find the tools itself.
3. If you installed FFmpeg yourself (for example with winget) while Kinorascope was running, restart Kinorascope: it reads the
   `PATH` when it starts.

**Files scanned while FFprobe was missing** are not marked as broken: the scan stops reading them and says *FFprobe was not found, so
… files were not read.* Once FFprobe is there, the next **Scan** or **Sync libraries** reads them.

**Re-encoding** also needs **MKVToolNix**; the [Encode](encode.md) page cannot put an encode together without it. It is in the same
list in **Settings → Media tools**. If **Download…** opens the dialog **Install MKVToolNix yourself**, the publisher no longer offers the
file Kinorascope downloads: install MKVToolNix from the official page the dialog opens, then click **Refresh** (or enter its folder as
**MKVToolNix folder** and click **Save**).

## Claude is not connected

[Settings → Claude & quota](settings.md#claude--quota) shows the state of the connection and what is missing:

| Status | What to do |
|---|---|
| *Not connected — the Claude Code CLI was not found.* | Install Claude Code, or type the full path of `claude.exe` into **claude.exe path**, then click **Check again**. Kinorascope looks for a file named `claude.exe` — see [how it finds Claude Code](getting-started.md#optional-claude-for-the-ai-verdict). An installation through npm has only a `claude.cmd` and is not found: install Claude Code with Anthropic's installer for Windows instead. |
| *Not connected — Claude Code … is installed but not signed in.* | Open a terminal, run `claude`, sign in, then click **Check again**. |
| *Not connected — the last call found Claude Code missing or signed out.* | It worked before, but a call failed — for example because the sign-in ran out. Sign in again and click **Check again**. |
| *Claude Code … is signed in — Claude is off until you turn it on below.* | You answered **Not now**, turned Claude off, or signed out and in again. Click **Turn on Claude…** in the row **Sending frames to Claude** and agree. |
| *Checking…* | The check at the start is still running; until it ends, Claude counts as not connected. |

<!-- screenshot: troubleshooting-claude-status.png | Settings → Claude & quota with the status "Not connected — Claude Code … is installed but not signed in." and the Check again button -->

**Check Claude CLI** (on the same tab) gives a detailed report: where `claude.exe` is, its version, whether and how it is signed in,
and a test call. The test call is a real, very small request to Claude, so it counts against your usage limits. If the report says
that Claude Code is signed in another way than with a Claude subscription, its calls may be billed — sign in with your Claude
account instead.

**What happens to running work:** an analysis job that finds Claude not connected skips the AI step (*AI skipped — Claude is not
connected*); those titles keep their score from the technical analysis, and you can assess them later. Everything that does not
need Claude keeps working.

## The Claude usage limit is reached — the job pauses

Your Claude plan allows a certain amount of use per five hours and per week (see [Usage limits](glossary.md#usage-limits)), and this
use is shared with your own work in Claude. Kinorascope checks the current use before every AI call and stops its AI work **before**
the limits run out — by default at 70 % of the five-hour window and at 80 % of the week, and it keeps its own share of the week
within an allowance.

When that happens:

- the analysis job shows **Paused (quota)** and *Paused by the quota guard*, with the time it resumes;
- a message *Job paused by the quota* appears, the usage widget in the rail says **AI paused until** and the time, and the tray
  tooltip says that the analysis waits for the Claude quota;
- meanwhile the job keeps capturing frames for the titles that still need them — that needs no Claude;
- after the window has reset, the job continues **by itself**. You do not need to do anything.

If you want Kinorascope to use more or less of your plan, change **Stop at 5-hour utilization (%)** and **Stop at weekly utilization
(%)** in [Settings → Claude & quota](settings.md#claude--quota). Leave room for your own use of Claude. **Assess with Claude** in the
Catalog or on a film page is held back in the same way while the limit is reached. The [Claude usage](claude-usage.md) page shows
what the AI assessment has used.

## TMDB key errors

The [Completeness](completeness.md) and [Film series](film-series.md) pages need your own TMDB API key.

- **No key:** the pages say *Enter your TMDB API key in Settings → Online data …*. Get a key on themoviedb.org under
  **Settings → API** and enter it in [Settings → Online data](settings.md#online-data). Both the API key and the API Read Access
  Token work.
- **Test the key:** click **Test** next to the key. *TMDB rejected the API key (HTTP 401).* means the key is wrong — copy it again,
  without spaces.
- **The key is not kept:** a new key is stored only when you click **Save** (*The new key is stored when you click Save.*).
- **Another Windows user or PC:** the key is stored encrypted for your Windows user. If you open the same data folder as another user
  or on another PC, the key cannot be read there — enter it again.
- **Temporary errors:** when TMDB is busy or the connection drops, Kinorascope waits and tries again a few times; a check that still
  fails can simply be run again later.

## The app is slow while analysing or encoding

Analysing and encoding are heavy work, and Kinorascope runs them in the background so that you can keep using the app.

- **Re-encoding uses most of the processor on purpose** — that is what makes it finish in reasonable time. Encodes run at below-normal
  priority, so your own programs stay responsive. In [Settings → Encode](settings.md#encode), **Leave processors free** keeps some
  processors for you, and **Parts of a film at once** sets how many parts of a film are encoded at the same time (0 lets the app
  decide). On the [Encode](encode.md) page you can **Pause** the queue and **Resume** it later, or let it **Stop after this one**.
- ***Analyse & suggest*** encodes short samples of a film, so it is as heavy as an encode while it runs. Running an analysis and an
  encode together makes both slower.
- **Analysis jobs** read each file around the frames they capture. **Concurrent reads per physical disk** in
  [Settings → Media tools](settings.md#media-tools) limits how many files are read from one disk at once (2 by default). You can
  **Pause** a job on the [Analysis](analysis.md) page and **Resume** it later.
- **While a re-encode or *Analyse & suggest* runs, the analysis job waits** and continues by itself afterwards. Its live log says
  so.
- **First checks take time:** the first [Health](health.md) check of all files can take a few hours, the first [Film
  series](film-series.md) check about half an hour. Both run in the background and can be cancelled.

## Move the data folder

Kinorascope can switch to another data folder, but it does not copy your data itself. To move the data folder, for example to a
bigger drive:

1. Open [Settings → General](settings.md#general) and click **Change…** next to **Data folder**. Choose the new folder, for example
   `D:\KinorascopeData`. It must not lie inside a library. Kinorascope says *Data folder changed to … Restart Kinorascope to use
   it.*
2. Quit Kinorascope: right-click the tray icon and choose **Exit (stops a running job; it resumes at the next start)**. If an encode
   or *Analyse & suggest* is running, Kinorascope asks first.
3. In Explorer, copy everything from the old data folder into the new one.
4. Start Kinorascope. It opens the new folder; a folder that already holds Kinorascope data is used as it is, so your catalogue,
   settings and frames are back.
5. When everything looks right, you can delete the old folder yourself — Kinorascope never deletes it.

If you skip step 3, Kinorascope starts with an empty catalogue in the new folder; your old data is still in the old folder, and you
can switch back the same way. If you open the data folder as another Windows user or on another PC, enter your TMDB key again.

**If the data folder's drive is missing** at a start, Kinorascope shows **Data folder not available** with **Choose folder**,
**Retry** and **Close**. **Choose folder** is also the way to point it to a data folder you have already moved yourself while the app
was closed.

## Report a bug

Bug reports and ideas are welcome on the **Issues** page of the Kinorascope project on GitHub. Please include:

- what you did, what you expected and what happened instead;
- the app's version — it is on the **About** page at the foot of the navigation rail;
- if you can, the lines of the log from the time it happened (`errors-<date>.log` and the matching part of `kinorascope-<date>.log`
  from the `logs` folder — see [Where the logs are](#where-the-logs-are)); for a problem with an encode, its log from
  `logs\encodes`;
- a screenshot, if it helps to show the problem.

**Before you attach a log, read through it:** logs contain file and folder paths and the titles of your films and series. Remove what
you do not want to share. Logs never contain your TMDB key.

For a security problem, please do not open a public issue — see the security policy (`SECURITY.md`) of the project.
