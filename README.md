<p align="center">
  <img src="docs/personalrss-wordmark.svg" alt="PersonalRSS" width="620">
</p>

<p align="center"><strong>Your feeds, quietly filtered.</strong></p>

PersonalRSS brings your RSS and Atom feeds into one private reader, learns what matters to you, and helps you decide which subscriptions are worth keeping. Spend your reading time on useful stories, keep uncertain posts within reach, and see which feeds consistently deliver content you want.

Read one feed or bring them all together. Choose comfortable **Reading** cards, an **Expanded** view with full feed content open, compact **Scan** rows, or an image-led **Gallery**. Your reading style can change without losing your place or your feedback controls.

<p align="center">
  <img src="docs/personalrss-reading-view.png" alt="PersonalRSS reading view with the private subscription list blurred" width="1100">
</p>

## Find the stories that matter

Choose **Interested** or **Not interested** as you read, and PersonalRSS learns from your choices. **High** brings confidently relevant posts to the front, **Maybe** holds stories that need more evidence, and **Filtered** keeps unwanted content available for inspection and correction. **Always this topic** and **Never this topic** let you set exact, editable rules for subjects you already know you want or want to avoid.

The preference model runs locally, explains its decisions, and needs no account, API key, or cloud AI service. An optional local LM Studio model can provide a semantic second opinion.

## See which feeds earn their place

Open **Manage → Feed quality** whenever you want to review your subscriptions. Compare useful, uncertain, and unwanted content with visual breakdowns, counts, and percentages. Sort by High or Filtered share, useful-post volume, total volume, or feed name, over the last 30 days, 90 days, or all stored posts.

Both read and unread posts count, using their current classifications and your rating overrides. The **You rated** column shows how many posts you rated yourself; **Last post date** shows the latest publication date stored for each feed, even when it falls outside the selected period. Maybe stays separate from unwanted content, and empty feeds show no percentage rather than a misleading quality score.

<p align="center">
  <img src="docs/feed-quality.png" alt="PersonalRSS Feed quality window comparing content classifications, percentages, ratings, and last post dates, with feed names blurred" width="1100">
</p>

## Keep your feeds under your control

- Add subscriptions individually or import an OPML export; rename or remove feeds under **Manage**.
- Configure exact always-included and avoided topics, and edit or remove those rules as your interests change.
- Keep unread state under your control, with optional mark-as-read-on-scroll and explicit per-post or visible-post actions.
- Expand the full content supplied by a feed without leaving the page.
- Publish filtered feeds as standard RSS URLs to keep using another reader, such as The Old Reader.
- On Windows, choose whether PersonalRSS starts at sign-in and restarts automatically if it exits.

## How the filtering works

PersonalRSS starts without preset interests or dislikes, then learns from the feedback you give. The local model considers recurring words and phrases in titles and summaries together with exact authors. Every article keeps its learned score, confidence evidence, manual override, and a readable explanation separate, so a vote can always be undone without losing the score it replaced. Internally, an unrated article starts at the neutral midpoint of the `0` to `1` scoring range.

Explicit topic rules are different from learned statistical preferences: they exist only when you enter a phrase. A whole-word, case-insensitive match in a title, summary, or author is deterministically High for **Always this topic** or Filtered for **Never this topic**. Rules can be added, renamed, or removed under **Manage → Always-included topics** and **Manage → Avoided topics**; changing one recalculates all stored automatic predictions. If both lists match, the longer, more specific phrase wins; equally specific conflicts favor Never conservatively, and the same exact phrase cannot be placed in both lists. Undoing an article vote does not silently remove its global rule.

Relevance and confidence are deliberately separate. **High** requires an automatic score of at least `0.65` with confidence of at least `0.50`; **Filtered** requires a score of at most `0.35` with the same minimum confidence. **Maybe** keeps everything the model is not yet justified in deciding, so a high or low score with weak or conflicting evidence is not trusted prematurely. Explicit article feedback and Always/Never topic rules remain deliberate overrides of those automatic boundaries.

