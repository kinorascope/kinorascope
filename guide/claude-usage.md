# Claude usage

This page shows how much of your Claude plan's [usage limits](glossary.md#usage-limits) is used, how much Kinorascope's AI
assessment costs per title, and how close you are to the point where Kinorascope pauses its AI work. The page — and the small
usage widget at the foot of the navigation rail — appear only while Claude is connected
([Settings → Claude & quota](settings.md#claude--quota)).

<!-- screenshot: claude-usage-page.png | The Claude usage page: the 5-hour window at 0 % and the Weekly window at 34 % with its reset time, the card with the last call, today, the last 7 days, the models, the capacity and the quota guard, and the table of recent assessment calls -->

## What you see

- **5-hour window** and **Weekly window** — two cards, each with the current figure, a bar and the time the window resets, for
  example "resets 18:40 (2 h 5 min)".
- **The details card**:

  | Line | What it shows |
  |---|---|
  | **Last call** | When, what for, which model, how many tokens it sent (and how much of the model's context window that is), how many it got back (of them "thinking"), how long it took and its list-price equivalent. |
  | **Today** / **Last 7 days** | Calls, tokens and the list-price equivalent. |
  | **Per model** | Calls per model in the last 7 days. |
  | **Capacity** | The measured cost per title and how many titles still fit — see [The capacity estimate](#the-capacity-estimate). |
  | **Quota guard** | The pause thresholds in use, for example "Ceilings: 5h 70 %, week 80 %, analyzer 25 pp/week". |

- **The recent calls** — the 50 newest Claude calls: **When**, **Purpose**, **Model**, **Tokens** (sent · received), **5h** and
  **Week** (the usage when the call started), **Duration** and **Status** ("OK" or the error). The purpose is *Assessment* (a
  verdict on frames), *Second opinion* (a precise-mode re-check), *Usage refresh* (a quota refresh) or *Self-test* (the check in
  Settings).

The *list-price equivalent* is only a sense of size: what the same calls would cost at the published per-token prices. The calls
themselves run on your Claude plan.

## The two windows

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
Claude Code — fills the same windows as the analysis. That is why Kinorascope stops well before a limit and keeps its own share
of the week small, so that you have room left for your own work.

## When the analyser pauses

Before every Claude call, the *quota guard* checks the latest numbers. It pauses the AI work when:

| Rule | Default | Setting in **Settings → Claude & quota → Quota guard** | Waits until |
|---|---|---|---|
| Claude reports that a usage limit is reached | — | — | the earliest reset |
| The 5-hour window reaches the ceiling | 70 % | **Stop at 5-hour utilization (%)** | the 5-hour window resets |
| The weekly window reaches the ceiling | 80 % | **Stop at weekly utilization (%)** | the weekly window resets |
| The analyser's own share of this week reaches its allowance | 25 pp | **Analyzer allowance per week (pp)** | the weekly window resets |

*pp* means percentage points: an allowance of 25 pp lets the analysis raise the weekly figure by 25, for example from 10 % to
35 %, per week. The share is counted from the analyser's first assessment in the current weekly window and includes your own use
in that time, so it errs on the safe side.

Work resumes at the reset time plus **Resume delay after reset (min)** (2 minutes by default), after one tiny call has confirmed
the new numbers. The ceilings can be set from 5 to 100 %, the allowance from 1 to 100 pp.

While the AI work is paused, the widget shows "AI paused until …" in red and the [Analysis](analysis.md) page shows the reason
with a countdown. A running job meanwhile captures frames for the titles that still need them — that needs no Claude usage.

## The capacity estimate

The **Capacity** line reads, for example, "≈ 0.10 % of the 5-hour window per item · ≈ 590 items until the 5-hour ceiling · ≈ 4,000
until the weekly ceiling (sample 40)".

Kinorascope learns the cost per title from its own runs of calls — calls at most three minutes apart within the same window — so
your own Claude use between two analysis sessions is not charged to the analyser. Your use *during* a run is, and the
whole-percent numbers round up, so the estimate leans towards the expensive side. It needs at least five such calls in one window;
until then the line says "Not enough calls yet to estimate the cost per item (needs 5 in one window)."

The pre-flight check of a new job uses this estimate; before it is measured, it uses a cautious default and says so.

## The widget in the navigation rail

<!-- screenshot: claude-usage-rail.png | The foot of the navigation rail: Claude subscription with the 5h bar at 0 % and the Week bar at 34 %, "resets 01.12 19:00 (2 d)" below it -->

At the foot of the navigation rail, **Claude subscription** shows:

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
| **Refresh quota** | Makes one minimal Claude call to read fresh usage numbers. Greyed out while Claude is not connected. |
| Round arrow | Reloads the page from what is recorded; no call. |

## Good to know

- Claude is optional. Without it, the page and the widget are hidden and Kinorascope rates titles by its own measurements.
- **Parallel workers** (**Settings → Claude & quota**) runs several calls at once; the limits are used up faster, not more
  cheaply.
- *Tokens* are the units Claude counts text and pictures in; the frames of a title are sent as pictures.
