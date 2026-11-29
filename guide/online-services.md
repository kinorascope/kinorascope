# Online services

Kinorascope works on its own: it catalogues your libraries, analyses the picture of every title, checks the files and re-encodes
them without any online service. A few features compare your libraries with what an online service knows — the missing episodes
of a show, the missing films of a film series, the running time of a film or an episode — and the AI verdict on the picture asks
an AI service. Each of these services is optional, and you choose which ones Kinorascope may use in
[Settings → Online services](settings.md#online-services).

## The services

| Service | What it is used for | What it sends |
|---|---|---|
| **Anthropic API** | The AI verdict on the picture and the cost of the calls, with your own API key. | Up to five frames of a film, its technical facts and its title and year. |
| **Claude Code** | The AI verdict on the picture, through your own Claude Code installation and your Claude plan's usage limits. | Up to five frames of a film, its technical facts and its title and year. |
| **TMDB** | Shows and their episodes, films, film series and running times, with your own TMDB key. | Film and show titles with their years, and TMDB or IMDb ids. |
| **TVmaze** | Shows and their episodes, and the running time of episodes. No account or key. | Show titles with their years, and IMDb ids. |
| **Wikidata** | Running times of films, found by their ids from Plex Media Server. No account or key. | Film ids (TMDB or IMDb), no titles. |
| **Plex Media Server** | The ids of your own film files, when Plex Media Server runs on this PC. | Nothing: it reads the database of Plex Media Server on this PC, without changing it. |

Nothing about your files, folders or your PC is sent to any of them, and your media libraries are only read.

## The Full edition's extras

The edition from the Microsoft Store has the Anthropic API, TVmaze, Wikidata and Plex Media Server. The **Full edition** — built from
the source for one's own use — adds two services: **TMDB** (with it the [Film series](film-series.md) page, which the Store edition does
not show) and **Claude Code** (the AI verdict through your Claude plan, with its usage limits on [Claude usage](claude-usage.md) and the
**Quota guard** in Settings). Everything else is the same in both editions. Where this guide describes TMDB or Claude Code, it says
that they belong to the Full edition.

## Turning a service on or off

Every service has a switch in **Settings → Online services → Services**, with what it is used for and what it sends. A change counts
when you click **Save**. Turn a service off and Kinorascope no longer calls it or uses what it found. What it found is kept and comes
back when you turn the service on again — with one exception: TMDB's data is still removed before it is six months old, as TMDB's
terms ask (see [Completeness](completeness.md#how-long-tmdb-data-is-kept)).

**Plex Media Server** is the one service that is off by default. Turned on, it reads the film ids from the database of Plex Media
Server on this PC; the row **Film ids from Plex** further down the same tab holds that database's path and **Test** (see
[Settings → Online services](settings.md#online-services)).

## Which service answers first

In the Full edition several services know the same thing — TMDB and TVmaze the episodes of a show, the Anthropic API and Claude
Code the picture — and the list **Which service answers first** sets the order. The first one in the list that has the film or show
answers; the next one is asked only when the first has nothing for it. Use the arrows to move a service up or down; the new order
counts when you click **Save**. Only the services that are turned on are asked. The Store edition has one service for each job, so it
shows no such list.

## What works with which service

Under **What works with these services** the tab lists each feature with *Works* or *Off — turn on …* and the services it uses. A page
whose feature is off says so at the top — for example *Missing episodes (Completeness) is off: none of the services it needs is turned
on.* — and its checks wait until you turn one of them on.

<!-- feature-table:start (made from the app's map by GuideServiceTableTests; do not edit) -->
| Feature | Anthropic API | Claude Code | TMDB | TVmaze | Wikidata | Plex Media Server |
|---|---|---|---|---|---|---|
| Missing episodes (Completeness) | — | — | ✓ | ✓ | — | — |
| Missing films of a film series (Film series) | — | — | ✓ | — | — | *helps* |
| Length of films (Health) | — | — | ✓ | — | *with Plex Media Server* | *with Wikidata* |
| Length of episodes (Health) | — | — | ✓ | ✓ | — | — |
| AI verdict on the picture | ✓ | ✓ | — | — | — | — |
| Claude usage page | ✓ | ✓ | — | — | — | — |

✓ works with this service alone · *with …* works together with the service named ·
*helps* is used when it is on, but the feature works without it · — not used.

Claude Code and TMDB are part of the Full edition only; the edition from the Microsoft Store has the others.
<!-- feature-table:end -->