The model is deliberately local and lightweight: no cloud LLM, account, API key, or external preference service is required. An explainable similarity scorer and a small regularized logistic classifier learn independently from the same local feedback, with positive and negative training weight balanced so unfamiliar articles remain neutral. Their combined held-out predictions calibrate separate positive and negative cutoffs to the current `0.90` precision target, requiring at least eight held-out decisions at a cutoff. An automatic post reaches **High** or **Filtered** only when that final combined prediction has demonstrated sufficient precision. Duplicate copies of the same linked or near-identical story count once during learning. It remains lexical rather than semantic, so it recognizes recurring language and topics rather than hidden conceptual similarity. The scoring-provider interface still leaves room for optional embeddings or model providers later.

### Optional Local AI review

**Manage → Local AI** can use an LM Studio model as a second opinion for unread, unrated posts. The feature is off by default. Its Start and Stop controls call the installed `lms server` command and bind the server to `127.0.0.1`; the model selector is populated from LM Studio's local `/api/v1/models` endpoint and the last selection is stored in SQLite. Test or Review automatically loads the selected model when LM Studio's just-in-time loading is disabled. PersonalRSS sends only the candidate title, source, author, shortened feed summary, and a small balanced set of locally rated examples to `http://localhost:1234/api/v1/chat`. Examples retain all four internal feedback strengths; ordinary negative feedback is described as weaker, article-level evidence rather than a blanket topic dislike. Explicit Always/Never matches are decided before this optional review and are not sent to the LLM.

When enabled, Local AI automatically reviews unread, unrated posts one at a time in the background. Feed refresh and local rescoring remain responsive because their local result is stored immediately; the semantic assessment arrives later. Model confidence alone is not trusted. A deterministic 80/20 split of duplicate-collapsed feedback calibrates a separate minimum citation similarity for each of the four vote strengths. A positive or negative reply is accepted only when it is valid JSON, has at least `0.80` model confidence, cites a directionally consistent supplied example, and that example passes a cutoff that achieved the configured `0.90` precision target on at least eight held-out votes. If a vote type has not earned such a cutoff, replies citing it remain neutral. Neutral, malformed, incomplete, timed-out, unavailable-model, uncalibrated, or weakly matched responses leave the original score untouched. The worker backs off while LM Studio is unavailable and resumes without user intervention after the server returns. Changing the selected model keeps the server running, unloads only model instances PersonalRSS loaded itself, and loads the new model on demand; models already loaded before PersonalRSS used them are left alone. Manual feedback and explicit avoided-topic rules retain priority. Switching Local AI off immediately restores the separately stored local automatic scores; switching it on reapplies previously accepted assessments, so the experiment is reversible.

## Quick start

On Windows x64, extract the release ZIP to a writable folder and run `Start-PersonalRSS.cmd`. The ZIP bundles the .NET runtime. See the [Windows ZIP guide](docs/windows-zip.md) for data backups, updates, and removal.

### Run from source

Requires the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0).

```powershell
dotnet restore
dotnet run --project src/PersonalRSS.Web
```

Open the address printed by ASP.NET Core. Add one source manually or upload an OPML subscription export from **Manage**, then select a feed name to start reading. The dashboard refreshes sources automatically without clearing unread state. Open **More**, then use **Read status** to mark the cards currently shown by the Relevance and Posts controls unread or read; manage names, removal, and explicit avoided topics from **Manage**. SQLite data is stored in `data/personalrss.db` relative to the web application's content directory.

The preview defaults to **High** and **Unread**. **Maybe** is the safety and learning queue, while **Filtered** remains available for inspection and correction rather than deleting or consuming anything. **All** adds 25 older read posts at a time, with **Load 25 older read posts** for further history. A fresh page load orders unread posts first and sorts each read-state group by relevance and publication date; button presses never reshuffle the current page. Each card's **Unread/Read** control persists an individual override. Manually setting a post unread protects it from scroll-based automatic reading until the user explicitly marks it read, votes on it, or uses **Mark all read**. The paired Read status actions affect only rendered cards, so other relevance views and unloaded older history are not changed. Posts automatically or manually marked read remain in place for the current page session so reading never makes the list jump.

