# Compare window

The compare window shows the same frame of the original and of the encode, so that you can judge the quality with your own eyes
before you replace anything. It opens from two places on the [Encode](encode.md) page: **Compare** on a try of a
[test segment](encode-settings.md#test-segment), and **Compare with the original…** on a finished encode, which covers the whole
film.

<!-- screenshot: compare-wipe.png | The compare window of Brightwater Protocol (2019) in Wipe mode at Fit (107 %), frame 361 of 3,601: the original left of the yellow divider and the encode right of it, labelled Original and Encoded -->

## What you see

- **The title**: *Compare — Sintel · try 2* for a test segment, *Compare — Sintel · original and encode* for a finished film.
- **The toolbar**: the mode, the zoom and the current zoom in percent; the buttons to move through the film; **Worst frame** (test
  segments); **Switch (Space)** (in **Toggle** mode); and a line with the frame, the time and — for a test segment — the frame's
  VMAF, for example *Frame 233 of 480 · 0:41:19.708 · VMAF 93.4*. A small spinner turns while a frame is being read.
- **The picture area** with the labels **Original** and **Encoded**.
- For a test segment, **the VMAF graph** — *VMAF per frame — click to jump*.
- **The slider** through the frames, notes about HDR or the frame rate, and a line with the mouse and keyboard controls.

## Modes

| Mode | What it shows |
|---|---|
| **Wipe** | The original left of a divider, the encode right of it. Drag with the left mouse button to move the divider; drag with the right button to move the picture. |
| **Side by side** | Both pictures next to each other, always at the same zoom and the same place. A small cross marks the pointer's spot in the other picture. |
| **Toggle** | One picture at a time; **Space** or **Switch (Space)** changes between original and encode. Small differences jump out when you switch on the same spot. |
| **Difference ×4** | The difference in brightness between the two pictures, made four times stronger, in grey. Black means identical; bright spots show where the encode differs. |

<!-- screenshot: compare-side-by-side.png | Side by side mode of Tears of Steel at 400 % with the pointer cross on a face in both pictures -->

## Zoom and moving the picture

- **Mouse wheel** — zooms in or out at the pointer: the spot under the pointer stays under it.
- **Drag** — moves the picture (in **Wipe**, drag with the right button; the left button moves the divider).
- **Double-click** — fits the picture into the window again.
- **The zoom list** — **Fit**, **100 %**, **200 %**, **400 %**, or **Custom** after you zoomed with the wheel. **100 %** shows one
  pixel of the film per pixel of your screen; from there on the pixels are drawn sharp, so you see exactly what the encoder did.

All views share one zoom and one place: switching the mode keeps the same spot in the middle. The picture never slides out of the
window.

## Moving through the film

| Key or button | What it does |
|---|---|
| `←` / `→`, **Previous frame (←)** / **Next frame (→)** | One frame back or forward. |
| `Shift+←` / `Shift+→` | One second back or forward. |
| `Page Up` / `Page Down`, **10 s back (Page Up)** / **10 s forward (Page Down)** | Ten seconds back or forward (the buttons are shown for a finished film). |
| `Space` | Switches between original and encode in **Toggle** mode. |
| The slider | Any frame; a click beside the knob moves ten seconds. |

## Test segment: worst frames and the VMAF graph

A test segment knows the VMAF of every one of its frames:

- The window opens at the **worst frame** of the segment.
- **Worst frame** jumps to the frame with the lowest VMAF; click again for the next worst place (one that is not right next to the
  current one), so repeated clicks walk through the weak spots.
- **VMAF per frame — click to jump** draws the VMAF of every frame from left to right; dips are the weak frames. Click the graph
  to jump to that frame. A line marks the frame shown.

## A whole finished film

**Compare with the original…** opens the whole film: the slider runs from the first to the last frame, and the window opens a
tenth into the film (the first frames are often black). Both files are read first, so that each picture is taken from the same
frame of each file — the encode and the original always show the same frame at the same place. VMAF per frame is not measured over
a whole film, so there is no graph and no **Worst frame** here; the verification of the encode has measured VMAF on samples
already ([Encode](encode.md#the-verification)).

If the frame rate is variable or unknown, a note says *The frame rate is variable or unknown — the two pictures can be a frame
apart.*

<!-- screenshot: compare-segment-graph.png | The compare window of a Big Buck Bunny test segment in Toggle mode with the VMAF graph below, the cursor on a dip -->

## Good to know

- **HDR** frames are tonemapped for the screen, so they look natural on a normal display; the VMAF of an HDR test segment is
  measured on the tonemapped frames and is approximate ([Tonemapping](glossary.md#tonemapping)).
- The window only reads: nothing here changes the encode or the original.
- The frames shown are kept as temporary files in the data folder. They are removed when a film is encoded without warnings, or
  with **Settings → Storage → Clean temporary files…**, and made again the next time you open the window.
- You can keep several compare windows open at the same time, for example for two tries of a test segment.
