# Encode settings

When you select a waiting film on the [Encode](encode.md) page, its settings open on the right: what the encode aims for, which
encoder and speed it uses, which sound and subtitle tracks go into the new file, and what Kinorascope expects of the result.
Every film has its own settings; a new film starts with the defaults from [Settings → Encode](settings.md#encode).

<!-- screenshot: encode-settings-simple.png | The editor of Sintel (2010): Goal, Speed, Encoder and Audio, the language tick of its sound, the track list with its one MP3 track copied, and Default audio -->

## What you see

From top to bottom:

- the title and a line about the source (resolution, codec, sound, length, chapters), with **Show the original in Explorer** and
  **Open in the catalogue**;
- **Settings** — the simple choices: **Goal**, **Speed**, **Encoder**, **Audio** and, for HDR10+ or Dolby Vision sources, **HDR10+
  / Dolby Vision**. **How settings affect the result** opens the [guide window](analyse-and-suggest.md#the-guide-window);
- **Languages** and **Tracks** — which sound and subtitle tracks go into the encode, and **Default audio** / **Default subtitles**
  — the tracks a player starts with;
- **Analyse & suggest** — measures the right quality for this film ([Analyse & suggest](analyse-and-suggest.md));
- **Test segment** — encodes a short piece with these settings;
- **Advanced settings** — a tick that shows the exact values behind the simple choices;
- **Estimate**, **Expected quality**, notes, and **Output:** (where the file will be written);
- **Save**;
- **Command** — the exact command lines Kinorascope will run, with **Copy**.

Every change rebuilds the estimate, the expected quality and the command after a short pause.

### What is saved when

| What you change | Saved |
|---|---|
| A language or a track ticked or unticked, **Default audio**, **Default subtitles** | at once, for this film |
| Goal, speed, encoder, quality (CRF), sound, HDR choice, VMAF check, advanced values | with **Save**, for this film (a toast says *Saved*) |
| **Accept this CRF** / **Use** in the analysis | at once, for this film — with every other change in the editor |

Everything here is for this film only. Films added later start with the defaults in [Settings → Encode](settings.md#encode). Until
**Save**, the editor says *Changes not saved yet* in orange. Unticking a sound or subtitle track after **Accept this CRF** keeps the
accepted encoder, speed and CRF: tracks do not change the picture, so the suggestion stays *accepted*.

**Unsaved changes.** Selecting another film, clicking **Start queue**, or accepting the open film's suggestion in its queue row (or
with **Accept all suggestions**) while the editor holds changes not saved asks *You have unsaved changes for …*: **Save** (for that
film), **Don't save**, or **Cancel** (you stay on the film; the queue does not start, the suggestion is not accepted). The queue always
encodes what is saved. After a suggestion is accepted in the row, the editor shows the accepted CRF and **Found by Analyse & suggest**.

While a film is being encoded its settings cannot be changed. Selecting another film keeps a running analysis going, but stops a
running test segment.

## Goal

The goal sets the quality value (CRF) of the encode. CRF means *constant quality*: lower is better and larger; about 6 steps up
halve the file with x265. See [CRF](glossary.md#crf).

| Goal | What it does |
|---|---|
| **Best quality** | CRF 20 for 1080p (2 higher for 4K, 1 lower for 720p and smaller). |
| **Balanced (recommended)** | CRF 21 for 1080p, adjusted the same way. |
| **Smaller file** | CRF 23 for 1080p, adjusted the same way. |
| **Target size** | You type the size in GB; the quality follows (lower on hard films). With x265 the encoder makes two passes to reach it: about 1.4× the time, in one piece, so it cannot continue later after a stop. With AV1 it is a single pass. Not available with Intel Quick Sync. |
| **Found by Analyse & suggest** | The CRF the analysis measured for this film. It is set when you accept a suggestion. |

With AV1 the same goals use AV1's own scale ([AV1](#encoder)).

## Speed

The speed is the encoder's preset: slower means a little better quality and a slightly different size for much more time.

| Speed | What it does |
|---|---|
| **Fit in the time budget (automatic)** | Uses the slowest preset that keeps the encode within your time budget (**Settings → Encode → Time budget (× film length)**, 2 by default: a 2-hour film in at most 4 hours). The estimate names the preset it chose. With the goal **Found by Analyse & suggest** the preset stays the one the analysis measured. |
| **Fast (x265 medium / AV1 preset 6)** | Fastest of the fixed choices. |
| **Balanced (x265 slow / AV1 preset 4)** | A good middle. A new film starts with it. |
| **Thorough (x265 slower / AV1 preset 3)** | Slowest; rarely worth it. |

The speed you save is the one you see when you open the film again. When you open it, **Fit in the time budget** keeps the preset
it chose before; it chooses again once you change the speed, the goal or the encoder. A preset you pick in the advanced settings
moves the speed to the matching choice (**fast** and **veryslow**, which only the advanced settings offer, show as the nearest one:
**Fast (x265 medium / AV1 preset 6)** and **Thorough (x265 slower / AV1 preset 3)**) and is never replaced by the time budget.
With a fixed speed, changing the goal or the encoder keeps the preset.

If the estimate is longer than your time budget, the editor warns *This takes longer than your time budget — choose a faster
speed, or keep it if quality matters more.*

## Encoder

| Encoder | Output name | Good to know |
|---|---|---|
| **x265 — CPU, best quality per GB** | ` [x265]` | H.265 on the processor. Keeps HDR10, HDR10+ and Dolby Vision. |
| **AV1 — CPU, often smaller, faster** | ` [AV1]` | SVT-AV1 on the processor. CRF from 1 to 63 on its own scale (x265 CRF 21 is about AV1 18, x265 23 about AV1 23); tune and extra x265 parameters are not used. Keeps HDR10, but not HDR10+ or Dolby Vision. |
| **Intel Quick Sync — about 4× faster, larger files** | ` [HEVC]` | H.265 on Intel graphics with Quick Sync. Constant quality only (no target size); keeps HDR10 but not HDR10+ or Dolby Vision. |

When you switch between encoders, a quality you set yourself is converted to the other encoder's scale.
[Analyse & suggest](analyse-and-suggest.md) tries x265 and AV1 by default and chooses the encoder too. See also
[x265 and SVT-AV1](glossary.md#x265-and-svt-av1).

## Audio

| Choice | What it does |
|---|---|
| **Keep every track as it is** | Every kept sound track is copied unchanged. |
| **Convert lossless, DTS and large tracks** | Lossless tracks (such as TrueHD, DTS-HD MA, FLAC, PCM), DTS and tracks above 640 kbit/s are converted; smaller lossy tracks (AC-3, E-AC-3, AAC, Opus, MP3) are copied. This is the default. |

With conversion a second list chooses the format: **AC-3 640k / 224k**, **E-AC-3 640k / 224k**, **Opus 320k / 160k** or **AAC 448k
/ 192k** (the first bitrate for surround, the second for stereo). AC-3 plays everywhere, also over ARC and S/PDIF.

Good to know:

- 7.1 sound becomes 5.1 when converted: the two rear channels are mixed into the side ones — no sound is lost, only the direction it
  comes from.
- Dolby Atmos and DTS:X are lost by a conversion: the height and the exact place of sounds above and around you. Every sound stays in
  the 5.1 mix. This only matters with Atmos equipment (an Atmos receiver or soundbar, or Atmos for headphones); on stereo or plain 5.1
  you hear the 5.1 mix anyway. To keep it, choose **Keep every track as it is**.
- A converted track whose title named the old format (for example *DTS-HD MA 5.1*) gets a new title; other titles (*Commentary*)
  stay.
- Converting a 3–5 Mbit/s lossless track to AC-3 640k saves 2–3 GB on a 2-hour film.

## HDR10+ / Dolby Vision

This row appears only when the source has HDR10+ or Dolby Vision. **Keep HDR10+ / Dolby Vision** keeps them where possible; **Fall
back to HDR10** keeps only the HDR10 base. HDR10 and HLG are always kept as they are. See [HDR](glossary.md#hdr),
[HDR10+](glossary.md#hdr10) and [Dolby Vision](glossary.md#dolby-vision).

- **HDR10+** is kept with x265 when *hdr10plus_tool* is installed ([Settings → Media tools](settings.md#media-tools)) and the
  FFmpeg build supports it. Such an encode runs in one piece.
- **Dolby Vision profile 8** is kept; it sets a bitrate ceiling of its own.
- **Dolby Vision profile 7** is converted to profile 8.1; this needs *dovi_tool* (Settings → Media tools).
- **Dolby Vision profile 5** has no HDR10 base and cannot be re-encoded without wrong colours — Kinorascope refuses it.
- **AV1** and **Intel Quick Sync** keep only the HDR10 base.

When a tool is missing or HDR10+ / Dolby Vision cannot be kept, a note under **Expected quality** says what happens and what to
download.

## Languages and tracks

**Languages** lists every language found in the file, separately for **Audio** and **Subtitles** (for example *eng (2)*, *unknown*
for tracks without a language). Every language is kept by default. A language tick shows its tracks: ticked — all of them go into
the encode, empty — none, filled — some. A click ticks or unticks all of its tracks.

**Tracks** lists every sound and subtitle track with what will happen to it and its size: copied (*🔊 #2 eng TrueHD 7.1 — copied ·
7.00 GB*), converted (with the new format, channels and bitrate, and its new size against its size in the original, for example
*🔊 #1 eng TrueHD 7.1 → AC-3 5.1 640k · 0.66 GB instead of 6.99 GB*) or left out (*— left out · 2.39 GB*, the size it would have
taken). Untick a track to leave it out — the line is struck through and its language above follows at once. A ticked track stays
even when its language is unticked.

- At least one sound track always stays: if you untick them all, the default track (or the first) is kept and the editor says so.
- Subtitles are copied as they are.
- The languages left out of films added later are set in [Settings → Encode](settings.md#encode).

**Default audio** and **Default subtitles** choose the track a player starts with. *Automatic — …* (it names the track)
follows the default languages in [Settings → Encode](settings.md#encode), otherwise the file's own marks; you can also pick any
kept track, and for subtitles *none (subtitles off)*. **Default subtitles** appears only when a subtitle track is kept. The
default track's line in **Tracks** ends with *default*. The choice is saved at once, like the ticks.

<!-- screenshot: encode-settings-tracks.png | The Languages ticks of Tears of Steel with one subtitle language filled (some tracks) and the Tracks list showing a converted sound track and an unticked subtitle -->

## Analyse & suggest

Instead of choosing a CRF yourself, let Kinorascope measure it: set the **VMAF target**, then click **Analyse & suggest**. It
encodes samples of the film at several CRF values and suggests the one that keeps your target. **Accept this CRF** puts it into
the settings. See [Analyse & suggest](analyse-and-suggest.md) for everything it does.

## Test segment

A test segment encodes a short piece of the film with the current settings before you encode the whole film. Its size and time are
projected onto the whole film, VMAF shows its quality and **Compare** shows its frames.

1. Move the slider to the place you want to test (it starts 30 % into the film), or click **Random** for a place between 10 % and
   90 % of the film. The text beside it shows the range, for example *0:41:10 – 0:41:30 (20 s)*.
2. Set **Length (s)** (5 to 60 seconds, 20 by default).
3. Click **Encode segment**. The status shows the step, the frame and the speed; **Cancel** stops it.

Every run is a *try* in the table below, the newest first:

| Column | What it shows |
|---|---|
| **#** | The try's number. |
| **Settings** | The encoder, CRF (or target size) and preset in short, for example *CRF 21 · slow*, *AV1 CRF 18 · preset 4*, *slow · 2-pass* or *Quick Sync · ICQ 18*. |
| **Video size** | The size of the video of the whole film at these settings — without sound and subtitles — and its change against the original's video. |
| **Film time** | The encode time of the whole film, as a multiple of its length, and the speed on your PC. |
| **VMAF / 1 % low** | The mean VMAF and the VMAF of the worst 1 % of frames (≈ marks HDR, where it is approximate). |
| **Compare** | Opens the [compare window](compare-window.md) at the try's worst frame. |
| **Use** | Loads the try's settings into the editor and opens the advanced settings; click **Save** to keep them. |

After a test segment the estimate is *measured on a test segment* instead of rough. The tries also appear in the analysis chart
and in the guide window. The table belongs to the open editor: selecting another film clears it.

<!-- screenshot: encode-settings-segment.png | The Test segment section of Big Buck Bunny with the slider, Length (s) 20 and a table of three tries -->

## Advanced settings

Tick **Advanced settings** to see and change the values behind the simple choices. The simple choices set them: the goal sets the
CRF, the speed sets the preset. For a GoPro clip whose video is copied unchanged they are greyed out.

| Setting | What it does |
|---|---|
| **CRF / quality** | The quality value: 0–51 for x265 (lower = better and larger), 1–63 for AV1. Rule of thumb for x265: 1080p 20–23, 4K 22–25. |
| **Preset** | The x265 names: **fast**, **medium**, **slow**, **slower** or **veryslow**. With AV1 the hint beside it names the AV1 preset (8, 6, 4, 3 or 2). |
| **Tune** | x265 only: none, **grain** (keeps film grain, larger file) or **animation**. |
| **VBV max / buffer** | An optional bitrate ceiling in kbit/s for players with limits: **Maximum rate (kbit/s)** and **Buffer (kbit)**; both are needed. Dolby Vision sets it by itself. |
| **Extra x265 parameters** | x265 only: `key=value:key=value`, for example `psy-rdoq=2:no-sao`. Options that read or write files are not allowed. |
| **Measure VMAF on 5 samples after the encode** | The verification measures VMAF at 5 places of the finished film (on by default). |

Kinorascope adds a few recommended x265 parameters of its own (for example to protect dark scenes); you see them in the command.

## Estimate

The estimate gives the expected size and its change against the original, the encode time and how many times the film's length it
takes, the speed, and the slowest preset within your time budget, for example *≈ 1.84 GB (-58 %) · ≈ 1 h 35 min (1.6× the film
length) at ≈ 21 fps · slowest preset within the time budget: slow*. It is rough until a test segment or Analyse & suggest has
measured this film on your PC; it then ends with *measured on a test segment* or *measured by Analyse & suggest* — the measurement
of exactly these video settings (encoder, speed, CRF). Another CRF than the measured ones is rough again.

Below it the file is split into its parts, always with the tracks ticked now:

| Part | What it shows |
|---|---|
| **Video** | The expected video and its change against the original's video, for example *≈ 11.47 GB (-84 % of the original's video, 73.24 GB)*. |
| **Sound** | The sound tracks that stay, copied or converted, for example *7.00 GB · #2*. |
| **Subtitles** | The subtitle tracks that stay, for example *6.5 MB · #4*. |
| **Left out** | What the unticked tracks take in the original, for example *2.81 GB · #1, #3, #5, #6, #7* (only when you left any out). |

Sound can be a large part of a film: a lossless track such as TrueHD often takes several GB, while a converted AC-3 640k track of
a two-hour film takes about 0.6 GB.

Under it a note says whether the encode runs in parts of 5 minutes (it continues after closing the app or a crash) or in one
piece, and why ([Encode](encode.md#encodes-in-parts--nothing-lost-when-you-close)).

## Expected quality

How much worse than the original will the encode be? The video line reads the measured VMAF, for example *Video: VMAF 95.2 → ≈
95.2 % of the original (very hard to see; 0.8 JND below the original) — measured by Analyse & suggest*. A JND (*just noticeable
difference*) is about 6 VMAF points — the step at which viewers start to see a change. Until the film is measured with these
settings the line says *Video: not measured for these settings yet*.

| VMAF | How Kinorascope reads it |
|---|---|
| 96 and more | no visible difference |
| 93 – 96 | very hard to see |
| 90 – 93 | small differences on a close look |
| 80 – 90 | visible loss |
| below 80 | clearly worse |

Every kept sound track is shown as **Original:** and **New file:** — the format as its makers name it (for example *Dolby Digital
Plus with Dolby Atmos (E-AC-3)*), the channels (*2.0 stereo*, *5.1 surround – 6 channels*, *7.1 surround – 8 channels*), the
bitrate, lossless or lossy, and the bit depth and sample rate when the file tells them (*lossless · 24-bit / 48 kHz*). A copied
track says *copied unchanged — identical to the original*. Below a converted track, in orange, what it loses — *Dolby Atmos is lost
…*, *7.1 becomes 5.1 …* — and its sound quality: *transparent for most listeners*, *good — differences possible on very good
equipment* or *differences can be audible* (*Lossless becomes lossy: …* for a lossless track). There is no objective score for sound,
so this is judged from the format and bitrate per channel, based on public listening tests.

Warnings in orange (an HDR fallback, a kept sound track) and errors in red (settings that cannot be used) appear below.

## Buttons

| Button | What it does |
|---|---|
| **Save** | Stores this film's settings (goal, speed, encoder, quality, sound, advanced settings) — this film only. Ticked tracks and languages are already saved. |
| **Copy** | Copies the command lines to the clipboard. |
| **How settings affect the result** | Opens the [guide window](analyse-and-suggest.md#the-guide-window) with what was measured on this film. |
| **Show the original in Explorer** | Shows the source file in Explorer. |
| **Open in the catalogue** | Opens the film's page. |

## The exact command

**Command** shows every command line Kinorascope will run for this film — FFmpeg for the sound, the subtitles and the video, and
mkvmerge for putting it together — exactly as they will run. You do not need it; it is there so that nothing is hidden. **Copy**
copies it.
