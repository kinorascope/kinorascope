# Bitrate

The **Bitrate** page (titled **Bitrate & sound**) shows how the video [bitrate](glossary.md#bitrate) and the
[loudness](glossary.md#loudness) of a film or an episode change from its first to its last frame. You see where a copy starves its
picture, how often it places [key frames](glossary.md#frame-and-key-frame), where the sound gets loud or stops, and — after a
re-encode — how the new file compares with the original. Files are measured when you ask, and only read.

The same graph is on every film and episode page, on the tab **Bitrate & sound**, and in the compare window of a finished encode.

<!-- screenshot: bitrate-overview.png | The Bitrate & sound page with the filter "Measured": the list of measured films with Big Buck Bunny (2008) selected, and its graph on the right — the overview strip, the video bitrate chart with its band and the file average, the loudness chart and the figures below -->

## What is measured

Measuring reads the whole file once, without decoding the picture:

- **The video:** the size of every frame and whether it is a key frame. Kinorascope keeps it **per second** by default (about
  30 KB per hour of video), or **per frame** (about 0.25 MB per hour) when you choose so — see
  [Settings → Storage](settings.md#storage).
- **The sound:** the momentary loudness of the **default audio track**, every 0.1 seconds, by the EBU R128 method. The other tracks are
  measured on request (or always, when you tick **Measure every audio track …** in **Settings → Storage**).

The result is kept in the data folder, so a graph opens at once the next time. A graph belongs to the file as it was measured: it
is the file's graph only while the file on disk has the same size and last write time (see
[Outdated graphs](#outdated-graphs-and-the-earlier-file)).

## What you see

- **Remove unneeded graphs…** and a refresh button at the top right.
- **The measurement line:** what is being measured, for example *Measuring Sintel (2010): 45 % · 0:12 left · 3 waiting*, with a bar
  and **Stop all**; otherwise *No measurement running.* If a measurement failed, the line says so.
- **The filters:** **Measured** (the default), **Outdated**, **Not measured** or **All**; a library choice (**All libraries**, each
  library, and **Outside the catalogue** for encodes and other files measured outside your libraries); and **Search** (a title or
  any part of the path).
- **The storage summary**, for example *230 graphs · 6.4 MB · 2 may go (40 KB)*.
- **The list** on the left and **the graph** of the selected row on the right. Drag the bar between them to make either wider.

### The list

| Column | What it shows |
|---|---|
| **Title** | The film or episode. A film in several files is one row. |
| **Graph** | *Measured*, *Not measured*, *Outdated* (the file changed after it was measured) or *File gone*. |
| **Min** | The weakest minute of the file: the lowest average bitrate of 60 seconds in a row. (A single second would nearly always be a black one.) |
| **Average** | The average video bitrate of the whole file. |
| **Max** | The highest single second of the file. |
| **Stored** | How much space the graph takes in the data folder. |

Click a column header to sort by it. The number columns sort by their value, so *950 kbps* comes before *12.30 Mbps*. Hover over
**Min** and **Max** for a short explanation.

The list is empty with **Measured** until you measure something: choose **All** to pick any film or episode.

## Common tasks

### Measure a film or an episode

1. Select it in the list (filter **All** or **Not measured**), or open its film page and the tab **Bitrate & sound**.
2. The panel says *Not measured yet* and how long it will take: *Measuring reads the whole file once — about … for this file —
   and keeps the result for the next time. The file is only read.*
3. Click **Measure bitrate & sound**, or **Measure every frame** to keep every frame of this file (see below).
4. The panel shows *Measuring…* with a bar and the time left. You can leave the page; the graph is there when it is done.
   **Cancel** stops it.

Measurements run one after another in the background, in the *measurement line*. A file that waits shows *Waiting in the measurement
line (… before it).*

For a film in several files, each part is measured; until all are, the panel says how many parts are measured.

### Measure a whole season

On an episode, **Measure the whole season** puts every episode of its season that has no graph yet into the measurement line, one
after another. A message tells how many were added.

### Measure automatically

In [Settings → Storage](settings.md#storage) you choose whether Kinorascope measures by itself:

- **Measure the new and replaced films and episodes after Sync libraries** — on by default.
- **Measure the original and the encode when an encode finishes** — on by default, so **Compare bitrate…** is ready.

### Measure again, another track, every frame

- **Measure again** reads the file once more with the current settings (how fine to keep it and which tracks).
- **Sound** — when the file has more than one audio track, choose the track whose loudness is drawn. A track that was not measured is
  marked *not measured*; **Measure this track** reads the file again only for its sound.
- **Measure every frame** — shown for a graph kept per second. It reads the file again and keeps every frame, so single frames show
  without reading the file each time you zoom in.

## Reading the chart

The chart has three parts on one time line:

1. **The overview strip** at the top shows the whole file, with the part in view marked. Click outside the marked part to jump there,
   or drag the marked part to move it.
2. **The bitrate chart** — *Video bitrate (Mbps)*. When a point stands for more than a second, the **line** is the average of each
   piece of time and the **band** around it reaches from its lowest to its highest second; the caption says how long each point is,
   for example *each point is the average of 30 s · band: the lowest to the highest second*. A dashed reference line marks the
   *file average*. For a film in several files, the start of each part is marked *part 2*, *part 3* ….
   The height of the chart follows what is drawn in view — the lines of both files and the band of this file — so that the lines
   fill it. The rarest peaks of the band (the highest 2 % of its seconds) may reach above the top: they are cut there and marked with a
   small ▲; point at it to read the second's value, or zoom in — the chart measures its height again for the part in view.
3. **The loudness chart** — *Loudness (LUFS)*. The band reaches from the quietest to the loudest moment of each point. A reference
   line marks the loudness of the *whole file*. Silence is drawn at the bottom; if the sound ends before the picture, the chart marks
   *no sound after …*.

### Zoom and move

| Action | What it does |
|---|---|
| Mouse wheel | Zooms in or out at the pointer. |
| Drag | Moves the view left or right. |
| `Shift` + drag | Zooms into the range you drag over. |
| Double-click | Shows the whole file. |
| `←` `→` | Moves the view by a tenth of its width. |
| `+` `−` | Zooms in or out around the middle. |
| `Home` | Shows the whole file. |

Click the chart first so it takes the keys (on a film page, `←` `→` go through the title's frames until then). Above the chart,
**Whole file**, **10 min**, **1 min** and **10 s** set the width of the view around its middle, and **From** … **to** … **Show**
shows an exact range (type the times as `h:mm:ss`; the narrowest view is 2 seconds).

### Single frames

When you zoom in far enough that every frame gets its own bar — usually ten seconds or less — the bitrate chart becomes
*Frame size (KB)*: *each bar is one frame · ▲ key frame*. Key frames are marked with a triangle. The loudness chart then shows the
momentary loudness every 0.1 seconds.

For a graph kept per second, Kinorascope reads the frames of the range in view from the file (*reading the frames of this range
from the file…*), up to three minutes at a time. That works only for a title in one file and only while the file on disk is still
the one measured; otherwise the caption says *single frames need the file as it was measured, or Measure every frame* (for a film
in several files, use **Measure every frame**).

### Hover

Point at the chart to see one crosshair over both charts and a tooltip with the time (and the frame number when zoomed in), the
bitrate or frame size, the average with its lowest and highest second, and the loudness. While the file is the one measured, the
tooltip also shows a small picture of that moment.

<!-- screenshot: bitrate-frames.png | The graph of Big Buck Bunny (2008) zoomed in to ten seconds: one bar per frame with ▲ on the key frames ("each bar is one frame · ▲ key frame"), and the tooltip of frame 9,447 with its size, its loudness and a small picture of that moment -->

### The figures

Below the chart, cards show the figures of the range in view: **Average bitrate in view**, **Highest second** and **Lowest second**
(with their times), **Weakest minute** (with its start), **Largest frame** (when single frames are known), **Loudness in view**
(gated, as EBU R128), **Loudest moment** and **Key frames in view** (their number and how often one comes, for example *one every
2.0 s*). When a second file is drawn, each card also shows its value.

### The status line

At the bottom, the status line says whether the graph *Matches the file on disk* (green), when it was measured and how long it took,
the video (codec, size, frame rate, frames, file size), how much the graph takes and how fine it is kept, the loudness of the whole
file with its loudness range, and — when the sound ends more than a few seconds before the picture — where it ends.

**Export CSV** writes the values of the range in view to `bitrate.csv` in a new folder under `exports` in the data folder, and shows
it in Explorer: one row per frame when the frames of the range are known and the view is ten minutes or shorter, otherwise one row
per second or per point, with the loudness and, when shown, the second file's value.

## Outdated graphs and the earlier file

Kinorascope compares each graph with the file on disk (its size and last write time), not with the catalogue — so it notices a
replaced file even before you run **Sync libraries**.

- **Outdated.** When the file changed after it was measured, the graph is greyed and a note says *This graph is outdated* with the
  old and new size and date: *The graph below belongs to the earlier file — measure the new file to see its own.* Click
  **Measure the new file**.
- **The earlier file.** After you measure the new file, the old graph is kept as the *earlier file*. Tick
  **Show the earlier file (dashed)** to draw it dashed over the new one — useful when you replaced a copy with a better one.
- **File gone.** When the file is no longer there, the note says *The file is gone*; the graph stays for reference.

## Remove unneeded graphs…

Graphs are small, but they stay until you remove them. **Remove unneeded graphs…** (on this page and in
[Settings → Storage](settings.md#storage)) lists only the graphs of films that are in no library any more and whose file is gone,
files outside the catalogue that are gone and are no encode of a film in your libraries, and second graphs of one file: an encode
measured in the encode folder and measured again after you put it into its library.

The dialog **Remove unneeded graphs** shows each graph with why it may go, its size and when it was measured, and asks
*Remove these graphs (…)? Their films are in no library any more, or the same file has its own graph in a library. The files
themselves are not touched.* **Remove** removes exactly those; **Cancel** keeps everything. If nothing may go, a message says so.

When you move an encode from the encode folder over its original, its graph goes with it: the next measurement of that film (after
**Sync libraries**, for example) takes the encode's graph over instead of reading the file again, and the film shows the encode as the
file now and the original as the earlier file.

The graphs of a replaced original, of an earlier file and of an encode stay as long as the film is in a library — they are the
comparison. **Remove missing items** on the [Libraries](libraries.md) page also removes the graphs of the entries it removes (a film
replaced under another name keeps its graphs).

## Compare bitrate…

On the [Encode](encode.md) page, a finished encode has **Compare bitrate…**. It opens a window, *Bitrate & sound — …*, with the
encode and its original on one time line: the encode drawn solid, the original dashed (**Show the original (dashed)** turns it on
and off). The figures show both values, so you see at a glance where the encode spends less and whether the sound is the same.

If the encode is not measured yet, the window offers **Measure bitrate & sound**, which measures the encode and, when needed, the
original. If only the original is missing, the encode's graph is shown with the note *The original is not measured yet — measure
it to see both files in one graph.* and **Measure the original**, which reads only the original. **Measure again** reads both
again. When the original's place now holds another file (because you replaced it with the encode), the window uses the graph
measured before the replacement and says so; if the original was never measured before, its graph can no longer be made.

<!-- screenshot: bitrate-compare.png | The compare window "Bitrate & sound — Tears of Steel (2012)": the encode solid, the original dashed, the figures with "Original: …" lines -->

## Good to know

- Measuring only reads the file; its temporary work files go to the data folder.
- A film page loads its graph only when you open the tab **Bitrate & sound**.
- The graph needs FFmpeg and FFprobe (see [Settings → Media tools](settings.md#media-tools)).
