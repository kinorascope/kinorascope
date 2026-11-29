# Claude usage

This page shows what Kinorascope's AI assessment uses. Through your own Anthropic API key it shows what the API used today and
this month against the limits you set; through Claude Code (the Full edition) also how much of your Claude plan's
[usage limits](glossary.md#usage-limits) is used, how much the assessment costs per title, and how close you are to the point
where Kinorascope pauses its AI work. The page appears only while Claude is connected
([Settings → Claude & quota](settings.md#claude--quota)). Everything about the plan — its two windows, the **Capacity** and
**Quota guard** lines, the **5h** and **Week** columns, **Refresh quota** and the small usage widget at the foot of the navigation
rail — appears only with Claude Code.

The line under the page's title reads *What the AI assessment used — tokens and cost per call.* With Claude Code it reads *What
the AI assessment used — tokens and cost per call, and your Claude plan's 5-hour and weekly utilization.*

<!-- screenshot: claude-usage-page.png | The Claude usage page in the Full edition with both ways to Claude: the Anthropic API card with what the key used today and this month, the 5-hour window at 0 % and the Weekly window at 34 % with its reset time, the card with the last call, today, the last 7 days, the models, the capacity and the quota guard, and the recent calls with their 5h and Week columns -->

## What you see

<!-- screenshot: claude-usage-api.png | The Claude usage page with the API key only: the card Anthropic API with what the key used today and this month against its limits, the details card and the table of recent calls -->

- **Anthropic API** — what your key used today and this month, against the daily and monthly limits of Settings → Claude & quota, and
  the number of calls, for example *Used today: $0.42 of $5.00 · this month: $3.10 of $20.00 · 41 calls today, 310 this month*. The
  limits are never crossed: before every call Kinorascope adds the most that call could cost; when a limit is reached the API waits for
  the next day or month and Claude Code, if it is on, answers meanwhile.
- **5-hour window** and **Weekly window** (Claude Code) — two cards, each with the current figure, a bar and the time the window
  resets, for example "resets 18:40 (2 h 5 min)".
- **The details card**:

  | Line | What it shows |
  |---|---|
  | **Last call** | When, what for, which model, how many tokens it sent (and how much of the model's context window that is), how many it got back (of them "thinking"), how long it took and its list-price equivalent. |
  | **Today** / **Last 7 days** | Calls, tokens and the list-price equivalent. |
  | **Per model** | Calls per model in the last 7 days. |
  | **Capacity** (Claude Code) | The measured cost per title and how many titles still fit — see [The capacity estimate](#the-capacity-estimate). |
  | **Quota guard** (Claude Code) | The pause thresholds in use, for example "Pauses at: 5-hour 70 %, weekly 80 %", then how many titles still fit and the guard's current state, such as "Within the configured ceilings." |

- **The recent calls** — the 50 newest Claude calls: **When**, **Purpose**, **Model**, **Tokens** (sent · received), with Claude
  Code **5h** and **Week** (the usage when the call started), **Duration** and **Status** ("OK" or the error). The purpose is
  *Assessment* (a verdict on frames), *Second opinion* (a precise-mode re-check), *Usage refresh* (a quota refresh) or *Self-test*
  (the check in Settings).

The *list-price equivalent* is what the calls cost at Anthropic's published per-token prices. Through your API key that is about
what is charged to your API account; through Claude Code the calls run on your Claude plan, so it is only a sense of size.

## The two windows

This and the following sections are about Claude Code, the Full edition's way to Claude, except where they name the API.

- **5-hour window** — Claude plans limit use within a rolling five-hour window. The figure is how much of it is used right now, by
  everything on your plan.
- **Weekly window** — the same over a week.

The bars are coloured against Kinorascope's pause ceilings, not against 100 %: green below half of the ceiling, orange from half,
red from 90 % of it. With the default five-hour ceiling of 70 %, the bar turns orange at 35 % and red at 63 %.

When a window's reset time has passed, it shows 0 % until the next call brings fresh numbers.

## Where the numbers come from

Claude Code reports your plan's current usage of both windows together with every answer. Kinorascope records these numbers with
each call it makes and keeps them in its data folder. It does not sign in to your Claude account or read anything else from it.

So the numbers are as fresh as the last call. **Refresh quota** makes one minimal call only to get new numbers (it uses a tiny
part of the limit itself). The round arrow next to it only reloads what is already recorded. The numbers arrive in whole percent.

## Your plan is shared

The limits belong to your Claude plan, not to Kinorascope: everything you do with Claude — in the browser, the desktop app or
Claude Code — fills the same windows as the analysis. That is why Kinorascope pauses well before a limit — by default at 70 % of
the five-hour window and 80 % of the week — so that you have room left for your own work.

## When the analyser pauses

Before every Claude Code call, the *quota guard* checks the latest numbers. It pauses the AI work when:

| Rule | Default | Setting in **Settings → Claude & quota → Quota guard** | Waits until |
|---|---|---|---|
| Claude reports that a usage limit is reached | — | — | the earliest reset |
| The 5-hour window reaches the ceiling | 70 % | **Pause at 5-hour utilization (%)** | the 5-hour window resets |
| The weekly window reaches the ceiling | 80 % | **Pause at weekly utilization (%)** | the weekly window resets |

The figures include your own use of your Claude plan, so leave room for it. A paused job goes on by itself as soon as the ceilings
allow it: at the reset time plus **Resume delay after reset (min)** (2 minutes by default), or earlier when you raise a ceiling —
before the reset Kinorascope tries that at most once every ten minutes. One tiny call confirms the new numbers first. The ceilings
can be set from 5 to 100 %.

While the AI work is paused, the widget shows "AI paused until …" in red and the [Analysis](analysis.md) page shows the reason
with a countdown. A running job meanwhile captures frames for the titles that still need them — that needs no Claude usage.

Through your API key the spending limits hold the AI work back instead: before every call Kinorascope adds the most that call
could cost, and when the **Daily limit** ($5 by default) or the **Monthly limit** ($20) in **Settings → Claude & quota** would be
crossed, the API waits for the next day or month of this PC's calendar — an analysis job shows *Paused (quota)* and goes on by
itself then. If Claude Code is on too, it answers meanwhile.

## The capacity estimate

The **Capacity** line reads, for example, "≈ 0.10 % of the 5-hour window per item · ≈ 590 items until the 5-hour ceiling · ≈ 4,000
until the weekly ceiling (sample 40)".

Kinorascope learns the cost per title from its own runs of calls — calls at most three minutes apart within the same window — so
your own Claude use between two analysis sessions is not charged to the analyser. Your use *during* a run is, and the
whole-percent numbers round up, so the estimate leans towards the expensive side. It needs at least five such calls in one window;
until then the line says "Not enough calls yet to estimate the cost per item (needs 5 in one window)."

The pre-flight check of a new job uses this estimate; before it is measured, it uses a cautious default and says so.

## The widget in the navigation rail

<!-- screenshot: claude-usage-rail.png | The foot of the navigation rail in the Full edition with Claude Code: Claude subscription with the 5h bar at 0 % and the Week bar at 34 %, "resets 01.12 19:00 (2 d)" below it -->

With Claude Code, the foot of the navigation rail shows **Claude subscription** with:

- **5h** and **Week** — a bar and the figure, with the reset time below: "resets 18:40 (2 h 5 min)", or the date and the days left
  when the reset is more than a day away.
- "Quota unknown — no Claude call yet" before the first call.
- "AI paused until …" in red while the quota guard holds the AI work back.

Hover over it to see the ceilings in use. It updates every 30 seconds and after every Claude call. The notification-area panel
shows the usage while Claude is being asked and says when an analysis waits for the Claude quota.

<!-- screenshot: claude-usage-rail-paused.png | The same widget with the 5h bar red at 71 % and the red line "AI paused until" with a time -->

## Buttons

| Button | What it does |
|---|---|
| **Refresh quota** | Makes one minimal Claude Code call to read fresh usage numbers. Shown only with Claude Code (the Full edition). |
| Round arrow | Reloads the page from what is recorded; no call. |

## Good to know

- Claude is optional. Without it, the page and the widget are hidden and Kinorascope rates titles by its own measurements.
- **Parallel workers** (**Settings → Claude & quota**) runs several calls at once; the limits are used up faster, not more
  cheaply.
- *Tokens* are the units Claude counts text and pictures in; the frames of a title are sent as pictures.
