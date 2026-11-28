# Architecture

Kinorascope is a Windows desktop application in C# on .NET 10 with WPF and WPF-UI. It follows domain-driven design with ports and
adapters: a pure domain model, use cases that talk to the outside world only through interfaces, and adapters for the file system,
the database, the media tools and the AI.

## Projects

| Project | Role |
|---|---|
| `Kinorascope.Domain` | The model, without any I/O: libraries, items and files with the naming parsers and the scan interpreter; analyses, frames, scores and AI verdicts; analysis jobs; usage and the quota guard; series completeness and film series; encode settings, suggestion rules and policies; file health; bitrate profiles. |
| `Kinorascope.Application` | One handler per use case, the ports (interfaces) it needs, and the background lines: the analysis job runner, the encode queue, *Analyse & suggest* and the bitrate measurement line. |
| `Kinorascope.Infrastructure` | File system (the guarded writer, the read-only guard, the folder scanner), settings, the frame store, processes (job objects, priority), the physical-disk limiter, the TMDB client. |
| `Kinorascope.Infrastructure.Persistence` | EF Core with SQLite (`catalog.db3`, WAL), migrations, repositories and read models; the Plex database reader (read-only). |
| `Kinorascope.Infrastructure.Media` | FFprobe / FFmpeg adapters: probing, frame capture with HDR tonemapping, picture metrics, file health checks, encodes in stages with mkvmerge, VMAF, verification, the bitrate profiler, helper-tool downloads. |
| `Kinorascope.Infrastructure.ClaudeCli` | The adapter for `claude -p`: an isolated call with structured output; the usage limits are read from the tool's stream. |
| `Kinorascope.Desktop` | The WPF shell: pages, view models (MVVM), charts, themes and the string resources. |

Dependencies point inwards — Desktop and the Infrastructure projects depend on Application, Application on Domain, Domain on nothing.
Architecture tests enforce it.

## Rule #1 — the libraries are only read

The folders the user adds as libraries are never written, renamed, moved or deleted. Every write goes through one guarded writer
that first asks a read-only guard whether the target lies inside a library; an architecture test scans the source so that no other
code calls a file-changing API. The one exception is an extension change the user confirms file by file from the *Health* page. The
data folder can never lie inside a library; re-encodes go to a folder the user chooses outside the libraries.

## Data folder

Chosen at the first start; everything the application writes lives here.

| Path | Content |
|---|---|
| `catalog.db3` | The catalogue: libraries, items, files, analyses, jobs, usage, encodes, health records, bitrate graphs. |
| `frames\` | Captured still frames, indexed per library and item. |
| `logs\` | Application, job and encode logs. |
| `temp\` | Parts of resumable encodes, test segments, bitrate measurements. |
| `exports\` | CSV, HTML and dataset exports. |
| `tools\` | Helper tools downloaded on request (FFmpeg, MKVToolNix, …). |
| `cli-cwd\` | The empty working folder of the Claude Code calls. |
| `settings.json` | Settings; a TMDB key is stored encrypted with Windows DPAPI. |

## The quality score

A score from 0.0 to 10.0 per title, from three parts weighted per library profile (SD or HD):

1. **Technical** — the file's facts from FFprobe: resolution, codec, bitrate per pixel, audio.
2. **Metrics** — FFmpeg filters on a few frames placed reproducibly over the film (HDR tonemapped first): blockiness, blur and the
   luma levels (lifted blacks are typical of a camera recording).
3. **AI** (optional) — Claude's verdict on the frames: score, source type (camera, telesync, screener, VHS, TV, DVD, web, Blu-ray, remux, upscale) and
   confidence.

Hard caps keep a camera recording low whatever the other parts say. Without Claude the score comes from the first two parts.

## Long work runs in background lines

- **Analysis jobs** keep a persistent queue, survive closing the app and pause when the Claude usage limit is near.
- **Encodes** run in stages: the source is read once; every audio and subtitle track goes into its own file and is checked; the video
  is encoded in parts of five minutes placed on the real frame times (resumable after closing or a crash; several parts at once when
  the encoder leaves processors idle); mkvmerge puts the tracks together. The verification measures VMAF, seeking and lip sync, and
  compares every frame with the original.
- ***Analyse & suggest*** searches the CRF that reaches a VMAF target on samples of the film, for x265 and SVT-AV1.
- **Bitrate graphs** are measured one file at a time in one read of the file.

Disk reads are limited per physical disk. Child processes (FFmpeg, FFprobe, mkvmerge, Claude Code) run in a job object of the
application, so they end with it, with each argument passed separately, never through a shell.

## User interface

Pages and view models follow MVVM (CommunityToolkit.Mvvm). Every user-visible text comes from `Strings.resx`, generated from the
tables in `tools/resx`. Every colour comes from one palette per theme (light and dark); an architecture test keeps colours out of
views and code.

## Tests

- **Domain** — the policies and the model.
- **Application** — the handlers and the background lines with in-memory fakes.
- **Infrastructure** — parsers on recorded tool output, persistence on temporary databases, FFmpeg integration on generated clips.
- **Architecture** — the dependency rule, Rule #1's source scan and the theme rule.