The layout selector keeps the original **Reading** cards, adds an **Expanded** view that opens every visible post's stored feed content without summary/collapse controls, and provides two faster image-and-title browsing modes. **Scan** uses a large image on the left with the title on the right, while **Gallery** arranges image-led tiles across the available width. All layouts retain voting and the read-state control; Reading, Scan, and Gallery also keep **Show full feed content** for opening individual posts. The expandable **More** row keeps infrequently used controls out of the way: **Display** can hide voting or reveal the normally hidden **Learning** details—classification, automatic relevance, confidence, positive and negative evidence, directional agreement, contributing rated-story count, and explanations—alongside the bulk read actions and scroll-reading preference. Layout and display choices are remembered by the browser, and all four layouts collapse cleanly to a single column on narrow screens.

**Mark read while scrolling** is enabled by default and can be disabled under **More**; the preference is remembered by the browser. It marks an unpinned post read only after the end of its card has remained inside the reading viewport for a short interval. The final displayed post uses the bottom of the viewport as its reading boundary because no following card provides additional scrolling room. Voting is also considered deliberate consumption and marks that post read. **Show full feed content** replaces the card's summary and thumbnail in place with the sanitized text, links, images, tables, and code supplied inside the RSS item; when expanded, **Show summary** appears both above and below the full content so a long post can be collapsed from either end. Feeds that publish only an excerpt cannot expose content they did not include.

The preview's unread total deliberately counts every newly stored article across all three classifications. The source list shows separate unread High and Maybe badges, while each preview shows High, Maybe, and Filtered totals scoped to the selected Unread or All view. Four mutually exclusive feedback choices—**Always this topic**, **Interested**, **Not interested**, and **Never this topic**—immediately route the selected article to High or Filtered. Always and Never require the exact topic phrase for their persistent rule; PersonalRSS never guesses it from the article. Clicking an active Always choice lets older strong-positive votes acquire one or more curated topic rules; leave the prompt blank to undo only the article vote. The rules remain visible and editable under **Manage**. Learned automatic values and manual effective values are stored separately, so feedback never destroys the prediction it replaced. A rated article stays in the current list even when its classification or read state changes, preserving context and the undo control; changing a top view or display control clears that temporary exception. Generated RSS items link back to their PersonalRSS preview because external readers cannot host interactive voting controls.

Open **Why this ranking?** on any card to see its automatic prediction. Voting positively on an automatically Filtered story, or negatively on a High story, quietly saves the original prediction and your vote. Under **Manage → Filter corrections**, review the latest 25 corrections or export the full history as JSON. Open a correction to see the original explanation, add an optional note or category, or open the topic rules for editing. Reversing or undoing a vote marks its correction as withdrawn. Removing a feed also removes its corrections.

Topic rules preserve percent signs. For example, **% off** matches “20% off an Amiga” and allows “hands off the Amiga.” Existing rules containing a percent sign are updated on startup and stored predictions are queued for recalculation.

The local model learns from words and adjacent phrases in titles and summaries plus exact authors. It ignores common words, requires reusable classifier features to distinguish positive from negative feedback, gives strong feedback twice the weight of ordinary feedback, caps its similarity adjustment, and explains the strongest matching evidence on every scored article. Frequently rated topics remain useful when the votes consistently distinguish them from the opposite class; frequency alone no longer erases an established interest. Phrases shared indiscriminately by liked and disliked stories remain weak evidence.

Every fresh installation starts neutral, with empty keyword preferences and no imported voting history. The same learning rules adapt to that installation's own interest-button choices. Saving, changing or undoing a vote automatically recalculates stored predictions through the feedback flow; feed refreshes score incoming articles using the latest feedback. No manual tuning, scheduled retraining or external AI service is required.

