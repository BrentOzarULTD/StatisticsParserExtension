# Update-availability notification

## Context

SSMS 22 has no extension-management UI, so users have no built-in way to learn
that a newer Statistics Parser is out. We are *not* auto-updating — only
*notifying*. The chosen design:

- **Version source — "Option B":** a small JSON file committed to the repo and
  served from GitHub's raw CDN (not the rate-limited GitHub API).
- **Passive notification:** a dismissible InfoBar-style banner at the top of the
  Statistics Parser tab, shown when a newer version is known. Network fetch is
  throttled to once per 24h.
- **Active notification:** the About window auto-checks on open and also offers
  a manual **Check for Updates** button, alongside the current version number.
- **Opt-out:** a "Check for Updates" toggle on the Tools > Options page so
  privacy/enterprise users can disable unsolicited outbound calls.

JSON is parsed with `DataContractJsonSerializer` (no new package dependency),
matching the Core project's "no external deps" style.

Version numbers are now consistent (`Vsix.Version`, csproj `VersionPrefix`, and
the stamped manifest are all `1.1.0`). Current installed version for the
comparison comes from `AssemblyFileVersion` (`1.1.0.<git-count>`, what the About
dialog already displays), with `Vsix.Version` as fallback.

## Version source file

New file `latest-version.json` at the repo root, published to:
`https://raw.githubusercontent.com/BrentOzarULTD/StatisticsParserExtension/main/latest-version.json`

```json
{
  "version": "1.1.0",
  "url": "https://github.com/BrentOzarULTD/StatisticsParserExtension/releases/latest",
  "notes": "Release notes shown as a tooltip."
}
```

Seed `version` at the current released version (`1.1.0`) so it never falsely
notifies; the maintainer bumps it (and `VersionPrefix`) on each release.

## New files — `source/StatisticsParser.Vsix/Updates/`

- **`UpdateInfo.cs`** — POCO: `Version Version`, `string Url`, `string Notes`.
- **`UpdateCheckResult.cs`** — `enum UpdateStatus { UpToDate, UpdateAvailable, CheckFailed, Disabled }`
  + `UpdateCheckResult { UpdateStatus Status; UpdateInfo Update; }`.
- **`VersionManifest.cs`** — `[DataContract]` with `[DataMember(Name="version|url|notes")]`
  string members, for `DataContractJsonSerializer`.
- **`UpdateState.cs`** — `[DataContract]` persisted state: `LastCheckUtc`,
  `LatestVersion`, `LatestUrl`, `LatestNotes`, `DismissedVersion`.
- **`UpdateStateStore.cs`** — `Load()` / `Save()` to
  `%LocalAppData%\StatisticsParser\update-state.json` via `DataContractJsonSerializer`.
  Plain file (no `WritableSettingsStore`): free-threaded, no VS-service or
  UI-thread affinity. All I/O swallows exceptions and returns a fresh state on
  failure.
- **`UpdateCheckService.cs`** — static. Key members:
  - `GetCurrentVersion()` — shared `Version` from `AssemblyFileVersion`
    (fallback `Vsix.Version`); used by both the banner and the About dialog so
    "you have X" is always consistent.
  - `Task<UpdateCheckResult> CheckAsync(bool force, bool respectOptOut, CancellationToken ct)`:
    - `respectOptOut && !StatisticsParserOptions.CheckForUpdates` → returns
      `Disabled` immediately (no network call).
    - `force=false` (banner): fetch only if `LastCheckUtc` older than 24h.
    - `force=true` (About): always fetch.
    - Fetches manifest via `HttpClient` (TLS 1.2 forced via
      `ServicePointManager.SecurityProtocol`, 8s timeout, `User-Agent` set),
      updates `UpdateState`, then compares `LatestVersion` to current with
      `System.Version` (never string compare).
    - Returns `UpdateAvailable` (with `UpdateInfo`), `UpToDate`, `Disabled`, or
      `CheckFailed` (forced check that could not get a usable answer).
    - Never throws — `catch` returns `CheckFailed`.
  - `bool IsDismissed(Version v)` — true if `DismissedVersion` equals `v`
    (banner-only filter; About ignores it).
  - `void Dismiss(Version v)` — persist `DismissedVersion`.

## Options page opt-out

### `UnifiedSettings/registration.json`
Add a `statisticsParser.checkForUpdates` property: `"type": "boolean"`,
`"default": true`, title "Check for Updates", description noting it controls
automatic checks for a newer version.

### `Options/StatisticsParserOptions.cs`
- Add `const string CheckForUpdatesMoniker = "statisticsParser.checkForUpdates"`.
- Add `static bool CheckForUpdates = true;`.
- Read it in `Refresh()` via `reader.GetValueOrThrow<bool>(CheckForUpdatesMoniker)`.

Opt-out semantics: the setting gates *automatic* checks — the throttled banner
check and the About-on-open auto-check (`respectOptOut: true`). The explicit
**Check for Updates** button in About always runs (`respectOptOut: false`), as
it is a deliberate user action.

## Modified files

### `StatisticsParser.Vsix.csproj`
- Add `<Reference Include="System.Net.Http" />` and
  `<Reference Include="System.Runtime.Serialization" />`.
- Add `<Compile Include>` entries for the six new `Updates\*.cs` files.

### `Controls/StatisticsParserControl.xaml`
- Replace the bare root `ScrollViewer` (lines 122-124) with a `DockPanel`: a
  banner `Border` (`DockPanel.Dock="Top"`, `Visibility="Collapsed"`) above the
  existing `ScrollViewer`.
