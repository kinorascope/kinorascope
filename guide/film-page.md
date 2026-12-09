# Film page

The film page shows one film or episode in detail: its captured frames, its scores, its technical facts, the AI verdict, the history
of its analyses, its file health, its re-encodes and its bitrate and sound over time. Here you can also capture new frames, ask
Claude for a verdict and record your own decision. This page also explains how the score from 0.0 to 10.0 is built.

## Open the film page

- In the [Catalog](catalog.md), double-click a row, or right-click it and choose **Open detail**.
- On the [Health](health.md) page and the [Encode](encode.md) page, open the title of the selected file or entry.

The [Review](review.md) page shows the same frames, scores and verdicts in its own layout.

## What you see

<!-- screenshot: film-page-frames.png | The film page of Tears of Steel (2012): the header with its buttons, the score cards (Final 8.4 Good (HD), provisional without an AI verdict; AI; Technical 8.5; Metrics 7.5), the Frames tab with a large tonemapped HDR frame and the filmstrip, and the Your verdict bar at the bottom -->

### The header

- **←** (back) — returns to the list you came from.
- The title (for an episode with its episode code and title) and, below it, the folder, the number of parts, and the edition and
  collection when there is one.
- A line with the keys of the page; when you came from a list, it starts with the film's place in it, for example *12 of 340*.

The buttons on the right:

| Button | What it does |
|---|---|
| **Capture frames** | Captures frames of the title and scores it. Frames that exist already are kept. |
| **Re-roll frames** | Captures new frames at new random positions and **deletes the earlier analyses** of the title with their frames and AI verdicts. When AI verdicts would be lost it asks first (*Re-roll frames?*); the new frames then need a new verdict. |
| **Assess with Claude** | Sends the frames to Claude for a verdict (capturing them first if needed). Greyed out while Claude is not connected. |
| **Second opinion (precise model)** | Asks Claude's precise model (set in [Settings → Claude & quota](settings.md#claude--quota)) for another verdict. Greyed out while Claude is not connected. |
| Play (▶) | Plays the title's first file in your default video player. |
| Folder | Shows the title's first file in Explorer. |

An assessment by Claude is charged to your API account (through your own key) or counts against your Claude plan's usage limits
(through Claude Code, the Full edition). While a limit holds the AI work back, the assessment is not made and a message says so; try
again after the limit frees up — see [Claude usage](claude-usage.md).

### The score cards