The logistic model uses the same explainable features with regularization and class-balanced training. Calibration requires both positive and negative examples, and an article with no reusable classifier features receives a neutral classifier prediction. Five-fold cross-fitting keeps each rated story out of its own classifier calibration prediction, and canonical URLs plus conservative title similarity prevent syndicated duplicates from overstating confidence. Single-article and batch scoring both exclude the rated story's entire duplicate group from similarity evidence. Both models and their calibration use one feedback snapshot per scoring request, so the learning step does not make a database query for every article. The configured precision target describes historical calibration, not a guarantee for future stories. See the [September scoring review](docs/scoring-review-2026-09-11.md) for a chronological replay of saved feedback.

OPML imports preserve feed titles, accept nested folder exports, and are safe to repeat. Existing and repeated feed URLs are skipped rather than duplicated. Folder names are parsed for forward compatibility but are not stored in the current schema.

## Keep PersonalRSS available on Windows

Double-click `Start-PersonalRSS.cmd` to start the published app and open the website. It reuses a running instance. From a source checkout, deploy once before using this launcher.

Under **Manage → Startup**, choose **Start when I sign in** and **Restart automatically if it exits**, then save. These controls configure a Windows scheduled task for your own account, without an administrator account or stored password. The task runs only while you are signed in, has no execution time limit, and can also start on demand when sign-in startup is off. A hidden supervisor restarts an exited app after five seconds when recovery is enabled. Turning recovery off leaves the current app running, but prevents subsequent automatic restarts. This does not wake a sleeping computer or run before sign-in.

Startup controls are available from the local Windows interface only. Other hosts should use their own process manager (the Docker configuration already uses `restart: unless-stopped`). Logs from the five most recent launches and the latest supervisor event are kept under `src/PersonalRSS.Web/data/hosting`; they are excluded from Git along with your database. Existing subscription, feedback, and reading data stays in the same location.

For initial setup from PowerShell:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/Startup-PersonalRSS.ps1 -Action Configure -StartAtSignIn true -RestartOnFailure true
```

## Deploy from a Windows source checkout

Double-click `Deploy-PersonalRSS.cmd`, or run the checked-in deployment script from a normal Windows PowerShell session with outbound network access:

```powershell
dotnet restore
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/Restart-PersonalRSS.ps1
```

The script checks outbound HTTPS before touching the current process, publishes Release files to staging, verifies that the listener on `127.0.0.1:5187` is the expected PersonalRSS executable, replaces that process, waits for `/health`, and refreshes every configured feed. When startup is installed, deployment pauses supervision while replacing files and resumes it for the replacement or rollback. Failed feed refreshes are retried and reported as warnings. Deployment succeeds as long as the replacement app remains healthy; individual feed errors do not stop it or trigger rollback.

Do not launch the live instance from a restricted or sandboxed process. Such an instance can return `200` from `/health` while every feed refresh fails with Windows socket error `10013`. When Codex performs the replacement, the restart command must therefore be approved to run outside its workspace sandbox. Build, startup, health, and listener verification failures still fail deployment and restore the previous instance when available.

## Docker

```powershell
docker compose up --build
```

Open <http://localhost:8080>. A named volume persists the database and Compose binds the port to loopback. PersonalRSS has no authentication. If you change the port binding, keep it on a trusted private network.

## Build the Windows release ZIP

From the revision you want to ship, run:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/New-PersonalRSSRelease.ps1 -Version 1.0.0
```

The script writes a Windows x64 ZIP and its SHA-256 checksum to `artifacts/`. Extract the ZIP into a fresh folder and smoke-test the bundled launcher before attaching both files to a GitHub release. The package pins the .NET runtime patch in the build script. Update that pin when rebuilding for a newer .NET security patch.

## Under the hood