- Banner `Border` contains a `DockPanel`:
  - **Left** (`DockPanel.Dock="Left"`): `imaging:CrispImage` 16×16 with
    `KnownMonikers.StatusInformation`, vertically centred.
  - **Right** (`DockPanel.Dock="Right"`): dismiss `Button` with `Content="✕"`
    and `ToolTip="Dismiss"`, using a new borderless flat button style added
    to `UserControl.Resources` alongside the existing `DataGridCell` /
    `DataGridRow` / `TextBox` styles.
  - **Centre** (fills): `TextBlock` (`TextWrapping="Wrap"`) reading
    "A new Statistics Parser version (X.Y.Z) is available!" followed by an
    inline `Hyperlink` "What's new" wired with `RequestNavigate="OnNavigate"`
    (the same handler the About dialog already uses). The version number and
    the hyperlink's `NavigateUri` are filled in at runtime by `ShowUpdateBanner`
    from `UpdateInfo.Version` and `UpdateInfo.Url`.
- Colours via `EnvironmentColors.SystemInfoBackgroundBrushKey` /
  `SystemInfoTextBrushKey` (the actual InfoBar-style brushes — there are no
  `InfoBackgroundBrushKey` / `InfoTextBrushKey` members on `EnvironmentColors`
  in this SDK; the `System*` variants are the InfoBar / tooltip family) and
  `ToolTipBorderBrushKey` for the bottom border (no `InfoBorderBrushKey`
  exists). All applied via `DynamicResource` + `x:Static`, matching existing
  theme-key usage in the file.
- "What's new" opens the GitHub release page (which is also the download
  target), so there is no separate "Download" button. A separately-labelled
  "Skip this version" link is deferred — the ✕ button already carries
  skip-this-version semantics via `DismissedVersion`.

### `Controls/StatisticsParserControl.xaml.cs`
- In `OnLoaded` (line 63), after the existing `StatisticsParserOptions.Refresh(reader)`
  runs, add a `JoinableTaskFactory.RunAsync(...).FileAndForget(...)` that calls
  `CheckAsync(force:false, respectOptOut:true)`, and on
  `UpdateAvailable && !IsDismissed(...)` calls `ShowUpdateBanner`.
- Add `ShowUpdateBanner(UpdateInfo)` (sets the message text with the version
  interpolated and the hyperlink's `NavigateUri`, then unhides the banner),
  `OnUpdateWhatsNew` (reuses the About dialog's `OnNavigate` pattern —
  `VsShellUtilities.OpenSystemBrowser` inside try/catch), and
  `OnUpdateDismiss` (calls `UpdateCheckService.Dismiss` and collapses the
  banner). No `OnUpdateDownload` / `OpenUrl` helper — those went away with
  the second button.

### `Controls/AboutDialog.xaml`
- Add an `UpdateStatusText` `TextBlock` below `VersionText` (lines 31-33).
- Add a **Check for Updates** button to the bottom button row (lines 47-60),
  before "Copy Version Info".

### `Controls/AboutDialog.xaml.cs`
- On `Loaded`, via `JoinableTaskFactory`: fetch the unified-settings reader and
  call `StatisticsParserOptions.Refresh(reader)` (mirroring the control, so the
  opt-out value is accurate), then `CheckAsync(force:true, respectOptOut:true)`,
  and render the result into `UpdateStatusText`:
  - `UpdateAvailable` → "Version X is available — " + a `Hyperlink` reusing the
    existing `OnNavigate` handler (line 36); `Notes` as tooltip.
  - `UpToDate` → "You have the latest version."
  - `Disabled` → "Update checks are turned off in Options."
  - `CheckFailed` → "Couldn't check for updates."
- **Check for Updates** button handler runs `CheckAsync(force:true,
  respectOptOut:false)` (always checks, even when the option is off), showing
  "Checking for updates…" while in flight — also the retry path after failure.
- Reuse `GetDisplayVersion()` for the version line.

## Execution order

1. Add `latest-version.json` at the repo root.
2. Create the six `Updates/*.cs` files.
3. Update `registration.json` + `StatisticsParserOptions.cs` for the opt-out.
4. Wire the banner (`StatisticsParserControl.xaml` + `.cs`).
5. Wire the About window (`AboutDialog.xaml` + `.cs`).
6. Update the csproj (references + `Compile` items).
7. Build and verify.

## Verification

1. Build: `msbuild source/StatisticsParser.Vsix /p:Configuration=Release /p:Platform=x64`
   (Windows + VS 2026 + SSMS 22). No Core changes, so Core tests are unaffected.
2. Reinstall per the standard cycle (msbuild → VSIXInstaller uninstall+install →
   `SSMS.exe /UpdateConfiguration /RootSuffix Exp` → launch).
3. **Up-to-date path:** with `latest-version.json` `version` ≤ installed
   version, open the About window → "You have the latest version."; no banner
   on the Statistics Parser tab.
4. **Update-available path:** point at a manifest with a higher `version`,
   delete `%LocalAppData%\StatisticsParser\update-state.json` to clear the
   throttle, run Parse Statistics → banner appears; click Dismiss → banner gone
   and stays gone on reopen; open About → "Version X is available" with a
   working Download link.
5. **Opt-out path:** Tools > Options > Statistics Parser → uncheck "Check for
   Updates". No banner appears; About shows "Update checks are turned off in
   Options."; the **Check for Updates** button still performs a check.
6. **Failure path:** disconnect the network, click **Check for Updates** in the
   About window → "Couldn't check for updates."; SSMS startup and the Parse
   Statistics tab are unaffected.
