# PersonalRSS on Windows

1. Extract the entire Windows x64 ZIP to a writable folder, such as `%LOCALAPPDATA%\PersonalRSS`.
2. Run `Start-PersonalRSS.cmd`. It opens the reader at <http://127.0.0.1:5187>.
3. Use **Manage** to add a feed or import an OPML file. Use **Manage → Startup** to configure sign-in startup and automatic recovery.

The ZIP includes the .NET runtime and runs under your Windows account. PersonalRSS listens on loopback and is designed for one user. Closing the browser leaves the app running.

## Back up or update

From the extracted `PersonalRSS` folder, run:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\scripts\Startup-PersonalRSS.ps1 -Action Stop
```

Back up `src\PersonalRSS.Web\data` after the app stops. This folder holds the SQLite database, including subscriptions, reading state, feedback, and preferences. For an update, keep the installation folder at the same path, replace `src\PersonalRSS.Web\bin\PersonalRSS` with the new copy, and replace `scripts`, `Start-PersonalRSS.cmd`, and this README with their new versions. Keep your `data` folder and run `Start-PersonalRSS.cmd` again.

If you are moving from a source checkout, use the same stop command in the checkout and copy its `src\PersonalRSS.Web\data` folder into the extracted copy before first launch. If you used sign-in startup in the checkout, remove its scheduled task and configure startup in the ZIP installation.

## Remove PersonalRSS

From the installation folder, run:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\scripts\Startup-PersonalRSS.ps1 -Action Remove
```

This stops PersonalRSS and removes its scheduled task for your Windows account. Back up the data folder if you want to keep it, then delete the extracted installation folder.

Startup logs are under `src\PersonalRSS.Web\data\hosting`.

PersonalRSS is licensed under the PolyForm Noncommercial License 1.0.0. See `LICENSE.md` in the release folder. Bundled dependency notices are in `licenses`.