| Card | What it shows |
|---|---|
| **Final** | The final score with its [tier](glossary.md#score-and-tier). Without an AI verdict, a note under it says *provisional — no AI verdict yet*, or *from the technical analysis — no AI verdict* when Claude is not connected. |
| **AI** | The AI verdict: its score, the [source type](glossary.md#source-type) and the confidence. |
| **Technical** | The technical score, from the file's facts. |
| **Metrics** | The metrics score, from measurements on the frames. |

### Your verdict

The bar at the bottom shows **Your verdict** — your current decision — a **Note** box and the buttons **Confirmed bad**, **OK**,
**To replace**, **Ignore** and **Clear**. A click stores the decision together with the note; **Clear** removes your decision. What the
decisions mean is explained on the [Review](review.md#decisions) page.

## The tabs

### Frames

The selected frame is shown large. Under it:

- a caption such as *Frame 3 · 0:41:12 · part 1* — its number, its time in the file and the file part — with *HDR tonemapped*
  and the method when the frame comes from an HDR file (see [Tonemapping](glossary.md#tonemapping));
- a line of measurements: **YAVG** (average brightness), **YMIN** (the darkest value), **SAT** (colour saturation), **blur** and
  **block** (blockiness, the square artefacts of strong compression);
- the note of the AI verdict that counts about this frame, when there is one.

Below is the filmstrip: click a thumbnail, or use `←` and `→`, to show another frame. Without frames the tab says *No frames
captured yet. Use “Capture frames”.*

**How frames are chosen.** Kinorascope spreads the frames over the film — by default between 8 % and 92 % of its length, so that
opening titles and end credits are left out — and picks one random moment in each stretch. A film in several parts counts as one long
timeline. A frame that is almost black, almost white or broken is replaced by one a few seconds later. Each library sets how many
frames a title gets (one to five). For 1080p and 4K files there are extra pictures: **native 1:1 crops** — pieces of the frames at
their full resolution, so that fine detail can be judged without scaling. By default three, each from one of the sharpest frames and
placed where that frame shows the most detail (the number is set in [Settings → Capture](settings.md#capture)).

### Technical

The technical facts of each file (each part): its path and size, container, duration, overall bitrate, the video (codec and profile,
picture size and aspect ratio, frame rate, bit depth and pixel format), the dynamic range (SDR or the HDR kind, with colour
primaries and transfer), the format with the bits per pixel, and every audio track with its codec, channels and language. When a file
could not be read, a **Probe error** line says why. Subtitle files found next to the title are listed with their language and format.

Below, **Everything the file says** is read from the file each time you open the tab (nothing is stored): the container with its tags,
**the video encoder as written into the video** (for example *x265 3.4 · CRF 16.0 · Maximum bitrate 18,000 kbit/s (VBV)*, the settings
that shape the picture — deblock, psy, AQ, SAO, B-frames — and every setting as written; x264, XviD and DivX are recognised too; a disc
remux has none), every video stream (codec, profile and level, size, aspect ratio, frame rate and frame count, bit depth, pixel format,
colour, chroma location, field order, the HDR mastering display and light level, Dolby Vision and HDR10+), every audio, subtitle and
attachment stream (codec, channels and sample rate, delay, language, title, flags such as *default* or *forced*, bitrate and size), the
chapters with their start times, and every tag as the file names it (for example the muxing application).

### AI verdict

One card per verdict Claude has given on the current frames, newest first. Each card shows:

- the score, the source type and the confidence (from 0 to 1 — how sure the model is);
- the model, the version of the instructions it got, and when it was assessed;
- the reason in a few sentences;
- the flags — the visible defects it noticed, such as cinema screen edges, audience silhouettes, heavy blocking, blur or noise, a
  watermark, a channel logo, burned-in subtitles, a stretched picture or the softness of an upscale;
- a note per image, for example *Image 2: …*.

Without a verdict the tab says *No AI verdict yet.*, or, when Claude is not connected, that the score comes from the technical
analysis.

**Report a wrong verdict…** (under every card) tells the developer that a verdict is wrong or inappropriate. It shows the report
first — the verdict's text, score, model and the app's version, never the film's title, its files or its frames — and then opens it
either as an e-mail in your mail program (private, to the developer only) or as a new issue on the app's GitHub page (public; it
needs a GitHub account). Write what is wrong in its first line, then send it yourself. Reports help to improve the instructions the
app gives Claude. To correct a verdict for yourself, use [Your verdict](#your-verdict): it always overrides the AI's score.

<!-- screenshot: film-page-report-verdict.png | The question "Report a wrong AI verdict" with the report text and the buttons Send by e-mail, Open a GitHub issue and Close -->

<!-- screenshot: film-page-ai-verdict.png | The AI verdict tab of Glass Orchard (2008), recorded off a cinema screen: Final 2.5 Bad (recorded off a screen), and the verdict card with 1.8 · Screen recording · 0.95, the model, question and date, Counts for the score — the middle of this model's verdicts with this question (1); AI score 1.8, the reason, the flags, notes per image and Report a wrong verdict… -->

### History

Every analysis of the title, newest first: when it was created, its status (*Waiting*, *Frames captured*, *Completed*, *Failed* or
*Replaced by a newer one*), its final score and tier, how many AI verdicts it has, and an error when it failed. A new analysis
replaces the earlier one when the file changed on disk or an analysis job captured new frames; the earlier ones stay here as history.
**Re-roll frames** deletes the earlier analyses instead.

### Health

What the [file health](health.md) check found for the title's files — one line per finding, with its severity and the file, or
*no finding* with the time of the check (a file never checked says *not checked yet*, a file whose check failed says why).
**Check now** checks this title's files right away. The files are only read. The [Health](health.md) page lists every file of all
libraries.

### Encodes

Every finished re-encode of this title, kept even after you replace the original: when it finished, its status, the result, the
settings and the output file. Click the output to show it in Explorer. **Add to encode queue** puts the title into the queue of the
[Encode](encode.md) page.

### Bitrate & sound

The video bitrate and the loudness of the title from the first to the last frame. The graph is loaded when you open the tab. A
title that is not measured yet shows **Measure bitrate & sound** — measuring reads the whole file once and keeps the result.
Everything about the graph is explained on the [Bitrate](bitrate.md) page.

## How the score is built

The final score combines up to three signals. Each is a score from 0.0 to 10.0 on its own.

**The technical score** describes the file, not the picture. It starts from the [resolution](glossary.md#resolution) — 4K highest,
then 1080p, 720p, SD and below SD — and is adjusted for:

- the video [codec](glossary.md#codec): a little more for H.264 and a little more again for H.265, AV1 or VP9; a little less for some
  very old codecs;
- [HDR](glossary.md#hdr): more for HDR10 and HLG, the most for HDR10+ and Dolby Vision; a little more for a 10-bit SDR file;
- the [bitrate](glossary.md#bitrate) for the size of the picture, taking into account how efficient the codec is: a starved encode
  loses a point, a generous one gains a little — except a file that is exactly one of Kinorascope's own verified encodes with a
  [VMAF](glossary.md#vmaf) of 90 or more, which never loses that point (**Rescore now** in a library's settings on the
  [Libraries](libraries.md) page applies this to files scored before);
- an interlaced picture loses a little.

The technical score alone never decides that a copy is a screen recording — such a copy can have a perfectly normal file.

**The metrics score** comes from measurements on the captured frames: how blocky and how blurred they are (blockiness counts most).
It is lowered when the blacks are lifted (grey instead of black) in every frame and when the picture is flat, with little contrast.
Colour saturation is measured but not scored, so that black-and-white films are not punished. These measurements are weak signals, so
the metrics score weighs little.

**The AI verdict** is Claude's judgement of the frames: a score, a source type (where the copy most likely came from), a confidence
and the defects it saw. It needs Claude to be connected. The score says what **this copy** has lost: a 10 is a reference copy — a better
release of the film would add nothing. Softness that belongs to the film itself (an older film, soft lenses, grain, a film finished at
2K and released in 4K) is not held against the copy; compression that shows (blocking, smearing, banding), processing the film does
not have and a capture from a screen or a tape are. A low bitrate lowers the score only through what it visibly does to the picture —
the technical score counts the bitrate already.

**The final score** is a weighted average of the signals a title has. The weights depend on the library's scoring profile:

| Library profile | AI verdict | Technical | Metrics |
|---|---|---|---|
| **SD-oriented** | 70 % | 20 % | 10 % |
| **HD-oriented** | 50 % | 40 % | 10 % |
| Without an AI verdict (both profiles) | — | 85 % | 15 % |

These are the starting values; you can change the weights of each library on the [Libraries](libraries.md) page. A signal that is
missing is left out and the others share its weight. A score without an AI verdict is called **provisional**.

**Caps for bad sources.** When the AI is confident — by default a confidence of at least 0.6, set in
[Settings → Scoring](settings.md#scoring) — that a copy was recorded off a cinema screen, its final score is at most 2.5, whatever
the other signals say. A screen recording with direct sound is capped at 3.5, a preview copy or a VHS capture at 4.5.

**Screen-recording suspects.** A title is marked as a screen-recording suspect (the red **Suspect** badge in the
[Catalog](catalog.md)) when its final score is 3.0 or lower, or when the AI is confident that it is a screen recording. Your
decision **Confirmed OK** or **Ignore** takes the mark away; the score itself stays.

**Tiers.** The final score falls into one of six tiers, from **Unwatchable** to **Excellent** — see
[Score and tier](glossary.md#score-and-tier). The tier limits can be changed in [Settings → Scoring](settings.md#scoring).

**When the score changes.** A title is scored again when its frames are captured or re-rolled and when Claude gives a new verdict.
When there are several verdicts, the more capable model's count — so a **Second opinion (precise model)** takes over from the
default model's verdicts. Of that model's verdicts with the newest version of Kinorascope's question, **the middle score** counts
(with an even number, the mean of the two in the middle — 8.3 and 8.8 count as 8.6): asking Claude again settles the score instead of
replacing it, since the same frames get answers a few tenths apart. The card of the verdict in the middle says *Counts for the score —
the middle of this model's verdicts with this question (N); AI score X*. Changed weights, tier limits or the confidence limit are applied to the stored scores by a
rescore (offered on the Libraries page and in Settings), which makes no AI calls. When a file changes on disk, its analysis starts
again from scratch.

## Keys

| Key | What it does |
|---|---|
| `←` `→` | The previous or the next frame (it goes round) — except on the **Bitrate & sound** tab after you clicked the chart: then they move the chart's view (see [Bitrate](bitrate.md#zoom-and-move)). |
| `↑` `↓` | The previous or the next title of the list you came from, in the order you saw it. Not available when the page was opened on its own. |
| `Page Up` `Page Down` | The previous or the next tab. |
| `Esc` | Back to the list, which selects the title you looked at last. |

While you type in the **Note** box (or a drop-down is open), the keys go there; `Esc` hands them back to the page.

<!-- screenshot: film-page-technical.png | The Technical tab of Tears of Steel (2012): part 1 with its path, size, container, duration, overall bitrate, video (HEVC Main 10, 1920×800, 24 fps), dynamic range (HDR10), format and audio; below, Everything the file says — the file's format, size, duration, bitrate and tags, and the video encoder as written into the video: x265 4.1, the writing library, CRF 20.0 and the settings that shape the picture -->

## Good to know

- The film page only reads the title's files. Frames and all results are stored in the data folder.
- Your decision does not change the score. It records what you think of the copy and decides where the title appears: in the Review
  queues, the **To replace** card and preset, and the "To replace" report.
- When a file is replaced on disk with another copy, its earlier decision is cleared at the next sync — see
  [Review](review.md#when-a-film-is-replaced).
