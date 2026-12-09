# Review

The Review page walks you through the suspect copies one by one, with large frames, the scores and the AI's reasoning, so that you can
decide about each title with a single key. Your decisions show up in the Catalog, on the Dashboard and in the "To replace" report, and
they never change your files.

## What you see

<!-- screenshot: review-page.png | The Review page with the queue "Screen-recording suspects without a decision": a large frame of A Ember in Ferngate (1992) with the filmstrip below it; on the right its final score 1.2 Unwatchable, the AI verdict card (Screen recording, direct sound) and the decision buttons -->

- **At the top right:** the queue drop-down, **Export labelled set** and a refresh button (↻).
- **Below it:** a line with your place in the queue — for example *3 of 42 · 2 decided this session · 9 s per decision* — and,
  on the right, the keys of the page.
- **On the left:** the selected frame, as large as the window allows, with its caption and measurements and the filmstrip below.
- **On the right:** the title with its folder, the final score and tier, the AI, technical and metrics scores; one card per AI
  verdict with its score, source type, confidence, model, reason and flags; and the decision panel with your current decision, a
  **Note** box and the buttons.

The scores, frames and verdicts mean the same as on the [film page](film-page.md), where
[how the score is built](film-page.md#how-the-score-is-built) is explained.

## The queues

Choose what to go through in the drop-down:

| Queue | Holds |
|---|---|
| **Screen-recording suspects without a decision** | Suspected screen recordings you have not decided about yet. This is the default. |
| **Bad or unwatchable (< 4.0) without a decision** | Titles with a final score below 4.0 and no decision. |
| **Marked “to replace”** | Titles you marked **To replace** — to check them again, for example after you found better copies. |
| **Everything you decided (re-check)** | Every title with a decision, to look at your decisions again. |

Titles with an AI verdict come first, worst score first; then the titles scored without an AI verdict. An empty queue says *Nothing to
review in this queue. Suspects appear here as the analysis jobs assess the libraries.* The queue is read again each time you open the
page (analysis jobs add suspects while the app runs) and keeps you at the title you were looking at.

## Common tasks

### Go through the suspects

1. Open **Review**. The first title of **Screen-recording suspects without a decision** is shown.
2. Look at the frames: `→` and `←` go through them; `Z` shows the frame at its native size (**1:1**) so that you can scroll over
   the real pixels, and `Z` again fits it to the panel.
3. Read the AI's reason and flags on the right.
4. If you like, type a note — click the **Note** box, type, and press `Enter` or `Esc` to give the keys back to the review.
5. Press a decision key: `C`, `O`, `R` or `I`. The decision is stored with your note and the next title opens at once.

When you decide about the last title of the queue, a message says *End of the queue* with the number of decisions in this session.

<!-- screenshot: review-actual-size.png | The Review page with 1:1 pressed: the first frame of A Ember in Ferngate (1992), an SD copy, at its own pixel size — smaller than the panel, so without scroll bars (a larger frame gets them); on the right the AI verdict with its reason and its flags washed-out colours, heavy blocking, heavy blur, heavy noise -->

### Get a better look

- `F` captures new frames at new random positions — useful when the frames show only credits or dark scenes. The earlier frames
  are deleted with their AI verdicts; when verdicts would be lost it asks first.
- `S` asks Claude's precise model for a second opinion (only while Claude is connected); its verdict replaces the default model's in
  the score.
- The play button opens the title in your default video player; the folder button shows it in Explorer.

## Keys

| Key | What it does |
|---|---|
| `C` | **C — Confirmed bad** |
| `O` | **O — Confirmed OK** |
| `R` | **R — To replace** |
| `I` | **I — Ignore** |
| `←` `→` | The previous or the next frame. |
| `↑` `↓` | The previous or the next title of the queue, without deciding. |
| `F` | **F — Re-roll frames** |
| `S` | **S — Second opinion** |
| `Z` | Switch between the fitted frame and **1:1**. |
| `Enter` / `Esc` | While you type a note: give the keys back to the review. |

Every key also has its button in the decision panel; **Previous (↑)** and **Next (↓)** move through the queue like the keys. The
keys work while no text box or drop-down has the focus, and only without `Ctrl`, `Shift` or `Alt`. A key you hold down does not
decide the following titles unseen: one press, one decision. A decision key does nothing until the title on screen has finished
loading.

## Decisions

| Decision | Means | Effect |
|---|---|---|
| **Confirmed bad** | You agree: the copy is bad — recorded off a screen, or unwatchable. | Stays a suspect; listed under *Confirmed bad* in the "To replace" report. |
| **Confirmed OK** | The suspicion is wrong: the copy is fine. | No longer a suspect — the **Suspect** badge goes away and it leaves the suspect counts. |
| **To replace** | You want a better copy of this title. | Counted on the Dashboard's **To replace** card, shown by the **To replace** preset in the Catalog, listed in the "To replace" report and in the queue **Marked “to replace”**. |
| **Ignore** | You do not want to deal with this title (for example a film you keep as it is). | No longer a suspect, like **Confirmed OK**. |

A decision is stored with its note and the time. It does not change the score, and it never changes, moves or deletes the file —
replacing a copy is up to you. On the [film page](film-page.md) you can change a decision at any time, or remove it with **Clear**.
The [Catalog](catalog.md) shows each title's decision in the **Verdict** column and can filter by it.

## When a film is replaced

A decision belongs to the file you judged. When you replace a film with another copy and run **Sync libraries** (or scan the library)
on the [Libraries](libraries.md) page, Kinorascope notices that the title's file has changed — another size or another modification
time. The title then starts again:

- its earlier analysis no longer counts; **Sync libraries** queues it to be analysed anew;
- **its decision is cleared**, because it was made for the old file. The sync result says how many replaced films lost their earlier
  decision: *Replaced films whose earlier decision was cleared: … — they are analysed anew and start without a decision.*

So a film you marked **To replace** leaves the "to replace" lists once you have replaced it, and if the new copy is a suspect again, it
comes back into the suspect queue without a decision. (When the new copy is listed as a new title — for example a film in a shared
collection folder under another file name — the old entry is simply hidden as missing.)

## Export labelled set

**Export labelled set** writes the analysis data of every title, with your decisions as labels, into a new folder inside the `exports`
folder of your [data folder](glossary.md#data-folder) (`items.jsonl` and `items.csv`, among others), and shows the folder in Explorer.
It is meant for people who want to study or calibrate the scores with their own decisions.

## Good to know

- The pace in the position line counts the time from showing a title to your decision; a long break counts as two minutes at most.
- The Review page only shows titles that are present on disk.
- Going through a queue never runs Claude by itself: only `S` (and **S — Second opinion**) asks for a verdict.
