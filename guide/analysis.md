# Analysis

The Analysis page runs *jobs*: long, unattended analyses of many titles at once. A job works through its queue in the background,
never goes over your API spending limits or your Claude plan's usage limits — it pauses before them and continues by itself
afterwards — and survives closing the app. One job runs at a time; this page shows it live and keeps a history of the earlier
ones.

<!-- screenshot: analysis-overview.png | The Analysis page after the job "All libraries — analysis" has completed: the bars Capture & metrics (69 of 69), AI assessment (3 of 69) and Finished (69 done · 0 failed · 0 skipped), and the tabs Live log, Failed items and Job history -->

## What an analysis does

For each title in the queue Kinorascope:

1. **Reads the technical facts** of the file — resolution, [codec](glossary.md#codec), [bitrate](glossary.md#bitrate),
   [HDR](glossary.md#hdr) — if the library scan has not done so yet. They give the *technical score*.
2. **Captures frames.** It takes up to five frames (the library's **Frames per item**), spread over the film: the running time
   between 8 % and 92 % is cut into equal parts and one random moment is picked in each part. The same title gets the same
   positions every time. A black frame is not used; Kinorascope tries a few seconds later. HDR frames are
   [tonemapped](glossary.md#tonemapping) first, so HDR and ordinary titles are judged alike.
3. **Measures the frames**: how blocky and how blurred the picture is, whether the blacks are lifted (grey instead of black) and
   whether the contrast is flat — the typical marks of a camera recording in a cinema or a worn tape. This gives the *metrics
   score*. Technical and metrics score together give a provisional score.
4. **Asks Claude (optional).** When Claude is connected, the frames go to Claude through your own Anthropic API key or, in the Full
   edition, your own Claude Code installation — the first in the order of [Settings → Online services](settings.md#online-services)
   that can answer. Claude answers with its own score, the likely [source type](glossary.md#source-type) (screen recording, VHS,
   from DVD, Blu-ray …) and how sure it is. Without Claude this step is skipped and the title keeps its provisional score.
5. **Computes the final score** from the three parts with the library's score weights (see
   [Libraries](libraries.md#library-settings) and [Score and tier](glossary.md#score-and-tier)).

Which titles go to Claude is decided by each library's **AI mode** on the [Libraries](libraries.md) page: **All items**,
**Suspects only** (a technical score below 7.0, warning signs in the metrics, or a picture that already looks like a screen recording) or
**Off**. In series libraries usually only a sample of the episodes is analysed — see **Series sampling** below.

Frames and results are stored in the [data folder](glossary.md#data-folder). The library itself is only read.

## What you see

- **New job** (top right) opens the panel for a new job; the round arrow reloads the page.
- **The New job panel**: on the left what the job covers (name, scope, stages, options); on the right the **Pre-flight summary**
  and the buttons **Pre-flight check**, **Create (start later)**, **Create & start** and **Close**.
- **Current job**: the open job — or the last one — with its status badge, its buttons, notes and progress. Before your first job
  the card says how to create one.
- Three tabs at the bottom: **Live log**, **Failed items** and **Job history**.

## Common tasks

### Analyse whole libraries

1. Click **New job**.
2. Give it a **Name** (the suggestion is the library names plus "— analysis").
3. Under **Scope**, tick the libraries. Each line shows its items, how many are analysed and how many have an AI verdict. The
   first time, the SD-oriented libraries are ticked for you — that is where camera copies usually hide.
4. Choose the **Stages** and **Options** (see the table below).
5. Click **Pre-flight check** and read the summary on the right.
6. Click **Create & start**. Or click **Create (start later)**: the job then waits as *Pending* until you click **Resume**.

### Analyse titles chosen in the catalogue

1. On the [Catalog](catalog.md) page, filter the list or select titles.
2. Choose **Analyse filter as job…** or **Analyse selection as job…**. The New job panel opens with "N items chosen in the
   catalogue" as the scope.
3. Continue with the pre-flight check as above. **Use libraries instead** switches the scope back to libraries.

A hand-picked selection is analysed exactly as chosen. A filter is treated like a library: series sampling applies.

### Pause, continue or cancel a job

- **Pause** stops the job. Titles being worked on go back into the queue — a pause never counts as a failure.
- **Resume** continues a paused or pending job.
- **Cancel job** ends the job for good, after a question (see [Dialogs](#dialogs)).

### Try the failed titles again

**Retry failed** puts every failed title of the job back into the queue and starts the job. It also works on a completed job, as
long as no other job is open. Look at the **Failed items** tab first: a file that cannot be read may be damaged — the
[Health](health.md) page tells you more.

## Options of a new job

| Option | What it does |
|---|---|
| **Name** | The job's name in the monitor and the history. |
| **Scope** | The libraries to analyse, or the titles chosen in the catalogue. Only titles present on disk and already read by a scan count — scan or sync a new library first. |
| **Capture frames & metrics (probing is part of it)** | Captures and measures frames for titles that have none yet. |
| **AI assessment (library AI mode decides which items)** | Sends frames to Claude. Off and greyed out while Claude is not connected ([Settings → Claude & quota](settings.md#claude--quota)). |
| **Skip items that already have an AI verdict** | On by default. Titles Claude has already judged are not sent again — this saves your usage. A verdict from an earlier version of Kinorascope's question counts too: to ask again with the current one, use **Force re-analysis** or **Assess with Claude** on the [film page](film-page.md). |
| **Force re-analysis (new frames, even when frames exist)** | Captures new frames even for titles that have frames, and asks Claude again even when a verdict exists. The library's AI mode still decides which titles go to Claude. |
| **Precise mode — re-check screen-recording and low-confidence verdicts with the precise model (Settings → Claude & quota)** | A screen-recording verdict, or one Claude is not sure about, gets a second opinion from the more precise model (chosen in **Settings → Claude & quota**). Costs extra usage. |
| **Model** | **Library setting** uses each library's model; *sonnet* or *opus* sets one model for the whole job. |
| **Series sampling** | Which episodes of series libraries are analysed: **Library setting**, **Every episode**, **1 episode per season** or **1 episode per encode group per season**. An encode group is the episodes of one season with the same resolution, codec and a similar bitrate — usually one release, so one episode stands for all. Not shown for a hand-picked selection. |

You need at least one stage and at least one library; the panel says so in red otherwise. Changing the scope, a stage, one of the
two skip / force options or the sampling clears the pre-flight summary — run **Pre-flight check** again.

<!-- screenshot: analysis-new-job.png | The New job panel in the Store edition as it opens — Movies and Series ticked, both stages on, Skip items that already have an AI verdict on — and the Pre-flight summary: 1,163 titles in the queue (484 series episodes left out by sampling), 156 to capture, about 156 for Claude, Through the Anthropic API: about $2.25 at most, and an estimated 20 min -->

## The pre-flight summary

A job can only be created after a pre-flight check. It estimates the job before anything runs:

| Line | What it tells you |
|---|---|
| **Items in the queue** | How many titles the job will take, and how many series episodes sampling leaves out. |
| **Need capture** | How many titles still need frames, and roughly how much space their frames take in the data folder. |
| **AI candidates** | About how many titles go to Claude, and how many are skipped because they already have a verdict. This is decided again after the capture, because the new measurements can make a title a suspect. With the capture stage off, titles without frames are skipped. |
| **Quota estimate** | Through your API key: *Through the Anthropic API: about … at most — never above the daily and monthly limits in Settings → Claude & quota.* — an upper estimate from the tokens measured on real assessments; the limits themselves are never crossed. With Claude Code (the Full edition): how many five-hour windows the AI part needs below the pause ceiling, how many percentage points it adds to the weekly figure and how much is left below the weekly ceiling — plus whether the cost per title was *measured from real calls* or is still a *default estimate*. With both, both lines. See [Claude usage](claude-usage.md). |
| **Estimated duration** | A rough wall-clock time for capture and AI. When Claude Code answers first, it **includes** the waits for your Claude plan's usage limits (five hours between windows, or a week when what is left below the weekly ceiling is not enough); when the API answers first, it adds no waits — the API's daily and monthly limits are yours to set. |

If nothing in the scope can be analysed, the panel says "The scope contains no items to analyse."

The queue is ordered by the library's **Priority** (High first), then by how suspicious a title looks, then by the lowest
technical score — so likely camera copies come early.

## The live monitor

The **Current job** card shows:

- **Status**: *Pending*, *Running*, *Paused*, *Paused (quota)*, *Completed*, *Cancelled* or *Failed*.
- **Capture & metrics** — titles whose frames are captured, of all titles.
- **AI assessment** — titles with an AI verdict from this job. In a library that sends only suspects, this bar stays well below
  the end; that is normal.
- **Finished** — titles finished, of all, split into done, failed and skipped.
- **Throughput** — titles per minute for capture, AI and finished, over the last ten minutes.
- **ETA** — the time left at the current pace, **without** quota pauses ("measuring…" at the start).
- **Now assessing** — the title Claude is looking at.

Two notes can appear above the bars: **Paused by the quota guard** (see below) and **Reason** — why a job was paused, stopped by
an error or cancelled, or that it runs in another Kinorascope process.

Small messages in the corner tell you when a job starts, completes, pauses, waits for the quota, stops because of an error or is
cancelled. While the window is hidden, the notification-area panel shows the progress ("Analysis job · 120 of 480", the film and
the time left) and, with Claude Code, your Claude plan's usage while the job asks Claude.

## Live log, failed items and history

- **Live log** — the last 300 events since the app started, newest first: the time, a coloured icon (finished; flagged — a
  screen-recording suspect or a decoding problem; failed; job event), the title and what happened, for example the AI verdict and
  the final score.
- **Failed items** — up to 100 failed titles of the current job: **Item**, **Attempts**, **When** and **Outcome** (the error).
- **Job history** — the last 20 jobs: **Created**, **Job**, **Status**, **Progress** (finished of all · failed) and **Note**.

<!-- screenshot: analysis-history.png | The Job history tab with three demo jobs (Completed, Cancelled, Completed with 2 failed) -->

## Pausing before the Claude usage limit

Through your API key, Kinorascope adds the most a call could cost to what the key used today and this month before every call.
When the **Daily limit** or the **Monthly limit** would be crossed, the job pauses as it does for a Claude plan's limit (below):
*Paused (quota)* with the reason, for example *The Anthropic API's daily limit is reached.* It goes on by itself when the next day
or month of this PC's calendar begins; a raised limit takes effect when you click **Resume** (click **Pause** first while it
captures frames ahead). If Claude Code is on too, it answers meanwhile.

With Claude Code (the Full edition), the *quota guard* looks at your latest usage numbers before every Claude call (how they work:
[Claude usage](claude-usage.md)). When a limit is near, the job pauses:

- The status becomes *Paused (quota)* and the note **Paused by the quota guard** gives the reason and a countdown, for example
  "… — resumes automatically at 18:42 (in 2 h 5 min)."
- Meanwhile Kinorascope **captures frames ahead** for the titles that still need them — that uses no Claude usage. The note says
  so.
- When the time has come (the reset of the window plus a short delay, 2 minutes by default), Kinorascope makes one tiny Claude
  call to read fresh numbers ("checking the quota to resume…") and continues. If the limit is still too close, it waits for the
  next reset.

If you click **Pause** while the job waits for the quota, it becomes an ordinary pause: it no longer continues by itself.

<!-- screenshot: analysis-quota-pause.png | The Current job card in status "Paused (quota)" with the warning note "Paused by the quota guard", its countdown and the capture-ahead sentence -->

## Closing the app during a job

- With **Keep running in the notification area when the window is closed** ([Settings → General](settings.md#general), on by
  default), closing the window only hides it. The job goes on; use **Exit** in the notification-area menu to quit.
- When Kinorascope exits, the job stops cleanly: titles being worked on go back into the queue and the job keeps its state. At
  the next start it continues by itself within about half a minute (the log says "Resumed after a restart."). The same happens
  after a crash or a power cut — the queue is saved after every title.
- A paused job stays paused until you resume it. Closing the app does not ask anything because of a job (it does ask during an
  encode).

## Other work that pauses a job

- **Sync libraries** ([Libraries](libraries.md)) pauses a running job for the duration of the sync and adds the new and changed
  titles to it; the job then continues.
- An encode or **Analyse & suggest** on the [Encode](encode.md) page: the job waits ("Paused while a re-encode runs — resumes
  afterwards.") and continues when it ends. A job you start in the meantime starts by itself afterwards.

## One job at a time

- **One open job.** A job is open while it is pending, running, paused or waiting for the quota. A new job can be created only
  when the open one has completed or is cancelled — otherwise the panel names the open job. A paused job still counts as open.
- **One process.** Only one Kinorascope process at a time runs jobs on a data folder; it holds the file `job-runner.lock` in the
  data folder while it does. If another Kinorascope process runs the job, this page shows its progress (read from the catalogue),
  the **Reason** note says so, and **Pause**, **Resume** and **Cancel job** are not offered here — control the job in that
  process. **Sync libraries** cannot run until that process stops running jobs.
- Kinorascope itself runs once per Windows session: starting it again only brings the open window forward.

## Dialogs

**Cancel the job?** — appears after **Cancel job**: "The job “…” stops for good. Finished items keep their results; the rest stay
unanalysed."

- **Cancel job** cancels it. A cancelled job cannot be resumed or retried — create a new job for the rest. With
  **Skip items that already have an AI verdict** on, the titles already done are passed over quickly.
- **Keep it** closes the question; the job goes on.

## Good to know

- **Parallel workers** in [Settings → Claude & quota](settings.md#claude--quota) sets how many Claude calls run at once (1 by
  default). The capture runs two titles at a time, limited per physical disk so one drive is not overloaded.
- The default model, the precise model and its confidence threshold are also in **Settings → Claude & quota**.
- If Claude stops being available during a job, the remaining titles are marked as skipped ("AI skipped — Claude is not
  connected") and keep the score from Kinorascope's own measurements. Analyse them again later.
- An unexpected error pauses the job with the reason in the **Reason** note instead of retrying forever; fix the cause (for
  example reconnect a drive) and click **Resume**.
- The flagged titles of a job are waiting for you on the [Review](review.md) page.