- `PersonalRSS.Core` — domain models with no infrastructure dependencies.
- `PersonalRSS.Application` — ports and the feed-refresh use case.
- `PersonalRSS.Infrastructure` — SQLite/EF Core, RSS/Atom ingestion, local scoring, and RSS rendering.
- `PersonalRSS.Web` — the ASP.NET Core interface and HTTP API.
- `PersonalRSS.Tests` — focused behavior and scoring tests.

Dependency direction: `Web -> Infrastructure -> Application -> Core`.

## Initial HTTP surface

| Method | Route | Purpose |
|---|---|---|
| `GET` | `/` | Management dashboard |
| `GET` | `/preview/{slug}` | Readable article cards and feedback controls |
| `GET` | `/health` | Health check |
| `GET` / `POST` | `/api/feeds` | List or add sources |
| `GET` | `/api/feeds/quality?days=30` | Compare current classifications for posts received in 30 or 90 days, or all stored posts with `days=0`; includes each feed's latest stored publication date across all periods |
| `PUT` | `/api/feeds/{id}` | Rename a source without changing its stable RSS URL |
| `DELETE` | `/api/feeds/{id}` | Remove a source and its stored articles and feedback |
| `POST` | `/api/feeds/import/opml` | Upload an OPML subscription list |
| `POST` | `/api/feeds/{id}/refresh` | Fetch and score now |
| `POST` | `/api/feeds/{id}/viewed` | Mark the feed viewed for unread counting |
| `POST` | `/api/feeds/{id}/unread` | Mark all stored posts in a feed unread |
| `GET` | `/api/articles?feedId=&minScore=&limit=` | Inspect scored articles |
| `POST` | `/api/articles/{id}/feedback` | Set or clear one of the four feedback choices |
| `POST` | `/api/articles/rescore` | Recalculate every stored automatic prediction from current feedback and rules |
| `GET` / `POST` | `/api/preferences/avoided-topics` | List or add explicit avoided-topic rules |
| `PUT` / `DELETE` | `/api/preferences/avoided-topics/{id}` | Rename or remove an avoided-topic rule |
| `GET` / `POST` | `/api/preferences/preferred-topics` | List or add explicit always-included topic rules |
| `PUT` / `DELETE` | `/api/preferences/preferred-topics/{id}` | Rename or remove an always-included topic rule |
| `GET` / `PUT` | `/api/preferences/local-ai` | Read or save optional LM Studio settings |
| `GET` / `PUT` | `/api/preferences/startup` | Read or configure this Windows user's startup and recovery task from the local UI |
| `POST` | `/api/preferences/local-ai/server/start` | Start the loopback LM Studio server through `lms` |
| `POST` | `/api/preferences/local-ai/server/stop` | Stop the LM Studio server through `lms` |
| `POST` | `/api/preferences/local-ai/test` | Validate the selected model and response contract |
| `PUT` | `/api/articles/{id}/read-state` | Set one article read or unread |
| `POST` | `/api/articles/read-state` | Set a selected batch of articles read or unread |
| `POST` | `/api/articles/read` | Mark a collection of articles read |
| `GET` | `/feeds/{slug}.xml?minScore=0.5` | Reader-compatible filtered RSS |

## MVP boundaries

- Single-user/trusted-network design; authentication is not implemented.
- Refresh runs when the management dashboard loads. Background scheduling follows after ingestion proves reliable.
- Common RSS 2.0 and Atom are supported; unusual extensions may need dedicated handling.
- OPML folder names are not displayed yet; all imported feeds appear in one source list.
- The required learner remains lightweight and lexical. Optional LM Studio review adds a guarded semantic second opinion without becoming a runtime dependency.
- `EnsureCreated` simplifies first run. Add EF Core migrations before evolving important databases.


## License

PersonalRSS is available under the [PolyForm Noncommercial License 1.0.0](LICENSE.md). The license permits noncommercial use, modification, and redistribution under its terms.

## More projects

For more of my projects, visit [Software Workshop](https://andresdelcampo.github.io/software-showcase/).
