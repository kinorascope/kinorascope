# Encode

The Encode page re-encodes films to H.265 (x265) or AV1 so that they take less space while the picture stays as good as you ask
for. Instead of guessing a quality setting, Kinorascope can measure it on samples of each film
([Analyse & suggest](analyse-and-suggest.md)), then encodes the films of the queue one after another in the background and checks
every result against its original.

<!-- screenshot: encode-overview.png | The Encode page while the queue is not running: the encode folder with Change…, the Queue tab with the box Analyse & suggest for several films, three films waiting with their settings, and five finished encodes below -->

## What never happens to your originals

- **The original is only read.** Kinorascope never changes, moves, renames or deletes a file in a library — also not after an
  encode. Dropping a file onto the page only reads its path.
- **The output goes to your encode folder** (for example `D:\Encodes`), never into a library. The file keeps the name of the
  original plus the encoder: ` [x265]` or ` [AV1]` (` [HEVC]` for Intel Quick Sync), always as `.mkv`. By default it lands in a
  sub-folder named like the film's folder, so `D:\Movies\Sintel (2010)\Sintel.mkv` becomes
  `D:\Encodes\Sintel (2010)\Sintel [x265].mkv`. While it is being written the file is called `… .partial.mkv`; it gets its final
  name only when the encode has finished.
- **You replace the original yourself.** Compare the encode, and if you are happy, move it into your library in Explorer yourself.
  [Sync libraries](libraries.md) then notices the new file and analyses it. The film's page keeps every encode on its **Encodes**
  tab, also after you replaced the original ([Film page](film-page.md)).

