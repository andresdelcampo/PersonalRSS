<p align="center">
  <img src="docs/personalrss-wordmark.svg" alt="PersonalRSS" width="620">
</p>

<p align="center"><strong>Your feeds, quietly filtered.</strong></p>

PersonalRSS brings your RSS and Atom feeds into one private reader. Mark stories **Interested** or **Not interested** and it learns what to bring forward. The preference model runs on your machine and needs no account or API key.

<p align="center">
  <img src="docs/personalrss-reading-view.png" alt="PersonalRSS reading view" width="1100">
</p>

## Get started

**Windows x64.** Download the ZIP, extract it to a writable folder, and run `Start-PersonalRSS.cmd`. The ZIP includes the .NET runtime. Open **Manage** to add a feed or import an OPML list. Use **Manage → Startup** to configure sign-in startup and automatic recovery. [GitHub Releases](https://github.com/andresdelcampo/PersonalRSS/releases) · [Windows setup, backups, and updates](docs/windows-zip.md)

**Docker.** From a source checkout, run `docker compose up --build` and open <http://localhost:8080>. Compose binds to loopback and stores your data in a named volume.

## How filtering works

PersonalRSS learns from recurring words and phrases in article titles and summaries, and from authors you tend to rate positively or negatively. It puts confident matches in **High**, confident misses in **Filtered**, and stories with limited or conflicting evidence in **Maybe**. You can browse all three groups.

Your votes override the automatic ranking for individual stories. **Always this topic** and **Never this topic** also create rules based on a phrase you choose. Open **Why this ranking?** to see the evidence behind a prediction, or **Filter corrections** to review votes that overturned confident predictions.

For scoring details, reader behavior, hosting, and HTTP routes, see the [technical reference](docs/technical-reference.md).

## Find and review stories

- Choose **Reading**, **Expanded**, **Scan**, or **Gallery** view. Expand full articles when the feed supplies them, and choose how stories are marked as read.
- Use **Feed quality** to compare what your subscriptions actually deliver. You can also publish filtered RSS URLs for use in another reader.
- Optionally use a local LM Studio model for a second opinion.

<p align="center">
  <img src="docs/feed-quality.png" alt="Feed quality view comparing subscriptions by relevance, volume, and latest post" width="1100">
</p>

## Run from source

Install the .NET 10 SDK, then run:

```powershell
dotnet run --project src/PersonalRSS.Web
```

Open the address printed in the terminal. The app stores subscriptions, reading state, and feedback in SQLite under `src/PersonalRSS.Web/data`. PersonalRSS is designed for a single user. It has no built-in authentication, so keep it on loopback or a trusted private network. [.NET 10 downloads](https://dotnet.microsoft.com/download/dotnet/10.0)

From a Windows checkout, run `dotnet restore` and then `Deploy-PersonalRSS.cmd` to set up the published app for the Windows launcher. To build a distributable ZIP and checksum, run:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/New-PersonalRSSRelease.ps1 -Version 1.0.0
```

## License

The PolyForm Noncommercial License 1.0.0 permits noncommercial use, modification, and redistribution under its terms. [License text](LICENSE.md)

For more of my projects, visit [Software Workshop](https://andresdelcampo.github.io/software-showcase/).
