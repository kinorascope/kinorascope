# GoPro clips

Kinorascope can also re-encode the clips of a GoPro camera, which are often several times larger than they need to be. GoPro
clips have their own settings, their own analysis and their own learning, apart from your films, and every encode keeps what makes
a GoPro file special: its telemetry (GPS, motion), the recording date and the camera. Like everything else on the
[Encode](encode.md) page, the clips are only read; the encodes go to your encode folder.

<!-- screenshot: gopro-queue.png | The Encode queue with a demo trip folder "2026-03-13 Lake trip": several GoPro clips waiting, one with an AV1 suggestion and Accept, one with the suggestion to copy its video unchanged -->

## Adding clips

1. On the Encode page click **Add GoPro folder…**.
2. Choose a folder: one trip, or the folder that holds all your trips.
3. Kinorascope reads every MP4 file in the folder and its sub-folders and queues the GoPro clips with the GoPro settings.

A message sums up what happened, for example *12 GoPro clip(s) added · 3 other file(s) left out · 40 already queued or encoded · 0
not added*. Clips already in the queue or already encoded are skipped, so you can add the folder of all trips again after a new
trip and only the new clips are queued.

A GoPro clip you add another way — **Add files…** or drag and drop — is recognised too and gets the GoPro settings. A clip outside
the catalogue is named after its folder and its file, for example *2026-03-13 Lake trip · Waterfall*, and its source line starts
with the camera model.

## How a clip is recognised

A file is a GoPro clip when it carries GoPro's **telemetry track** — the data stream a GoPro camera records next to the picture
(GPS position and time, motion sensors). Any other file counts as a film; **Add GoPro folder…** leaves such files out. See
[Telemetry](glossary.md#telemetry).

## The GoPro settings

GoPro clips have their own section in [Settings → Encode → GoPro clips](settings.md#encode); the films' settings stay as they are.

| Setting | Default | What it does |
|---|---|---|
| **Encoders to try** | AV1 only | Which encoders Analyse & suggest tries; a new GoPro entry gets the first one. On GoPro clips AV1 reached the same VMAF at about half of x265's size. |
| **Speed** | **slow (AV1 preset 4)** | The x265 preset, with the AV1 preset it stands for: **fast (AV1 preset 8)**, **medium (AV1 preset 6)**, **slow (AV1 preset 4)**, **slower (AV1 preset 3)** or **veryslow (AV1 preset 2)**. **medium** is about 1.6 times faster than **slow** for a slightly bigger file. |
| **Required saving (%)** | 20 | A clip is only re-encoded when it gets at least this much smaller at the target quality; otherwise its video is copied unchanged. |

A new GoPro entry starts with the goal **Found by Analyse & suggest**, the first encoder to try at a CRF that suits most clips,
its sound copied unchanged and the VMAF check after the encode. The VMAF target and the rules of the suggestion are the same as
for films ([Analyse & suggest](analyse-and-suggest.md)).

## Analysing clips

Run [Analyse & suggest](analyse-and-suggest.md) for the clips as for films — tick them and click **Analyse ticked (N)**. A few
things work differently:

- **Short clips are measured whole.** A clip of up to a minute — or one no longer than its samples would be together — is one
  sample from start to end.
- **A trip learns from itself.** The next clip of the same folder starts its search at the middle of the answers of that trip's
  clips that reached the target (without such clips, of all your GoPro clips). Clips of the same trip and camera usually need
  similar settings, so their analysis is shorter.
- **Their own CRF ranges.** Sharp, clean 4K footage needs much higher CRFs than a film; a forest may need a very high AV1 CRF, a
  night scene a low one.
- **4K is measured twice:** with the 4K model of VMAF and as watched on a 1080p screen; the weaker result counts, because foliage
  and water look worse on a smaller screen than the 4K model says.
- **Learning is separate:** what Kinorascope learns from your encodes of GoPro clips does not change the suggestions for your
  films, and the other way round.

AV1 on 4K keeps the processor busy on its own, so a trip of many clips can take hours to analyse; it runs in the background.

## Clips that do not pay off

Some clips hardly shrink at a good quality — water, a waterfall, heavy foliage in motion. When a re-encode does not reach the VMAF
target with the required saving, the suggestion is to **copy the video unchanged**, for example *✦ Suggested: copy the video
unchanged — re-encoding does not reach VMAF 95 with at least 20 % saved (…); the MKV keeps the telemetry, the date and the
camera*.

When you accept it (per clip, or with **Accept all suggestions**), the clip's picture stays the original's, packet for packet, and
the MKV still gets the telemetry, the recording date and the camera like its re-encoded neighbours. The file stays about as big as
the original. You can also choose this yourself for any GoPro clip: tick **Copy the video unchanged (no re-encode)** in its
[settings](encode-settings.md); the video settings are then greyed out.

A copied clip's file has no encoder in its name (`Waterfall.mkv`), a re-encoded one does (`Waterfall [AV1].mkv`). A copy runs in
one piece, and the verification checks that every frame is the source's picture.

<!-- screenshot: gopro-copy.png | The editor of a demo waterfall clip with Copy the video unchanged (no re-encode) ticked, the video rows greyed out and the copy suggestion in the card -->

## What the MKV keeps

| What | How |
|---|---|
| **Telemetry and timecode** | Attached to the MKV as *GoPro telemetry.mov* (about 0.4 MB a minute), so nothing of the original's data is lost. |
| **Recording date** | Written into the MKV: the GPS time when the camera had it; otherwise the camera's clock when it fits the date at the start of the folder's name (up to 30 days later); otherwise that day. Name your trip folders like `2026-03-13 Lake trip` — camera clocks are often wrong. |
| **Camera** | The camera's model and settings (for example the lens) as tags — no serial numbers. |
| **HiLight marks** | The marks you set while filming become chapters (*HiLight 1*, *HiLight 2*, …), so a player can jump to them. |
| **Orientation** | A clip filmed with the camera turned sideways is encoded upright; a copied video keeps its rotation. |
| **Sound** | Copied unchanged (the default of a GoPro entry). |

The verification of a GoPro encode also checks that the telemetry is attached and that the recording date is the expected one; its
VMAF is measured over the whole clip when it is shorter than two minutes, otherwise at five places
([Encode](encode.md#the-verification)).

## Good to know

- Your GoPro folders do not need to be a library; Kinorascope only reads them and never changes, moves or deletes a clip.
- You replace or delete the original clips yourself, after you have compared the encodes.
- The output goes to a sub-folder of the encode folder named like the clip's folder (unless you chose otherwise in
  [Settings → Encode](settings.md#encode)).
