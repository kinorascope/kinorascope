# Third-party notices

Kinorascope is built with the components below. Each keeps its own licence; the full licence texts are published by their authors at
the addresses given. This list is checked at every release.

## Shipped with the application

| Component | Author | Licence |
|---|---|---|
| .NET runtime and Windows Desktop (WPF) | Microsoft / .NET Foundation | MIT — https://github.com/dotnet/runtime, https://github.com/dotnet/wpf |
| Microsoft.Extensions.Hosting, DependencyInjection, Logging | Microsoft | MIT — https://github.com/dotnet/runtime |
| Microsoft.EntityFrameworkCore.Sqlite, Microsoft.Data.Sqlite | Microsoft | MIT — https://github.com/dotnet/efcore |
| SQLitePCLRaw | Eric Sink | Apache-2.0 — https://github.com/ericsink/SQLitePCL.raw |
| SQLite | D. Richard Hipp and contributors | Public domain — https://sqlite.org/copyright.html |
| EFCore.NamingConventions | Shay Rojansky | Apache-2.0 — https://github.com/efcore/EFCore.NamingConventions |
| System.Security.Cryptography.ProtectedData | Microsoft | MIT — https://github.com/dotnet/runtime |
| WPF-UI, WPF-UI.Tray | lepo.co (Leszek Pomianowski) and contributors | MIT — https://github.com/lepoco/wpfui |
| CommunityToolkit.Mvvm | .NET Foundation and contributors | MIT — https://github.com/CommunityToolkit/dotnet |
| NLog, NLog.Extensions.Logging | Jarek Kowalski, Kim Christensen, Julian Verdurmen | BSD — https://github.com/NLog/NLog, https://github.com/NLog/NLog.Extensions.Logging |
| Anthropic (the official C# SDK) | Anthropic | Apache-2.0 — https://github.com/anthropics/anthropic-sdk-csharp |
| Microsoft.Extensions.AI.Abstractions, System.Net.ServerSentEvents | Microsoft | MIT — https://github.com/dotnet/extensions, https://github.com/dotnet/dotnet |

## Downloaded by the user on request (not shipped)

These tools are downloaded only when the user clicks *Download* in Settings → *Media tools*, from their publishers, and run as separate
programs. Their licences apply to them, not to Kinorascope.

| Tool | Source | Licence |
|---|---|---|
| FFmpeg and FFprobe (full build by Gyan Doshi, gyan.dev) | https://www.gyan.dev/ffmpeg/builds/ (GitHub mirror https://github.com/GyanD/codexffmpeg) | GPL-3.0 (the build) — https://ffmpeg.org/legal.html; source code: https://ffmpeg.org |
| — x265, inside that build | MulticoreWare, Inc. | GPL-2.0 or later — https://bitbucket.org/multicoreware/x265_git |
| — SVT-AV1, inside that build | Alliance for Open Media | BSD-3-Clause-Clear and the AOM Patent License 1.0 — https://gitlab.com/AOMediaCodec/SVT-AV1 |
| — libvmaf (VMAF), inside that build | Netflix, Inc. | BSD-2-Clause-Patent — https://github.com/Netflix/vmaf |
| MKVToolNix (mkvmerge) | Moritz Bunkus — https://mkvtoolnix.download | GPL-2.0 — https://codeberg.org/mbunkus/mkvtoolnix |
| dovi_tool | quietvoid — https://github.com/quietvoid/dovi_tool | MIT |
| hdr10plus_tool | quietvoid — https://github.com/quietvoid/hdr10plus_tool | MIT |

## Services used with the user's own account

- **The Anthropic API** (AI assessment) — with the user's own API key and API account; Anthropic's terms apply to that use. Kinorascope is
  not affiliated with or endorsed by Anthropic. Claude is a trademark of Anthropic.
- **Claude Code** (AI assessment, the Full edition) — installed and signed in by the user with the user's own Claude plan; Anthropic's terms
  apply to that use.
- **TVmaze** (shows and episodes) — no account or key. Show and episode data from TVmaze (https://www.tvmaze.com), licensed under the
  Creative Commons Attribution-ShareAlike 4.0 licence (CC BY-SA 4.0); the app credits TVmaze where its data is shown.
- **Wikidata** (films' running times) — no account or key; its data is released under CC0 (public domain). Wikidata is a trademark of the
  Wikimedia Foundation.
- **TMDB** (series, film series and running times, the Full edition) — with the user's own API key; TMDB's terms apply. This product uses TMDB and the TMDB APIs but
  is not endorsed, certified, or otherwise approved by TMDB. The TMDB logo is shown as TMDB's attribution rules require.
- **Plex Media Server** — its database is read, read-only, when the user turns the option on; this is not an interface Plex supports.
  Plex and Plex Media Server are trademarks of Plex and used under a license.

## Trademarks and patents

Kinorascope is an independent program, not affiliated with, sponsored or endorsed by any company named here. GoPro and HERO are
trademarks or registered trademarks of GoPro, Inc. Dolby and Dolby Vision are trademarks of Dolby Laboratories Licensing Corporation.
HDR10+ is a trademark of HDR10+ Technologies, LLC. IMDb is a trademark of IMDb.com, Inc. x265 is a registered trademark of
MulticoreWare, Inc. FFmpeg is a trademark of Fabrice Bellard. Blu-ray is a trademark of the Blu-ray Disc Association. Microsoft,
Microsoft Store and Windows are trademarks of the Microsoft group of companies. These names only describe the files, formats and
services Kinorascope works with; no logo of these companies is used except TMDB's, as TMDB requires.

Video formats such as H.265 (HEVC) may be covered by patents in some countries. Kinorascope includes no encoder and grants no patent
licence; the tools the user downloads come with their own terms.

## Used only to build and test (not shipped)

xUnit, Shouldly, NSubstitute, NetArchTest, Microsoft.NET.Test.Sdk, Microsoft.EntityFrameworkCore.Design and the Windows SDK build tools.
