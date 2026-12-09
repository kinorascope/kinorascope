# Glossary

Short explanations of the video terms used in Kinorascope and in this guide, and of the few terms its online services bring. The terms
are listed alphabetically.

### API key

A secret code that lets a program use an online service in your name. Kinorascope uses your own keys: an Anthropic API key for the AI
assessment through the Anthropic API, and — in the Full edition — a TMDB API key. A key is stored encrypted so that only your Windows
account can read it, and it is sent only to its own service. Anthropic charges your API account for every call made with your key —
see [API cost](#api-cost).

### API cost

What a call through your Anthropic API key costs: Anthropic counts the [tokens](#tokens) sent and received and charges them at the
model's price. With Sonnet a film's assessment costs roughly a cent for an SD title and two for an HD one; these figures are approximate and
the real cost varies from film to film and with Anthropic's prices. Kinorascope never goes over the
daily and monthly limits you set; before each call it adds the most that call could cost — see [Claude usage](claude-usage.md).

### AV1

A modern video codec. It usually gives the same picture as H.265 in a noticeably smaller file, but encoding takes longer and some older
players and TVs cannot play it. Kinorascope encodes AV1 with the **SVT-AV1** encoder (through FFmpeg). See [Encode](encode.md).

### Bitrate

How much data a file spends on each second of video or sound, usually in kilobits per second (kb/s). A higher bitrate leaves more room
for detail, but the same bitrate can look very different in different codecs: a modern codec needs far less for the same picture.
Bitrate also changes from scene to scene — dark, still scenes need little, fast action and grain need a lot. See [Bitrate](bitrate.md).

### Codec

The method used to compress the picture or the sound, for example MPEG-4 ASP (DivX, Xvid), H.264 (AVC), H.265 (HEVC) or AV1 for video,
and AAC, AC-3, DTS or Opus for sound. The codec, not the file extension, decides how efficient a file is.

### Container

The file format that holds the video, the sound tracks, the subtitles and the chapters together: MKV (Matroska), MP4, AVI and others.
The same video can sit in different containers; changing the container without touching the video is a [remux](#remux).

### CRF

*Constant rate factor* — the quality setting of the x265 and SVT-AV1 encoders. A lower number means a better picture and a bigger file;
a higher number means a smaller file and a softer picture. The scale is not the same for both encoders (x265 0–51, AV1 1–63), so a CRF
of one cannot be compared with the other's. *Analyse & suggest* finds the CRF that reaches the quality you ask for — see
[Analyse & suggest](analyse-and-suggest.md).

### Data folder

The folder you chose at the first start. It holds everything Kinorascope creates: the catalogue, the captured frames, settings,
logs, downloaded helper tools and temporary work files. Your libraries are never used for this.

### Dolby Vision

A form of [HDR](#hdr) with extra picture information (dynamic metadata) for each scene. Files with Dolby Vision can play on many
devices only as the HDR10 picture underneath. When encoding, Kinorascope can keep Dolby Vision profile 8 or fall back to HDR10,
depending on the settings and the tools installed.

### Edition

Kinorascope comes in two editions built from the same source. The **Store edition** (the Microsoft Store) has TVmaze, Wikidata,
Plex Media Server and Claude through your own Anthropic API key; the **Full edition** adds TMDB and the use of your own Claude Code
installation, and with TMDB the [Film series](film-series.md) page. Everything else is the same — see
[Online services](online-services.md#the-full-editions-extras).

### Encode folder

The folder where Kinorascope writes the re-encoded and remuxed files. It must not be inside a library. You decide yourself whether a
new file replaces the original.

### Frame and key frame

A video is a series of still pictures, the frames (often 24, 25 or 30 per second). Most frames are stored as differences to their
neighbours; a *key frame* is stored complete, so a player can start there. Key frames are usually the largest frames in a file.

### H.264 and H.265

Two common video codecs. H.264 (AVC) is the most widely played; H.265 (HEVC) needs roughly half the bitrate of H.264 for a similar
picture and is used for most 4K and HDR video. Kinorascope encodes H.265 with the **x265** encoder (through FFmpeg).

### HDR

*High dynamic range* — video with brighter highlights and a wider range of colours than ordinary (SDR) video. The common kinds are
HDR10, [HDR10+](#hdr10), [Dolby Vision](#dolby-vision) and HLG. An HDR picture looks washed out when it is shown as if it were SDR,
so Kinorascope [tonemaps](#tonemapping) HDR frames before it measures them or shows them.

### HDR10+

HDR10 with extra picture information (dynamic metadata) for each scene. Kinorascope can carry it over into an H.265 encode when the
helper tool for it is installed.

### Library

A folder (with its subfolders) that holds your films or your series. Kinorascope reads libraries and never changes them — see
[Libraries](libraries.md).

### Loudness

How loud the sound seems to a listener, measured in LUFS (loudness units relative to full scale; values are negative, closer to 0 is
louder) by the EBU R128 method. *Momentary* loudness covers the last 0.4 seconds; the loudness of a whole film or a range is averaged
in a way that leaves out silence. LU is a difference in loudness. See [Bitrate](bitrate.md).

### Online service

A service on the internet that Kinorascope asks for something it cannot see in your files — the episodes of a show, the running time of
a film, an AI verdict on frames. Each one can be turned on or off; in the Full edition, several services that can do the same job are
asked in the order you choose. See [Online services](online-services.md).

### Preset

The speed setting of an encoder. A slower preset spends more time looking for ways to save data, so the file gets smaller at the same
quality; a faster preset finishes sooner with a somewhat bigger file.

### Remux

Copying the video and sound into a new [container](#container) without encoding them again. It is quick and loses no quality. It can
make a file with a damaged index playable again, but it never repairs a damaged picture.

### Resolution

The size of the picture in pixels: SD (standard definition, for example 720 × 576 or smaller), 720p (1280 × 720), 1080p (1920 × 1080,
Full HD) and 4K (3840 × 2160, also called 2160p or UHD).

### Score and tier

Kinorascope rates the picture quality of each title from 0.0 to 10.0 and puts the score into one of six tiers:

| Tier | Score |
|---|---|
| **Unwatchable** | 0.0 – 1.9 |
| **Bad (recorded off a screen)** | 2.0 – 3.9 |
| **Poor** | 4.0 – 5.4 |
| **Standard (SD)** | 5.5 – 6.9 |
| **Good (HD)** | 7.0 – 8.4 |
| **Excellent** | 8.5 – 10.0 |

A 10 is a reference copy: a better release of the film would add nothing. How the score is put together is explained on the
[film page](film-page.md#how-the-score-is-built).

### Source type

Where a copy most likely came from, as judged from its frames: **Screen recording** (filmed off a cinema screen with a camera),
**Screen recording, direct sound** (the same, with the sound taken directly), **Preview copy** (an early copy, often with a watermark),
**VHS** (a tape capture), **TV recording** (a broadcast recording), **From DVD**, **Web (re-encoded)** (a re-encoded stream),
**Web (original)** (an untouched download from a streaming service), **Blu-ray** (an encode from a disc), **Remux** (an untouched
disc copy) and **Upscale** (made from a source of lower resolution than the copy claims — not a film whose own master was finished at
a lower resolution, as many 4K releases are). Screen recordings, preview copies and VHS copies are the ones most
worth replacing.

### Telemetry

The GPS, speed and motion data a GoPro camera records next to the video, in its own track of the file. Kinorascope keeps it when it
encodes a GoPro clip — see [GoPro clips](gopro-clips.md).

### Test segment

A short piece of a film encoded with the chosen settings, so you can compare it with the original before you encode the whole film —
see [Encode settings](encode-settings.md).

### Tokens

The units in which Claude counts text and pictures — roughly three quarters of an English word, or a few hundred to a few thousand for
a frame, depending on its size. Calls through your API key are charged by tokens; a Claude plan's [usage limits](#usage-limits) count
them too.

### Tonemapping

Converting an [HDR](#hdr) picture into an ordinary (SDR) one that looks natural on a normal screen. Kinorascope does this for every
HDR frame it measures or shows, so that HDR and SDR titles are judged alike.

### Tune

An x265 option that adjusts the encoder for a kind of material, for example *grain* for films with heavy film grain or *animation*.

### Usage limits

In the Full edition, with your own Claude Code: a Claude plan allows a certain amount of use in a rolling five-hour window and in a
week. Kinorascope shows both and pauses its AI work before they run out — see [Claude usage](claude-usage.md). Calls through your
Anthropic API key do not count against a plan; the daily and monthly limits you set apply to them instead (see [API cost](#api-cost)).

### VMAF

*Video Multimethod Assessment Fusion* — a measurement developed by Netflix that predicts how close an encoded video looks to its
original, on a scale from 0 to 100; 100 means no difference. Kinorascope reads it as: 96 and above no visible difference, 93–96 very
hard to see, 90–93 small differences on a close look, 80–90 visible loss, below 80 clearly worse. It uses VMAF to find the right
[CRF](#crf) and to check every finished encode.

### x265 and SVT-AV1

The two encoders Kinorascope uses: **x265** makes H.265 video, **SVT-AV1** makes AV1 video. Both come with the FFmpeg build that
Kinorascope can download for you — see [Settings → Media tools](settings.md#media-tools).
