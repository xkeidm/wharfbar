# WharfBeing (vendored component)

This folder is a **vendored copy of the user's standalone WharfBeing project**. It is built and
shipped as part of WharfBar — it is not a fork: keep the code as-is and change it only when the
standalone project changes or for a small, documented integration patch (see below).

- **The interface is intentionally Turkish.** WharfBeing keeps its own UI language and visual
  identity; do not localize it or refactor it into WharfBar's view/model structure. The folder is
  excluded from WharfBar's English-only rule on purpose.
- **Assembly / exe names stay `WharfBeing`**: `WharfBeing.exe`, namespace `WharfBeing`.
- **Published contract:** the app publishes a small read-only live summary to
  `%LOCALAPPDATA%\WharfBeing\summary.json` (schema v1, atomic write, ~60 s cadence plus writes on
  data changes). WharfBar's top-bar indicator / island tab reads that file. The rest of the app's
  state (settings, usage database, logs) also lives under `%LOCALAPPDATA%\WharfBeing`, never next to
  the exe.
- **Where it runs from:**
  - dev: `run.bat` copies the Debug build to `%LOCALAPPDATA%\WharfBar\run\WharfBeing` and starts
    `%LOCALAPPDATA%\WharfBar\run\WharfBar.exe`, which resolves and launches the sibling copy;
  - release: `installer/build-release.ps1` publishes it self-contained/single-file next to the
    WharfBar publish output, so the installer puts it at `{app}\WharfBeing\WharfBeing.exe` and the
    portable zip carries the same folder.
- **Packages:** `WPF-UI` (Fluent look) and `Microsoft.Data.Sqlite` (the usage-tracking database —
  required by the app, it was already its own dependency). Tests for this component live in
  `tests/WharfBeing.Tests`.

## WharfBar integration patches

These are the only deliberate differences from a plain source copy; keep them minimal:

1. **Live summary bridge** — `Services/LiveSummary.cs` + `Services/LiveSummaryWriter.cs` publish
   `%LOCALAPPDATA%\WharfBeing\summary.json` (schema v1, atomic write, ~60 s + on data changes) for
   WharfBar's top-bar indicator and island tab. The standalone project owns this contract too
   (`docs/LIVE-SUMMARY.md` there).
2. **The shell is not app time** — `Native/ForegroundWindow.cs` (`ForegroundInfo.IsWharfBarShell`)
   and `Services/TrackingEngine.ResolveForeground` skip WharfBar's own windows (top bar, dock,
   island, settings). Otherwise clicking the shell would dominate the usage report with "WharfBar"
   time; the desktop shell is chrome, exactly like the tracker skips its own window.