The encode folder is chosen the first time you add a film (**Choose the encode folder (outside your media libraries)**). It must
lie outside your libraries and outside the folders where Kinorascope keeps its own files (frames, tools, temporary files and logs
in its data folder). The status card shows it next to **Encode folder:**; **Change…** picks another one. Where the files go inside
it is set in [Settings → Encode](settings.md#encode).

## What you see

| Part | What it shows |
|---|---|
| Header | **Add files…**, **Add GoPro folder…** and **Start queue** (hidden while the queue runs). |
| Status card | What the queue is doing (film, step, percent, speed, time left, size written, *film 2 of 5*), a progress bar and the encode folder. While the queue runs: **Pause** / **Resume**, **Stop – continue later**, **Stop after this one**, **Details & log** and **Cancel**. |
| Left list | Three tabs, **Queue**, **Candidates** and **Excluded (N)**, and the **Compact** tick. Under the queue the finished encodes: **Finished (N)**, which opens and closes with a click. |
| Right side | The selected entry: the settings of a waiting film ([Encode settings](encode-settings.md)), the result of a finished one, or the error of a failed one. With nothing selected: *Select a waiting film to change its settings, or a finished one to see its result and checks.* |

Drag the thin bar between the two sides to make the lists wider or narrower. **Compact** shows one line per film and only the
selected film in full; Kinorascope remembers the width, the compact choice and whether **Finished** is open.

## Adding films

- **From the catalogue** — select films on the [Catalog](catalog.md), right-click and choose **Add to encode queue**. A film's
  page has the same button.
- **Add files…** — pick video files in a file dialog.
- **Drag and drop** — drag files or whole folders from Explorer onto the queue. Folders are searched with their sub-folders for
  video files (`.mkv`, `.mp4`, `.m4v`, `.avi`, `.ts`, `.m2ts`, `.mov`, `.wmv`, `.mpg`, `.mpeg`, `.webm`).
- **Candidates** — the films of your catalogue where a re-encode pays off (see below).
- **Add GoPro folder…** — every GoPro clip of a folder, with their own settings ([GoPro clips](gopro-clips.md)).

Every file is read and planned when it is added, so a file that cannot be encoded is reported at once. A message tells you how
many films were queued and why the others were not (for example *already in the queue*). A new film starts with the defaults from
[Settings → Encode](settings.md#encode).

### Candidates

The **Candidates** tab lists the catalogue's films where re-encoding pays off: H.264, MPEG-2 or VC-1 video, lossless or DTS sound.
The episodes of one season of a show are one row — *Show · season 3 · 13 episodes*, with their size and saving together — that is
ticked, queued and left out as one; a single episode of a season stays its own row. Each row shows the size, the format, the video
codec, the sound and *Expected saving ≈ 2.10 GB (54 %, to ≈ 1.80 GB)* — sizes below a gigabyte in MB. The estimate is
rough; [Analyse & suggest](analyse-and-suggest.md) measures the real numbers.

| Option | What it does |
|---|---|
| **Resolution:** **SD**, **720p**, **1080p**, **4K** | Which resolutions are listed. 720p and 1080p are ticked at first. SD gains little and may lose quality. |
| **HDR / Dolby Vision** | Also list HDR10, HDR10+ and Dolby Vision files. |
| **Already HEVC / AV1** | Also list files that are already H.265 or AV1 — a re-encode loses a generation of quality for a small saving. |
| **Saving under 20 %** | Also list films expected to save less than the **Required saving** of [Settings → Encode](settings.md#encode) (20 % by default — the number follows the setting). Off at first: [Analyse & suggest](analyse-and-suggest.md) would not make them that much smaller anyway. |
| **Sort:** | **Size**, **Expected saving**, **Title** or **Year**; the arrow button turns the order round. |
| Refresh button | Reads the candidates again. The list also follows a sync, the queue and finished encodes by itself. |
| **Add ticked films to the queue** | Queues the ticked films. |
| **Exclude ticked** | Leaves the ticked films out of encoding without analysing them — you see the list first. A ticked film waiting in the queue leaves it too. |

A row also says *Already in the encode queue.* or *Already encoded before (see the history).* The summary line counts the listed
films, their size and the expected saving, and how many save too little to be listed (*· 312 saving under 20 % not listed*); at
most 2,000 films are listed at a time. A film you excluded is never listed.

<!-- screenshot: encode-candidates.png | The Candidates tab with 720p, 1080p and HDR / Dolby Vision ticked, Saving under 20 % not ticked, sorted by Size: the summary line 973 films and episodes in 395 rows with the expected saving, the largest H264 films with their size and saving (42 %), and Add ticked films to the queue and Exclude ticked at the bottom -->

### Excluded

The **Excluded (N)** tab lists the films you left out of encoding — those whose analysis found that re-encoding does not pay off,
and those you left out for another reason. Nothing is excluded by itself. None of them is shown among the candidates. Each row
shows the title, the size, the format, when it was excluded and why:

- *Does not pay off — even AV1 CRF 18 gives 3.96 GB (-5 %), not at least 20 % smaller than the original. VMAF 95.0 (target 95)
  · analysed 26/11/2026* — what [Analyse & suggest](analyse-and-suggest.md) measured, kept even though the film left the queue.
- *Excluded by you — the analysis: …* when you excluded a film that had been analysed, or *Excluded by you (not analysed)*.

An exclusion holds only for its file. When you replace the film with another release (another size) and sync the library, the new
file is a candidate again and the row says *The file changed since …*. Tick films and click **Return to candidates (N)** to take
them back — nothing else changes; queue and analyse one again whenever you want. **All** ticks every row.

<!-- screenshot: encode-excluded.png | The Excluded tab with one film, Northvale Requiem (2016), "Excluded by you (not analysed)", and Return to candidates at the bottom -->

There are three ways to exclude a film:

- **Exclude** in the note of a queue row that says *Does not pay off …*, or the ⊘ button above the queue for the selected waiting
  film (asked first). The film leaves the queue.
- **Exclude those that do not pay off (N)** in the box above the queue — every waiting film whose analysis found that it does not pay
  off, after you saw the list.
- **Exclude ticked** among the candidates.

Only films of your catalogue can be excluded; a file added from elsewhere stays in the queue until you remove it.

## The queue

Each row shows the title, its state, a line about the source (for example *1080p H264 8-bit · DTS 6ch eng · 5.9 GB*) and the
settings in one line with what happens to the sound and the subtitles (for example *x265 slow · CRF 26 · sound: AC-3 5.1 copied*,
*x265 slow · CRF 23 · sound: TrueHD Atmos 7.1 → AC-3 5.1 640k, AC-3 5.1 copied, left out: 1 · subtitles: 1 of 4* or *AV1 preset 4 ·
2.30 GB (1-pass) · sound: DTS 5.1 → AC-3 5.1 640k*); point at it to read all of it. Under it you may see the live progress, the analysis of
[Analyse & suggest](analyse-and-suggest.md) and its suggestion with **Accept**.

| State | Meaning |
|---|---|
| **Waiting** | In the queue; its settings can still be changed. |
| **Encoding** | Being encoded now. |
| **Paused** | Paused with **Pause**. |
| **Done** | Finished and verified. |
| **Done — check the warnings** | Finished, but the verification has warnings — read them before you replace the original. |
| **Not verified — keep the original** | Finished, but the encode did not pass the check against the original (red). |
| **Failed** | The encode failed; the unfinished file is removed. |
| **Cancelled** | You cancelled it; the unfinished file is removed. |

The line above the list counts the entries and the size of the waiting sources. The arrow buttons **Move up** / **Move down**
change the order of a waiting film; **Remove from the queue** takes it out (only a waiting film). If an earlier attempt already
kept encoded parts, you are asked first (**Remove from the queue?**) because removing deletes those parts — the original is not
touched.

A waiting film has a tick box. The ticks are for analysing several films at once; the box above the queue (**Analyse & suggest for
several films**) has **All waiting** and **Not analysed (N)** to tick many at once. See
[Analyse & suggest](analyse-and-suggest.md).

## Starting the queue

1. Check the settings of the waiting films (select a film to see them).
2. Click **Start queue**.
3. If some waiting films have no accepted suggestion, or an analysis is running, Kinorascope asks first (see below).
4. If the FFmpeg it would encode with is older than FFmpeg 9, it asks once more (see
   [FFmpeg too old to encode with](#ffmpeg-too-old-to-encode-with)).

The films are encoded one at a time, in the order of the queue. If you set hours in **Settings → Encode → Start encodes only
between (hours)**, the queue waits for that time window; a running encode is always finished. The queue does not start by itself
when Kinorascope starts — you start it.

### The question at Start queue

The dialog **Start the encode queue** appears when some waiting films have no accepted suggestion. Its first line counts them, for
example *Waiting: 6 · accepted: 3 · suggestion ready, not accepted: 2 · never analysed: 1*. Under **Entries without an accepted
suggestion** you choose:

| Choice | What happens |
|---|---|
| **Accept each suggestion when it is ready, then encode** | The queue takes the suggestion **Accept all suggestions** would take, also for films still being analysed (it waits for them). A suggestion that misses the target and films never analysed stay waiting for you. |
| **Encode only the accepted ones** | The others stay waiting. Accept them while the queue runs and it takes them too. |
| **Encode all with their current settings** | Films without an accepted suggestion are encoded with the settings they have now. |

Films whose video settings you changed after their analysis count as accepted: they are encoded with your settings. A film the
queue already started once (kept parts, **Queue again**, **Encode again in one piece**) goes on with its settings, whatever you
choose. A film is never encoded while it is being analysed. Your last choice is selected the next time. If nothing would be
encoded with the choice, a message says so and the queue does not start; while the queue runs, the status card says how many films
stay waiting.

While [Analyse & suggest](analyse-and-suggest.md) runs, the same dialog also asks when the queue starts: **After the analysis —
the queue starts by itself when the last suggestion is ready**, or **Now — both at the same time** (each slower).

### FFmpeg too old to encode with

Encodes need **FFmpeg 9 or newer**: FFmpeg 8 plays the AAC sound of an MP4 film about 43 ms late in the encode. When the FFmpeg
Kinorascope found is older (for example one installed on your PC earlier), **Start queue** shows the dialog *FFmpeg is too old to
encode with*: the version and where it was found, and the newest tested FFmpeg with its source, address, size and checksum — as
[Settings → Media tools](settings.md#helper-tools-of-the-encoder) shows them. **Download and start** downloads it into the
app's tools folder and starts the queue when it is ready; from then on Kinorascope uses it, and your own FFmpeg stays as it is.
**Cancel** starts nothing. If you typed an **ffmpeg.exe path** in Settings, a message asks you to enter a newer FFmpeg there or to clear
the path instead. A development build of FFmpeg without a version number is not refused.

<!-- screenshot: encode-start-queue.png | The dialog Start the encode queue: the counts line (4 waiting, none accepted, 4 never analysed) and the three choices for entries without an accepted suggestion, Encode all with their current settings chosen -->

### While the queue runs

| Button | What it does |
|---|---|
| **Pause** / **Resume** | Pauses the running encode and continues it. Nothing is lost. |
| **Stop – continue later** | Stops now. The finished parts are kept and the encode continues from there when you start the queue again — also after closing Kinorascope or a restart. |
| **Stop after this one** | Finishes the current film, then stops the queue. |
| **Details & log** | Opens [Encode details](encode-details.md): speed, parts, processor and disk use, and the live log. |
| **Cancel** | Asks **Cancel the current encode?** — **Cancel the encode** stops it and removes its unfinished file and its finished parts. The original is not touched; the queue continues with the next film. |

While films are encoded or analysed, a running [analysis job](analysis.md) of the catalogue pauses and continues afterwards.

## Encodes in parts — nothing lost when you close

The video is encoded in parts of 5 minutes of film. Closing Kinorascope, a crash or a power cut keeps the finished parts; the
film goes back into the queue and continues from there when you start the queue again. Its row then says, for example, *Continues
at 43 % — 13 of 30 parts kept (2.10 GB)*.

Some encodes have to run in one piece, and then start again from the beginning after an interruption. The editor tells you why: a
**Target size** with x265 (two passes over the whole film), HDR10+ that is kept, a variable or unknown frame rate, an unknown
number of frames, a GoPro clip whose video is copied unchanged, or a film you chose to encode again in one piece
([Not verified](#not-verified)).

## How an encode is made

Each film goes through the same steps; you see the step in the status card and every step, ticked off one by one, in
[Encode details](encode-details.md#steps-of-this-film):

1. **Reading the source** — every stream once, with the real time of every video frame. A film whose HDR10+ metadata is kept, or
   whose Dolby Vision profile 7 is converted, has its metadata read first.
2. **Preparing the audio tracks** and **Preparing the subtitle tracks** — each kept track into a file of its own, checked against
   its source track. Which tracks are kept, copied or converted is decided by the ticks in the
   [editor](encode-settings.md#languages-and-tracks).
3. **Encoding the video in parts**, placed on the real frame times; the parts are joined and every frame's time is checked against
   the source's. Hours of parts are never thrown away: when the joined parts do not pass this check, the film is finished from
   them all the same and marked [not verified](#not-verified) — you decide. When a part cannot be made at its place while the
   parts are encoded, the video goes on in one piece (**Encoding the video again in one piece**). Some films are encoded in one
   piece from the start (see above).
4. **Adding Dolby Vision**, for a film whose Dolby Vision is kept this way.
5. **Putting the file together (mkvmerge)** — mkvmerge from MKVToolNix puts the video, the tracks and the source's chapters,
   attachments and tags into one MKV, stored so that seeking keeps the sound.
6. **Verifying** — see below.

**MKVToolNix is required.** Kinorascope finds it in Program Files, or downloads it for you from its official source in
[Settings → Media tools](settings.md#media-tools). Without it an encode fails with *mkvmerge (MKVToolNix) is missing*.

Every encode writes its own log; **Open log** on a finished entry opens it.

## The verification

After every encode Kinorascope checks the new file against the original before it calls it done. The **Verification** list of a
finished entry shows each check (✔) and each warning (⚠):

- the length, the video format and size, the chapters and attachments, and the number, languages and formats of the audio and
  subtitle tracks;
- the HDR signalling and Dolby Vision, when the source has them;
- the number of video frames (a DivX or Xvid film by its pictures — its packets need not be one picture each);
- that the sound is stored next to its video (so seeking keeps the sound) and in sync with it;
- that the whole file decodes without errors;
- that **every picture is the original's, in its place** — every frame is compared with the original at a small size (for a film;
  a GoPro clip is checked with VMAF instead, and a copied video is compared frame by frame with the source);
- VMAF on 5 places of the film, when **Measure VMAF on 5 samples after the encode** is ticked (on by default; skipped for HDR
  video, where VMAF is not defined). For a film the samples are taken in the same pass as the picture comparison, frame by frame,
  so both files are compared at exactly the same pictures. A film or GoPro clip under two minutes is measured whole; a longer GoPro
  clip at 5 places. See [Analyse & suggest](analyse-and-suggest.md#vmaf-and-the-target-in-plain-words) for what VMAF means.

A warning makes the state **Done — check the warnings**. A film encoded without warnings loses its temporary files (test segments,
compare frames), unless you turned that off in [Settings → Encode](settings.md#encode).

### Not verified

If the pictures of the encode are not the original's (or could not be compared), or its joined parts do not keep every frame at
the original's time, the encode is **not verified** (a frame the original itself shows twice, with the time of the frame before, is
kept as it is and is no reason):

- the file name says so: `Sintel [x265] [NOT VERIFIED].mkv`;
- the row is red and says **Not verified — keep the original**, with *Do not replace the original:* and the reason;
- when the queue ends, a message **Keep these originals** lists those films. Kinorascope comes out of the notification area for
  it without taking your keyboard, and its taskbar button flashes. If the window was maximized, it stays in the notification area and
  the message comes alone, with its own flashing taskbar button.

You decide what happens next — nothing is deleted:

| Button | What it does |
|---|---|
| **Keep this file…** | When you compared it with the original and it is right: after a question, its name loses `[NOT VERIFIED]`; why it did not pass stays in its **Verification** list. Never over another file of that name. |
| **Encode again in one piece** | Puts the film at the end of the queue with its video in one piece this time — no parts to join. It takes about as long as the first encode. |
| **Queue again** | Puts the film at the end of the queue with the same settings. |

The next attempt writes the plain name; the not-verified file stays in the encode folder until you delete it. Do not replace the
original with a not-verified file you have not compared.

<!-- screenshot: encode-not-verified.png | A red Not verified row of Tears of Steel and its card with the reason and Queue again -->

## Finished encodes

Open **Finished (N)** under the queue; the newest encode is at the top. Select one to see:

- the result, for example *4.37 GB → 1.62 GB (−63 %) · 1 h 52 min · 23.4 fps · VMAF 95.4 (very hard to see)*;
- where the file is, and the hint *Compare it, and if you are happy, replace the original yourself …*;
- the **Verification** list and any notes.

| Button | What it does |
|---|---|
| **Compare with the original…** | Opens the [compare window](compare-window.md) for the whole film: original and encode at any place, zoomed together. |
| **Compare bitrate…** | Opens *Bitrate & sound* with the encode and its original on one time line ([Bitrate](bitrate.md)). After you replaced the original, it shows the original's graph measured before. |
| **Keep this file…**, **Encode again in one piece**, **Queue again** | Only for a not-verified encode — see [Not verified](#not-verified). |
| **Show in Explorer** | Shows the encoded file in Explorer. |
| **Open log** | Opens the encode's log file in the app Windows uses for log files (Notepad unless you chose another). |

A failed or cancelled entry shows its error with **Queue again** and **Open log**.

<!-- screenshot: encode-finished.png | The finished encode of Brightwater Protocol (2019) selected: its result line (−22 %, VMAF 96.5, no visible difference), Compare with the original…, Compare bitrate…, Show in Explorer, Open log and the Verification list with every check ticked -->

## Closing Kinorascope during an encode

- With **Keep running in the notification area when the window is closed** on ([Settings → General](settings.md#general)), closing
  the window only hides it; the encode goes on.
- Otherwise Kinorascope asks **An encode is running**: **Keep encoding in the tray**, **Close Kinorascope** or **Cancel**. The
  text says how far the film is and whether it continues from its parts next time or starts again from the beginning.
- During an analysis it asks **Analyse & suggest is running** in the same way (**Keep it running in the tray**). The suggestions
  already made are kept.
- **Exit** in the tray menu asks the same. When Kinorascope closes, the encoder closes with it.

## The tray panel

Rest the pointer on Kinorascope's icon in the notification area to see what runs without opening the window. A panel lists every
piece of work running now, each with its full title, a progress bar and the time left: the film being encoded (*Encoding · 2 of 5*,
paused or verifying, the time left for the film and the whole queue), *Analyse & suggest* (*2 of 10*, the film, the probe, the time
left for the film and for all films), a running analysis job, a bitrate graph being measured, a library sync, a check of the files,
film series or series, a catalogue analysis, a download and, in the Full edition, the TMDB refresh. Your Claude plan's usage is
shown only while Claude Code is being asked. With nothing running it says *Nothing is running.* The panel never takes the keyboard
or a click and closes when the pointer leaves the icon.

## Good to know

- **Processor use.** One 1080p x265 encode keeps most of the processor busy, a smaller film much less. Kinorascope therefore
  measures the first part of a film and runs as many parts at once as the processor has room for — often three for 720p and
  smaller films, two for 1080p; a 4K part runs alone. You can fix the number in **Settings → Encode → Parts of a film at once**
  (each part needs about 1 GB of memory).
- **Your own work stays responsive.** Encodes run below normal priority; **Leave processors free** in Settings → Encode keeps
  cores for you. Windows does not slow the encode down while Kinorascope is minimised.
- **A time budget** in Settings → Encode guides the automatic speed (2 = a 2-hour film in at most 4 hours).
- **Temporary files** of encodes live in the data folder. **Settings → Storage → Clean temporary files…** removes only the listed
  items you confirm ([Settings](settings.md#storage)).
- **Settings → Encode** has every default and the rules of Analyse & suggest — see [Settings](settings.md#encode).
