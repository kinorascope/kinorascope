# Encode details

The *Encode details* window shows everything about the running encode: how far the queue, the film and each part are, the speed
and the times, how much of the processor and the disk the encoder uses, and its log as it is written. It only shows — nothing here
changes the encode. Open it with **Details & log** in the status card of the [Encode](encode.md) page while the queue runs.

<!-- screenshot: encode-details-running.png | Encode details while Elephants Dream (2006) is encoded in parts: the Film and Part 1 bars, the figures from Progress to Log file, Steps of this film on the right, and the Log tab below -->

## What you see

At the top: the film's title, the step it is in (for example *Encoding the video in parts*, *Encoding the video again in one
piece* or *Verifying (decode test)*, with *paused* when you paused it) and a line about the whole queue, for example *Queue: film 2
of 3 · 1 encoded*.

### Steps of this film

On the right, **Steps of this film** lists every step the film goes through, in order, so you can see what is done, what runs now
and what is still to come:

| Mark | Means |
|---|---|
| ✓ | Done, with the time it took — or *kept from an earlier attempt* when an encode you stopped goes on. |
| ▶ | Running now, with its share and the time left, for example *4.4 % · 13 h 06 min left*. |
| ○ | Still to come. |
| – | Skipped, greyed, with the reason on its own line under the step — for example *skipped — no Dolby Vision profile 7 to convert*, *skipped — no subtitle track kept*, *skipped — the video is in one piece* or *skipped — VMAF is not defined for HDR video*. |
| ✗ | Discarded (the work was thrown away and is done again — see below) or failed, with the reason under the step. |
| ■ | Stopped by you, or by closing the app. |

The steps are *Reading the film and planning the encode*, *Reading the HDR10+ metadata* (only for films that keep it) and
*Reading the Dolby Vision metadata* (only for films whose Dolby Vision profile 7 is converted), *Reading the source (every frame's
time)*, *Audio tracks* and *Subtitle tracks* (with how many are kept), the video — *Video in parts (27 × 5 min)*, *Video in one
piece*, *Video, pass 1 of 2 (analysis)* and *Video, pass 2 of 2 (encode)*, or *Video copied unchanged* for a GoPro clip — then
*Joining the parts, checking every frame's time*, *Adding Dolby Vision*, *Putting the file together (mkvmerge)* and the
**Verification** with its checks indented below it: *Tracks, languages, frame count*, *Where the audio sits, lip sync*, *Decoding
the whole file*, *Every picture against the original* and *Picture quality (VMAF)*. A GoPro clip also has *GoPro telemetry and
timecode*; for a clip whose video is copied, *Every frame against the source* is checked instead (the picture and VMAF checks
show as skipped).

Under a step you may see what it measured. **Reading the source** says when the original's frames do not follow its frame rate
exactly — for example *216 frames off the regular rhythm (from frame 72, +8 ms) — their own times are kept*, as on a disc put
together from two pieces; the encode keeps every frame's own time. The join (or the video in one piece) and **Putting the file
together** say *every frame at the source's time — largest difference 0 ms* once they have checked it. The encode's log has the
same lines in more detail.

