# Issue #10 — Banded (alternating) grid rows

## Context

The Statistics Parser tool window renders results in WPF `DataGrid`s. Today the
implicit `DataGrid` style in `StatisticsParserControl.xaml` sets both
`RowBackground` and `AlternatingRowBackground` to the *same* brush
(`ToolWindowBackgroundBrushKey`), so there is no banding — every row uses the
tool-window background color. Long result sets are hard to read across.

This change adds zebra-striped alternating rows to the grids, with a
Tools > Options toggle (default **on**) to disable them.

**Banding color:** light vs dark theme is detected from the luminance of the
themed tool-window text color. On **dark** themes the band is bound to the
theme-aware brush `EnvironmentColors.InactiveBorderBrushKey` (a dark grey that
repaints on a live theme switch). On **light** themes the band is a fixed soft
grey, `#E4E4E8` — `InactiveBorderBrushKey`'s light value (~`#CCCEDB`) read too
heavy. Detection defaults to light when the theme color cannot be read.

**First row shaded:** banding starts on the **first** row (row 1 shaded, row 2
plain, row 3 shaded, …).

**Total rows are never banded:** the single-row Total grids keep the plain
tool-window background — banding is applied only to the multi-row data grids.

## Changes

### 1. `source/StatisticsParser.Vsix/UnifiedSettings/registration.json`

Add a boolean property alongside `statisticsParser.suppressZeroColumns`:

```json
"statisticsParser.bandedRows": {
  "type": "boolean",
  "title": "Banded Rows",
  "description": "Shade alternating rows in the Statistics Parser grids for easier reading.",
  "default": true
}
```

### 2. `source/StatisticsParser.Vsix/Options/StatisticsParserOptions.cs`

- Add `public const string BandedRowsMoniker = "statisticsParser.bandedRows";`
- Add `public static bool BandedRows = true;` (matches the registration default).
- In `Refresh`: `BandedRows = reader.GetValueOrThrow<bool>(BandedRowsMoniker);`

### 3. `source/StatisticsParser.Vsix/Controls/StatisticsParserControl.xaml.cs`

- Add `StatisticsParserOptions.BandedRowsMoniker` to the `SubscribeToChanges(...)`
  argument list in `OnLoaded`.
- Do **not** touch the `needsReparse` logic — `bandedRows` is render-only, so a
  change correctly lands in the existing
  `else if (_lastParsed != null) Render(_lastText, _lastParsed)` branch of
  `OnSettingsChanged`.
- Subscribe to `VSColorTheme.ThemeChanged` in `OnLoaded` (and unsubscribe in
  `OnUnloaded`). The handler re-renders so `StatisticsViewBuilder` re-picks the
  light/dark band for the new theme — the build-time light/dark branch does not
  update on its own. `ThemeChanged` is raised on the UI thread, so the handler
  calls `Render(_lastText, _lastParsed)` directly (no dispatcher hop).

### 4. `source/StatisticsParser.Vsix/Controls/StatisticsParserControl.xaml`

The implicit `DataGridRow` style and `DataGridCell` style each set `Background`
to `ToolWindowBackgroundBrushKey`. Those opaque setters paint over
`RowBackground`/`AlternatingRowBackground`, so banding would never show through.
Fix:

- `DataGridRow` style: change `Background` to `Transparent`.
- `DataGridCell` style: change `Background` to `Transparent`.
- Leave the `DataGrid` style's own `Background`/`RowBackground`/
  `AlternatingRowBackground` unchanged — they are the un-banded substrate/
  fallback. With banding off, transparent rows/cells reveal the uniform
  background exactly as today (no regression).

### 5. `source/StatisticsParser.Vsix/Controls/StatisticsViewBuilder.cs`

Add a helper and call it on the multi-row data grids only:

```csharp
private static readonly Brush LightThemeBandBrush = CreateLightThemeBandBrush();

private static Brush CreateLightThemeBandBrush()
{
    var brush = new SolidColorBrush(Color.FromRgb(0xE4, 0xE4, 0xE8));
    brush.Freeze();
    return brush;
}

private static void ApplyRowBanding(DataGrid grid)
{
    if (!StatisticsParserOptions.BandedRows) return;
    grid.AlternationCount = 2;
    if (IsDarkTheme())
        grid.SetResourceReference(
            DataGrid.RowBackgroundProperty,
            EnvironmentColors.InactiveBorderBrushKey);
    else
        grid.RowBackground = LightThemeBandBrush;
}

private static bool IsDarkTheme()
{
    try
    {
        var c = VSColorTheme.GetThemedColor(EnvironmentColors.ToolWindowTextColorKey);
        double luminance = (0.299 * c.R + 0.587 * c.G + 0.114 * c.B) / 255.0;
        return luminance > 0.5;   // bright text => dark theme
    }
    catch { return false; }       // undetermined => light
}
```

Setting `RowBackground` (not `AlternatingRowBackground`) is what makes the first
row shaded: alternation index 0 = first/third/… rows = `RowBackground` = the
band brush; index 1 = `AlternatingRowBackground` = the implicit style's
tool-window background. `EnvironmentColors`, `VSColorTheme`, and
`System.Windows.Media` are already imported.

Call `ApplyRowBanding` on the three multi-row data grids only:
- `BuildIoTable`: `dataGrid` (after `AddIoColumns`).
- `BuildGrandTimeSection`: `dataGrid` (after `AddTimeColumns`).
- `BuildTimeGrid`: `grid` (after `AddTimeColumns`).

Do **not** call it on the single-row Total grids (`totalGrid` in `BuildIoTable`
and `BuildGrandTimeSection`) — they keep the implicit style's plain tool-window
background, so the Total row is never shaded.

## Sequencing

registration.json first (else `GetValueOrThrow` throws on the new moniker),
then `StatisticsParserOptions.cs`, then the `StatisticsViewBuilder.cs` brush +
helper + call sites and the XAML `Transparent` fix. The xaml.cs subscription
edit is independent. The XAML `Transparent` fix is mandatory — without it the
banding is invisible.

## Verification

- `msbuild source/StatisticsParser.Vsix /p:Configuration=Release /p:Platform=x64`
  builds clean. (Run NuGet restore on the solution first if needed.)
- Reinstall the VSIX (msbuild -> VSIXInstaller uninstall+install ->
  `SSMS.exe /UpdateConfiguration /RootSuffix Exp` -> launch).
- Run `docs/Queries/test_queries.sql`, click Parse Statistics:
  - Multi-row IO and Time grids show banding with the **first** row shaded,
    then alternating.
  - The Total row is never shaded — it stays the plain tool-window background.
  - Light themes: band is a soft grey (`#E4E4E8`). Dark themes: band is the
    theme-aware dark grey (`InactiveBorderBrushKey`).
  - Switch the VS theme live (light↔dark) with a result on screen: the band
    updates immediately — the `VSColorTheme.ThemeChanged` handler re-renders.
  - Tools > Options > Statistics Parser > Banded Rows = off: grids re-render
    with uniform background, no banding (matches today's behavior).
  - Toggle back on: bands return. Confirm toggling does not re-run the parser.
