# Dashboard

The Dashboard is the first page Kinorascope opens: an overview of your libraries and of the analysis, made of cards that you
choose, arrange and size yourself. It also writes two reports — the "To replace" report and a series roll-up.

## What you see

At the top right are four buttons: **Customize**, **“To replace” report**, **Series roll-up CSV** and a refresh button (↻). Below
them the cards fill the page in rows; each card takes a quarter, a third, half, two thirds, three quarters or the full width of the
page.

<!-- screenshot: dashboard-default.png | The Dashboard of a demo collection with the libraries Movies, Movies HD and Series: the cards Items, Analysed, Screen-recording suspects and To replace in the first row, the Libraries card, the score distribution of each library, and the Source types (AI), Worst series seasons and Last job cards below -->

### The default cards

A new dashboard shows these cards:

| Card | What it shows |
|---|---|
| **Items** | How many titles (films and episodes) your libraries hold, and how many libraries there are. |
| **Analysed** | The share of titles that have been analysed (have captured frames), with a progress bar and *… of … with frames*. |
| **Screen-recording suspects** | How many titles look like a screen recording (in red), and, under it, how many titles in all were assessed by AI. A title you marked **Confirmed OK** or **Ignore** in the [Review](review.md) no longer counts. |
| **To replace** | How many titles you marked **To replace**. |
| **Libraries** | One line per library: items, analysed, suspects, the average score and the library's folder. |
| **Score distribution** | Ten bars per library, one for each score band from 0–1 to 9–10, in the colours of the [quality tiers](glossary.md#score-and-tier), with how many titles are scored and not scored yet. Hover over a bar for its count. |
| **Source types (AI)** | Bars per [source type](glossary.md#source-type) found by the AI verdict — screen recording, TV recording, Blu-ray and so on. |
| **Claude subscription** | The five-hour and the weekly use of your Claude plan. Shown only while Claude Code (the Full edition) is connected. |
| **Worst series seasons** | The series seasons with the lowest scores: lowest and average score of the season and how many of its episodes are analysed. |
| **Last job** | The most recent [analysis job](analysis.md): its status, how many items are finished and failed, and when it was created. |

The cards are an overview only — to work with the titles behind a number, use the filters of the [Catalog](catalog.md).

## Customize the dashboard

Click **Customize**. The button turns into **Done**, a card form opens above the cards, and every card gets a row of small tools:

| Tool | What it does |
|---|---|
| **◀** | Move the card one place earlier. |
| **▶** | Move the card one place later. |
| Width (for example **⅓**) | Shows the card's width; each click gives the next width: ¼ → ⅓ → ½ → ⅔ → ¾ → **Full width** → ¼. |
| **✎** | Edit the card in the form. |
| **✕** | Remove the card from the dashboard. |

Every change is saved at once and kept for the next start. Click **Done** when you are finished.

<!-- screenshot: dashboard-customize.png | The Dashboard in Customize mode: the card form "Add a card" at the top and the ◀ ▶ ⅓ ✎ ✕ tools on each card -->

### Add a card

1. Click **Customize**.
2. In the form **Add a card**, choose the kind of card under **Card** (see the list below).
3. Fill in the fields the kind offers — they appear and disappear with your choice (see [The card form](#the-card-form)).
4. Choose a **Width** and, if you like, your own **Title**.
5. Click **Add the card**. It is added at the end; move it with ◀ and ▶.

### Edit or remove a card

- To change a card, click its **✎**. The form becomes **Edit the card**; change the fields and click **Save the card**, or
  **Cancel**.
- To remove a card, click its **✕**. You can add it again later from the form.

### Go back to the default layout

In Customize mode, click **Default layout** at the top of the form. Kinorascope asks *Show the dashboard's default cards again? Your
own cards and their order are removed from the layout.* — click **Use the default layout** to confirm, or **Cancel**.

## Card kinds

The **Card** list offers:

| Kind | The card |
|---|---|
| **Titles (number)** | The number of titles. |
| **Analysed (share)** | The analysed share with a progress bar. |
| **Screen-recording suspects (number)** | The number of screen-recording suspects. |
| **To replace (number)** | The number of titles you marked to replace. |
| **Libraries (one line each)** | One line per library. |
| **Score distribution** | Ten score bands per library. |
| **Source types (AI)** | Titles per source type of the AI verdict. |
| **Claude quota** | The use of your Claude plan (only offered while Claude Code, the Full edition, is connected). |
| **Last job** | The most recent analysis job. |
| **Worst series seasons** | The lowest-scored seasons of your series. |
| **Lowest scores (top list)** | The titles with the lowest scores, worst first, each with its score, source type, library and a dot in its tier colour. |
| **Highest scores (top list)** | The titles with the highest scores, best first. |
| **Your own card…** | A card you put together yourself — see below. |

Several of these can be limited to one library or to films or episodes only, so you can have, for example, the score distribution
of only your HD library, or the lowest scores of only your series.

## The card form

| Field | Shown for | What it does |
|---|---|---|
| **Card** | every card | The kind of card. |
| **Library** | most kinds | **All libraries** or one library. Not offered for the library lines, the Claude quota, the last job and the worst seasons. |
| **Titles** | number, to replace, source types, top lists, own cards | **Films and episodes**, **Films** or **Episodes**. |
| **Show** | own cards | What to measure: **Titles** (how many), **Size** (the size of their files) or **Average score**. |
| **By** | own cards shown as bars or a list | How to group the titles: **Library**, **Source type (AI)**, **Quality tier**, **Score (0–1 … 9–10)**, **Resolution**, **HDR**, **Video codec**, **Decade**, **Your decision** or **Films or episodes**. |
| **As** | own cards | **Bars**, **List** or **One number**. |
| **Lines** | top lists, worst seasons, own cards as bars or a list | How many lines or bars the card lists (1–50; the worst seasons card lists at most 8). |
| **Width** | every card | The card's width. |
| **Title** | every card | Your own title. Empty: a title made from your choices, for example *Titles by video codec*. |

A card limited to a library or to films or episodes shows that under its title.

### Your own cards

With **Your own card…** you combine a measure, a grouping and a way of showing it — for example the **Size** of the HD library
**By** **Video codec** **As** **Bars**, or **Titles** of the films **By** **Decade** **As** **List**.

- **Score**, **Quality tier**, **Resolution** and **Decade** always list every group, in their natural order.
- The other groupings list the largest groups first. Beyond the number of **Lines**, the rest is added up in one group **Other** (not
  for the average score, which cannot be added up).
- Titles without a value form a group of their own, for example *Not scored*, *Not assessed* or *No decision*. The average score
  leaves out titles that are not scored.
- Bars of tiers, scores and source types use the tier colours; other groupings use one colour. Hover over a bar to see its value and
  how many titles it holds.

<!-- screenshot: dashboard-own-card.png | An own card "Size by video codec" for the library "Movies HD" as bars: HEVC, H264, AV1 with their sizes in GB -->

## Reports

The two report buttons write a file into the `exports` folder of your [data folder](glossary.md#data-folder), each time in a new
folder named with the date and time. When it is done, a message tells you how many rows were written and where, and the file is shown
in Explorer.

| Button | What it writes |
|---|---|
| **“To replace” report** | A static HTML page with thumbnails, in three sections: the titles you marked **To replace**, the titles you marked **Confirmed bad**, and the screen-recording suspects you have not reviewed yet. Each line has the title, library, format, final score, AI score, source type and folder. Open it in any web browser. |
| **Series roll-up CSV** | A CSV file with one line per series season: the show, its year, the season, its number of episodes and analysed episodes, the lowest and average score of the season, the average of the whole series and whether this is the series' worst season. |

The CSV file is written in the list format of your Windows region, so a spreadsheet program opens it in columns.

## Good to know

- The dashboard reloads every time you open it and when the data changes while it is on screen; the ↻ button reloads it at once.
- The **Claude quota** card stays in your layout, but it shows only while Claude Code (the Full edition) is connected; with an API
  key alone it stays hidden.
- The dashboard only reads the catalogue. Nothing on it changes your libraries.