**When the parts do not pass.** Hours of parts are never thrown away. When the joined parts do not keep every frame at the
original's time, the join shows ✗ *failed* with the reason and the film is finished from its parts all the same; it ends
[not verified](encode.md#not-verified) and you decide: keep the file, or encode the film again in one piece. Only when a part
cannot be made at its place while the parts are encoded does the video go on in one piece: the parts so far show ✗ *discarded
after …* with the reason, then *Video again in one piece*; the bars, the progress and *x265 so far* start again from that video,
and **Progress** says why the film runs in one piece.

<!-- screenshot: encode-details-steps.png | Steps of this film: the reading steps done with their times, the HDR10+, Dolby Vision and subtitle steps skipped with the reason, Video in parts (2 × 5 min) running with its share and time left, and the joining, putting together and verification steps still to come -->

When the queue has ended, the list shows **Steps of the last film** with the film's title, as the film ended.

### The bars

| Bar | What it shows |
|---|---|
| **Queue** | The whole queue, for example *film 2 of 3 · 41.0 % of the queue*. Shown only when the queue has more than one film. |
| **Film** | While the video is encoded in parts: one segment per part, as wide as the part is long — finished parts filled, running parts filled as far as they are, waiting parts empty — and *43.0 % of the video · 12 of 25 parts done*. Point at a segment to see its part, for example *Part 13 of 25: 34.1 % — 2,450 of 7,193 frames*. In the other steps the bar shows the step and its share, for example *Verifying (decode test) · 45.0 %*. |
| **Part N** | One bar for every part running now, for example *34.1 % · 2,450 of 7,193 frames · 8.1 fps*. When the processor has room, two or three parts of a film run at once, so you see two or three of these bars. |

### The figures

| Row | What it shows |
|---|---|
| **Progress** | The percent and the frames done, for example *43.0 % · 77,412 of 180,000 frames* (in parts and in one piece), and how much was kept from an earlier attempt. Below it: the part being encoded (*part 13 of 25 — parts of 5 minutes; the finished ones survive closing the app*) or why the film runs in one piece — also when its parts were discarded. |
| **Speed** | Frames per second and how many times real time, for example *23.4 fps · 0.98× real time*. |
| **Time** | Three lines. **Queue**: when it started, how long it runs, about how long is left and when it will be done — with a note when some waiting films have no estimate yet (run [Analyse & suggest](analyse-and-suggest.md) for them). **This film**: when it started, how long it runs, the time left. **Per film**: the time of every film encoded in this queue and the average. |
| **Output** | The size written so far, the average bitrate and the encoder's current quantizer (its compression step). |
| **x265 so far** | x265's own statistics of the finished parts: the frames, the share of I, P and B frames, the average quantizer and the bitrate. Shown after the first finished part — in one piece only when the video is finished, as x265 writes them at the end; parts that were discarded are not counted. AV1 has none. |
| **Process** | The encoder program (*2 × ffmpeg.exe* when two parts run at once), how much of the whole processor it uses, its memory and threads. |
| **Disk** | How fast the encoder reads and writes, in MB/s. |
| **Scheduling** | Its priority, whether Windows runs it at full speed (*High QoS (never throttled to the efficiency cores)*) or may slow it down while Kinorascope is minimised, *paused (suspended)* after **Pause**, and how many logical processors it may use. |
| **Log file** | Where the encode's log is. |

## The log and the commands

The lower part has two tabs:

- **Log** — the encode's log as it is written: every step, every command and the encoder's own messages. Only the last 4,000 lines
  are shown; the full log is in the file.
- **Commands** — every command line that has run for this encode, in order.

| Command | What it does |
|---|---|
| **Follow the log** | Keeps the newest lines in view (on by default). Untick it to read further up while the encode goes on. |
| **Open the log file** | Opens the log file in the app Windows uses for log files (Notepad unless you chose another). |
| **Copy** | Copies the lines shown to the clipboard — handy for a bug report. |

<!-- screenshot: encode-details-log.png | The Log tab with Follow the log ticked: the encoder's settings for part 1, the part's output file and the first scene cuts as the part is encoded -->

## When no encode runs

When the film is finished, or the queue waits (for example for its time window or for Analyse & suggest), the window says *No
encode is running. The log of the last encode of this session stays readable below.* The queue line then sums up the last queue,
for example *Last queue: started 21:04, ended 06:40 — 9 h 36 min in all · 4 encoded, 1 failed or cancelled · 2 still queued*, and
**Steps of the last film** stays on the right.

## Good to know

- The figures refresh every second. You can keep the window open the whole time, or close and open it again whenever you like.
- High processor use is normal: one 1080p x265 part keeps most of the processor busy, and Kinorascope runs more parts at once
  only where a single part leaves room. Encodes run below normal priority, so your own work stays responsive.
- To keep processors free for yourself, or to fix how many parts run at once, see [Settings → Encode](settings.md#encode).
- Every encode keeps its log after it has finished: **Open log** on the finished entry opens it.
