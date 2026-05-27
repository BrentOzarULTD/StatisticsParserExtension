# Compare Statistics Output — Implementation Plan

## Context

The Statistics Parser tab currently refreshes once per F5 in each SSMS query window: capture Messages → parse → render. Single tab, single `ParseResult`.

The TODO entry "Compare Statistics Output" asks for a way to **pin** one parse result as a baseline so the user can run a tuned version of the query and see exactly which tables/statements got cheaper or more expensive. Same query, different plan, side-by-side metrics.

The goal: a frozen Base tab, a refreshing Current tab, and a refreshing Difference tab — three tabs in the SSMS results tab strip when a baseline is active. The Difference tab presents a single grid with Δ / %Δ columns per metric, color-coded by polarity (lower-is-better metrics → red worse, green better), per statement when statement counts align, plus grand totals always.

## Locked UX (already confirmed)

| Decision | Choice |
|---|---|
| Activation | Two new `.vsct` commands: **Set Statistics Base** and **Clear Statistics Base**, parented to the same group as Parse Statistics so they appear in the query window context menu + Tools menu fallback. |
| Command visibility | **Set Statistics Base** appears only when the current tab has a parsed result. **Clear Statistics Base** appears only when a base is currently set. Both are hidden otherwise via `BeforeQueryStatus`. |
| Refresh model after base is set | Replace Current + Difference tabs each F5. Base stays frozen. Three tabs total. |
| Diff layout | Single grid per section, columns = Table + (Δ / %Δ) per metric. No Base/New columns shown. Color-coded by polarity. Totals row shows the delta of the per-side totals. |
| Diff scope | Per-statement when IoGroup counts align; grand totals always. Time totals always. Includes RowsAffected and CompletionTime deltas. |
| Re-set base while one exists | Silently replace (drop old base, snapshot current as new base). |
| Cells when `Base == 0` | %Δ rendered blank (no infinity / "n/a"). |
| Tab selection after F5 | Leave wherever SSMS puts it (do not restore). |
| Tab headers | Hardcoded English: `Statistics Parser - Base`, `Statistics Parser - Current`, `Statistics Parser - Difference`. |
| SegmentSkipped polarity | Treated as lower-is-better for v1 alongside every other numeric metric. Documented as a follow-up. |
| Out of scope | Diffing of Error rows and Info (passthrough) rows. |

## Architecture overview

### Three-slot supervisor

`TabPageSupervisor` today owns one `_tabPage` + one `_wpfControl`. Restructure to three independently-nullable slots:

| Slot | Tab page | Tab header | Control | When created | When refreshed |
|---|---|---|---|---|---|
| Base | `_baseTab` | `Statistics Parser - Base` | `_baseControl : StatisticsParserControl` | On `PromoteToBase` | Never (frozen) |
| Current | `_currentTab` | `Statistics Parser - Current` (always — replaces the existing `Statistics Parser` header so the three tabs read as a consistent family) | `_currentControl : StatisticsParserControl` | First parse / after F5 with stale strip | Every parse |
| Difference | `_diffTab` | `Statistics Parser - Difference` | `_diffControl : StatisticsDiffControl` | First parse after base exists | Every parse while base exists |

The supervisor also caches `_currentParseResult` + `_currentText` so `PromoteToBase` can snapshot without depending on what the WPF control remembers.

### Core diff layer

Pure POCO diff types and a static `Comparer.Compare(baseResult, newResult)` under a new `StatisticsParser.Core.Comparison` namespace. Mirrors the existing `Models` shape (`IoRowDiff`, `IoGroupDiff`, `IoGrandTotalDiff`, `TimeRowDiff`, `StatementDiff`, `ComparisonResult`, `DiffPresence` enum). Zero dependencies. Fully unit-tested.

### Separate diff WPF control

A new `StatisticsDiffControl` UserControl renders a `ComparisonResult`. It does **not** mutate `StatisticsParserControl`. Both controls share extracted helpers for number formatting, theme detection, row banding, column-width sync, and grid styles.

## Files to add

### Core

| Path | Purpose |
|---|---|
| `source/StatisticsParser.Core/Comparison/DiffPresence.cs` | Enum: `BothMatched / OnlyInBase / OnlyInNew`. |
| `source/StatisticsParser.Core/Comparison/IoRowDiff.cs` | Per-table IO diff (TableName + per-metric `int?` Base/New/Delta + `double?` PercentChange + PresentRead trio + DiffPresence). |
| `source/StatisticsParser.Core/Comparison/IoGroupDiff.cs` | Per-statement IO group diff: `TableId`, `Columns` (union, base-order preserved), `Data : List<IoRowDiff>`, `Total : IoRowDiff`, `bool Aligned`. |
| `source/StatisticsParser.Core/Comparison/IoGrandTotalDiff.cs` | Grand IO diff: `Columns`, `Data : List<IoRowDiff>`, `Total : IoRowDiff`. |
| `source/StatisticsParser.Core/Comparison/TimeRowDiff.cs` | CPU + elapsed diff with `RowType`, nullable Base/New/Delta + double? PercentChange for each. |
| `source/StatisticsParser.Core/Comparison/RowsAffectedDiff.cs` | Per-statement rows-affected diff: `int? BaseCount`, `int? NewCount`, `int? Delta`, `double? PercentChange`, `string Label` (echoed from new result), `DiffPresence Presence`. |
| `source/StatisticsParser.Core/Comparison/CompletionTimeDiff.cs` | Per-statement completion-time diff: `DateTimeOffset? BaseTimestamp`, `DateTimeOffset? NewTimestamp`, `TimeSpan? Delta` (new minus base), `string Label` (echoed from new result), `DiffPresence Presence`. |
| `source/StatisticsParser.Core/Comparison/StatementDiff.cs` | Per-statement pairing: `int StatementIndex`, `IoGroupDiff IoDiff`, `List<TimeRowDiff> TimeDiffs`, `RowsAffectedDiff RowsAffected` (nullable), `CompletionTimeDiff CompletionTime` (nullable). |
| `source/StatisticsParser.Core/Comparison/ComparisonResult.cs` | Top-level: `bool StatementsAligned`, `List<StatementDiff> Statements`, `IoGrandTotalDiff IoGrandTotalDiff`, `TimeRowDiff CompileGrandTotal`, `TimeRowDiff ExecutionGrandTotal`, `RowsAffectedDiff RowsAffectedGrandTotal` (sum of all rows-affected counts), `ParserLanguage Language`, `DateTime BaseCapturedAt`. |
| `source/StatisticsParser.Core/Comparison/Comparer.cs` | Static `Compare(ParseResult baseResult, ParseResult newResult, DateTime baseCapturedAt) → ComparisonResult`. |

### Core tests

| Path | Purpose |
|---|---|
| `source/StatisticsParser.Core.Tests/ComparerTests.cs` | xUnit tests covering Comparer (see Test plan below). |

### VSIX

| Path | Purpose |
|---|---|
| `source/StatisticsParser.Vsix/Commands/SetStatisticsBaseCommand.cs` | VS command — snapshots current parse as base. |
| `source/StatisticsParser.Vsix/Commands/ClearStatisticsBaseCommand.cs` | VS command — clears base + diff tabs. |
| `source/StatisticsParser.Vsix/Controls/StatisticsDiffControl.xaml` | Diff WPF UserControl skeleton (DockPanel → ScrollViewer → ContentPanel). |
| `source/StatisticsParser.Vsix/Controls/StatisticsDiffControl.xaml.cs` | Public `RenderDiff(ComparisonResult diff)`; theme/font subscription identical pattern to `StatisticsParserControl`. |
| `source/StatisticsParser.Vsix/Controls/StatisticsDiffViewBuilder.cs` | Imperative builder for diff sections (mirrors `StatisticsViewBuilder` shape). |
| `source/StatisticsParser.Vsix/Controls/GridStyles.cs` | Extracted helpers: `RightAlignedTextStyle`, `RightAlignedHeaderStyle`, `TableNameElementStyle`, `ApplyRowBanding`, `SyncColumnWidths`, `IsDarkTheme`. |
| `source/StatisticsParser.Vsix/Controls/IoColumnHeaders.cs` | Extracted column-spec dictionary: `IoColumn → (Header, PropertyPath, LowerIsBetter)`. |
| `source/StatisticsParser.Vsix/Controls/Formatting/NumberFormatHelper.cs` | Extracted `NumberFormatFor(ParserLanguage)`. |
| `source/StatisticsParser.Vsix/Controls/Formatting/IntegerThousandsConverter.cs` | Extracted `IValueConverter` (lifted out of `StatisticsViewBuilder`). |
| `source/StatisticsParser.Vsix/Controls/Formatting/DiffCellPolarityConverter.cs` | New `IValueConverter` mapping `(Delta, LowerIsBetter, Presence)` to a tag string (`better / worse / neutral / new / removed`) consumed by `DataTrigger` for foreground brushes. |

## Files to edit

| Path | Changes |
|---|---|
| [source/StatisticsParser.Vsix/InPaneTab/TabPageSupervisor.cs](../source/StatisticsParser.Vsix/InPaneTab/TabPageSupervisor.cs) | Restructure: three slot tuples (Base / Current / Diff), cache `_currentParseResult` + `_currentText` + `_baseParseResult` + `_baseText` + `_baseCapturedAt`. New API: `PromoteToBase()`, `ClearBase()`, `HasCurrent()`, `HasBase()`, `static TryGet(docView, out supervisor)`. Rework `EnsureTabExists` into per-slot `EnsureBaseTab / EnsureCurrentTab / EnsureDiffTab` (each idempotent — re-Add the existing `TabPage` instance if missing). Refactor `RefreshAsync`: refresh Current, then if `HasBase()` recompute `Comparer.Compare(_baseParseResult, parsed, _baseCapturedAt)` and `_diffControl.RenderDiff(diff)`. Re-add order in tab strip: Base → Current → Diff. |
| [source/StatisticsParser.Vsix/InPaneTab/ResultsTabInjector.cs](../source/StatisticsParser.Vsix/InPaneTab/ResultsTabInjector.cs) | Add `TryPromoteBase(AsyncPackage, diagnosticsPane)`, `TryClearBase(AsyncPackage, diagnosticsPane)`, `QueryState(AsyncPackage) → (bool HasCurrent, bool HasBase)`. Reuse `GetActiveDocView`. `QueryState` must use `TabPageSupervisor.TryGet` (no creation) so `BeforeQueryStatus` stays cheap. |
| [source/StatisticsParser.Vsix/Controls/StatisticsViewBuilder.cs](../source/StatisticsParser.Vsix/Controls/StatisticsViewBuilder.cs) | Mechanical extraction only — move helpers listed above into new files and update references. No behavior change. |
| [source/StatisticsParser.Vsix/Controls/StatisticsParserControl.xaml](../source/StatisticsParser.Vsix/Controls/StatisticsParserControl.xaml) | If grid resources are extracted to `Themes/Shared.xaml`, merge it via `<ResourceDictionary.MergedDictionaries>`. Otherwise no change. Decision: extract to `Themes/SharedGridStyles.xaml` (avoids 30-line copy-paste). |
| `source/StatisticsParser.Vsix/VSCommandTable.vsct` | Add IDSymbols `cmdidSetStatisticsBase` (0x0102) and `cmdidClearStatisticsBase` (0x0103). Add `<Button>` entries parented to `ParseStatisticsGroup` with `<CommandFlag>DynamicVisibility</CommandFlag>` + `<CommandFlag>DefaultInvisible</CommandFlag>`. Mirror Tools-menu placements via `<CommandPlacements>`. |
| `source/StatisticsParser.Vsix/VSCommandTable.cs` | Auto-regenerated by VsixSynchronizer on next build. If the generator does not run locally (per persistent memory: `Keep VSIX generator tool metadata in csproj`), append `cmdidSetStatisticsBase` and `cmdidClearStatisticsBase` to `PackageIds` by hand. **Do not strip the existing Generator/LastGenOutput metadata.** |
| `source/StatisticsParser.Vsix/StatisticsParser.Vsix.csproj` | Register new `<Compile Include>`, `<Page Include>` (XAML), and any `<Resource>` entries (net48 csproj is not glob-based — every new file must be enumerated explicitly). Preserve Generator/LastGenOutput on `VSCTCompile`/`vsixmanifest` per persistent memory. |
| [docs/TODO.md](TODO.md) | Strike the checkbox on the **Compare Statistics Output** line. |
| [docs/FUNCTIONAL.md](FUNCTIONAL.md) | Add a "Compare Statistics Output" section: explain the two commands, the three-tab model, the diff layout, and the color polarity. |
| [docs/TECHNICAL.md](TECHNICAL.md) | Add a new §6 "Comparison Engine" documenting the diff model, `Comparer.Compare` algorithm, alignment rules, and the supervisor three-slot model. Update §5 "In-Pane Results Tab" to describe Base / Current / Diff tab orchestration. |

## Diff algorithm — `Comparer.Compare`

1. Null-guard `baseResult` and `newResult` → throw `ArgumentNullException`.
2. `var baseGroups = baseResult.Data.OfType<IoGroup>().ToList();` (same for `newGroups`).
3. `bool aligned = baseGroups.Count == newGroups.Count && baseGroups.Count > 0;`
4. Walk both `Data` streams once and bucket rows into per-statement frames. A statement frame opens on the first `RowsAffectedRow` / `IoGroup` / `TimeRow` after the previous frame's `CompletionTimeRow` (or at the start) and closes when a `CompletionTimeRow` is encountered (or the stream ends). Each frame collects: 0–1 `RowsAffectedRow`, 0–1 `IoGroup`, 0–N `TimeRow` (typically one Compile + one Execution), 0–1 `CompletionTimeRow`. Errors and InfoRows are ignored.
5. For each `IoGroup` pair when `aligned`:
   - Build column union: walk base columns in order, then append new-only columns. `PercentRead` always last.
   - Align rows by `TableName` (case-insensitive ordinal). Matched rows pair up; OnlyInBase appended in base order; OnlyInNew appended in new order.
   - For each `IoRowDiff`, per metric: `Base = baseRow?.Metric`, `New = newRow?.Metric`, `Delta = New - Base` when both present, `PercentChange = (Base != 0) ? 100.0 * (New - Base) / Base : null`. (Base/New are carried on the model for testability and tooltip use; the renderer only shows Δ and %Δ columns.)
   - Diff `IoGroupTotal` (always `BothMatched`).
6. For each statement frame pair when `aligned`:
   - Build per-statement `TimeRowDiff` list from each side's `TimeRow` entries (skip `Summary=true`).
   - Build `RowsAffectedDiff`: pair base and new `RowsAffectedRow` if both present (`BothMatched`), otherwise `OnlyInBase` / `OnlyInNew` with the absent side null. `Delta = NewCount - BaseCount`, `PercentChange = (BaseCount != 0) ? 100.0 * (NewCount - BaseCount) / BaseCount : null`. `Label` echoes the new side (or base when only base present).
   - Build `CompletionTimeDiff`: pair timestamps similarly. `Delta = NewTimestamp - BaseTimestamp` when both present. `Label` echoes the new side.
   - Wrap into `StatementDiff { StatementIndex = i, IoDiff, TimeDiffs, RowsAffected, CompletionTime }`. Any per-statement diff field is nullable if that row type was absent on both sides for that frame.
7. Always diff `Total.IoTotal`:
   - Per-table grand totals aligned by `TableName` case-insensitive ordinal.
   - Grand `Total` always `BothMatched`.
8. Always diff `Total.CompileTotal` and `Total.ExecutionTotal` into `CompileGrandTotal` / `ExecutionGrandTotal`.
9. Always compute `RowsAffectedGrandTotal` — sum of `RowsAffectedRow.Count` across each side's whole `Data`.
10. Set `Language = newResult.Language ?? baseResult.Language ?? ParserLanguage.English`.

Statement-frame extraction notes: a single statement may emit only `IoGroup` + `TimeRow` (no `RowsAffectedRow`, no `CompletionTimeRow`) or only `RowsAffectedRow` (a DML statement with no STATISTICS output). Treat any non-empty frame as a statement. Frame alignment piggybacks on `StatementsAligned`, which is driven by `IoGroup` count parity (matches the user's stated semantics).

## Diff rendering — `StatisticsDiffViewBuilder`

Sections in render order:

1. **Header banner**: `"Base captured at {LocalTime} · Current as of {LocalTime}"` (centered, secondary text brush).
2. **Per-statement RowsAffected diff** (only when `aligned` and `StatementDiff.RowsAffected != null`): single-line label `"Rows affected: Δ {±N} ({±X.XX}%)"` color-coded as a "more rows = neutral" (no polarity — different row counts are noteworthy but not "worse"); `OnlyInBase` → italic gray `"(no rows-affected in current)"`; `OnlyInNew` → italic orange `"(new rows-affected: {N})"`.
3. **Per-statement IO diffs** (only when `diff.StatementsAligned`): one `DataGrid` per `StatementDiff.IoDiff` titled `Statement {N} — IO`. Columns: `Table | Δ {metric} | %Δ {metric}` for each metric in `IoDiff.Columns`. Totals row pinned at bottom shows `Δ Total {metric}` / `%Δ Total {metric}` derived from `IoGroupDiff.Total`. No Base/New columns displayed (those values live on the model for tooltip use only).
4. **Per-statement Time diffs** (only when aligned): `DataGrid` titled `Statement {N} — Time` with columns `Section | Δ CPU | %Δ CPU | Δ Elapsed | %Δ Elapsed`. One row per `TimeRowDiff` (Compile, Execution). Totals row pinned at bottom sums the per-section deltas for the statement.
5. **Per-statement CompletionTime diff** (only when aligned and `StatementDiff.CompletionTime != null`): single-line label `"{Label}{NewTimestamp:o}  (Δ {±hh:mm:ss.fff} vs base)"`. `OnlyInBase`/`OnlyInNew` rendered with italic styling and the absent side annotated.
6. **Grand totals IO** (always): "Totals — IO" `DataGrid` sourcing `IoGrandTotalDiff.Data` (Δ / %Δ columns only) plus pinned `Total` row showing the delta of the per-side grand totals.
7. **Grand totals Time** (always): "Totals — Time" `DataGrid` sourcing `CompileGrandTotal` + `ExecutionGrandTotal`. Columns `Section | Δ CPU | %Δ CPU | Δ Elapsed | %Δ Elapsed`. Totals row at bottom sums the two sections' deltas.
8. **Grand total RowsAffected** (always): single-line label `"Total rows affected: Δ {±N} ({±X.XX}%)"` from `RowsAffectedGrandTotal`.
9. **Misalignment notice** (when `!StatementsAligned`): info banner `"Statement counts differ (base = X, current = Y); per-statement comparisons skipped. Grand totals shown below."` Per-statement RowsAffected and CompletionTime sections are also skipped in this case.
10. **Empty state**: when both results produced no IO, no time, no rows-affected, and no completion-time rows, render `BuildEmptyState()`-style centered text.

### Coloring rules (via `DiffCellPolarityConverter`)

| Condition | Tag | Foreground |
|---|---|---|
| `Delta < 0` && lower-is-better | `better` | `#1E7E1E` (light) / `#3FB341` (dark) |
| `Delta > 0` && lower-is-better | `worse` | `#C42B1C` (light) / `#FF5C4D` (dark) |
| `Delta == 0` | `neutral` | default tool-window text brush |
| `Presence == OnlyInNew` | `new` | `#D17B00` (light) / `#FFA94D` (dark), italic |
| `Presence == OnlyInBase` | `removed` | `EnvironmentColors.SystemGrayTextBrushKey`, italic |
| `Delta == null` | `neutral` | blank cell |

Lower-is-better polarity is set per metric in `IoColumnHeaders.cs`. All numeric metrics on `IoRow` plus `CpuMs` / `ElapsedMs` → lower-is-better v1. `SegmentSkipped` ambiguity acknowledged in TODO.md as a follow-up.

### Number formatting

- Integers: `IntegerThousandsConverter` with `NumberFormatHelper.NumberFormatFor(diff.Language)`.
- Deltas: same converter, but cell template prefixes `+` when value > 0 (negative sign comes from `int.ToString("N0", nfi)`).
- Percent changes: `value.ToString("F2", nfi) + "%"`, with `+` prefix when > 0; blank when null.

## Commands wiring

### `.vsct`

```xml
<IDSymbol name="cmdidSetStatisticsBase" value="0x0102" />
<IDSymbol name="cmdidClearStatisticsBase" value="0x0103" />

<Button guid="guidStatisticsParserCmdSet" id="cmdidSetStatisticsBase" priority="0x0110" type="Button">
  <Parent guid="guidStatisticsParserCmdSet" id="ParseStatisticsGroup" />
  <Icon guid="bmpStatisticsParser" id="bmpPicStatisticsParser" />
  <CommandFlag>DynamicVisibility</CommandFlag>
  <CommandFlag>DefaultInvisible</CommandFlag>
  <Strings>
    <ButtonText>Set Statistics Base</ButtonText>
  </Strings>
</Button>
<!-- Mirror for cmdidClearStatisticsBase priority 0x0120 -->
```

Plus Tools-menu placements in `<CommandPlacements>` mirroring the existing Parse Statistics Tools placement.

### Command classes (toolkit `BaseCommand<T>` pattern)

`SetStatisticsBaseCommand` and `ClearStatisticsBaseCommand` each:
- `[Command(PackageGuids.guidStatisticsParserCmdSetString, PackageIds.cmdidSetStatisticsBase /* or Clear */)]`
- `ExecuteAsync` → switch to UI thread → call `ResultsTabInjector.TryPromoteBase(Package, _diagnosticsPane)` (or `TryClearBase`).
- Override `BeforeQueryStatusAsync`: query `ResultsTabInjector.QueryState(Package)` and set `Command.Visible = Command.Enabled = …`:
  - **Set Statistics Base**: `HasCurrent` (visible only when the current tab has a parsed result; hidden before the user has parsed anything in this query window).
  - **Clear Statistics Base**: `HasBase` (visible only when a base is currently set; hidden the rest of the time).
- Wrap in try/catch — `BeforeQueryStatus` must never throw.
- Register in `StatisticsParserPackage.InitializeAsync` via the existing `RegisterCommandsAsync()` call (the toolkit auto-discovers via `[Command]` attribute — no per-command Add line needed).

## Verification

### Unit (Core)

`dotnet test source/StatisticsParser.Core.Tests` — must include and pass the new `ComparerTests`:

1. `Compare_NullBase_Throws` / `Compare_NullNew_Throws`.
2. `Compare_EmptyResults_StatementsNotAligned_GrandTotalsAllZero`.
3. `Compare_IdenticalResults_AllDeltasZero`.
4. `Compare_AlignedStatementCounts_PopulatesPerStatement`.
5. `Compare_MisalignedStatementCounts_StatementsEmpty_GrandTotalsStillPopulated`.
6. `Compare_IoRowOnlyInBase_PresenceFlag_NewSideNull`.
7. `Compare_IoRowOnlyInNew_PresenceFlag_BaseSideNull`.
8. `Compare_TableNameMatch_IsCaseInsensitive`.
9. `Compare_PerMetricDelta_ParameterizedOverEveryNumericProperty` — Theory test iterating every numeric column.
10. `Compare_PercentChangeFormula_BaseNonZero` / `Compare_PercentChange_BaseZero_ReturnsNull`.
11. `Compare_TimeRowDelta_CpuAndElapsed`.
12. `Compare_GrandCompileTotalDelta` / `Compare_GrandExecutionTotalDelta`.
13. `Compare_GrandIoData_SortedByTableName_OrdinalIgnoreCase`.
14. `Compare_LanguageDefaultsToNewResult`.
15. `Compare_ColumnUnion_PreservesBaseOrder_ThenAppendsNewOnly`.
16. `Compare_SummaryTimeRowsExcluded` (mirrors parser behavior).
17. `Compare_RowsAffected_PerStatement_DeltaAndPercent`.
18. `Compare_RowsAffected_OnlyInBase_PresenceFlag_NewSideNull` / `Compare_RowsAffected_OnlyInNew_PresenceFlag_BaseSideNull`.
19. `Compare_RowsAffected_GrandTotalSumsAcrossStatements`.
20. `Compare_CompletionTime_PerStatement_DeltaIsTimeSpan` (`new - base`).
21. `Compare_CompletionTime_OnlyInBase` / `Compare_CompletionTime_OnlyInNew`.
22. `Compare_StatementFrameExtraction_HandlesMissingRowsAffectedOrCompletionTime`.

### Manual (VSIX in SSMS 22)

Per persistent memory `Phase 8a deployment unblocked`:

1. `msbuild source/StatisticsParser.Vsix /p:Configuration=Release /p:Platform=x64 /t:Restore`
2. `msbuild source/StatisticsParser.Vsix /p:Configuration=Release /p:Platform=x64`
3. `VSIXInstaller.exe /uninstall:<package-guid>` then `VSIXInstaller.exe <built-vsix>`
4. `SSMS.exe /UpdateConfiguration /RootSuffix Exp` (mandatory after every reinstall).
5. Launch SSMS 22.

Test sequence:

- [ ] Run a SQL query with `SET STATISTICS IO, TIME ON`. Right-click in the query body and verify **Set Statistics Base** is **not** shown (no parse yet) and **Clear Statistics Base** is **not** shown.
- [ ] Right-click → **Parse Statistics**. Verify the **Statistics Parser - Current** tab appears, populated.
- [ ] Right-click again. Verify **Set Statistics Base** is now visible (parse exists) and **Clear Statistics Base** is still hidden.
- [ ] Right-click → **Set Statistics Base**. Verify a new **Statistics Parser - Base** tab is created (containing the snapshot) and selected; the **Statistics Parser - Current** tab is unchanged.
- [ ] Right-click again. Verify **Clear Statistics Base** is now visible.
- [ ] Run a tuned variant of the query (e.g., add a useful index, or change a join). Press F5. Verify three tabs are now present: **Statistics Parser - Base** (unchanged), **Statistics Parser - Current** (new run), **Statistics Parser - Difference** (showing per-statement Δ and grand totals).
- [ ] Click **Statistics Parser - Difference**. Verify:
  - Per-statement RowsAffected line appears (when present) showing Δ count and %Δ.
  - Per-statement IO grid shows columns Table | Δ {metric} | %Δ {metric} — **no Base/New columns**.
  - Improved cells are green (e.g., logical reads dropped); regressed cells red.
  - Per-statement IO totals row at the bottom of each grid shows the delta of the totals.
  - Per-statement Time grid shows Δ CPU / %Δ CPU / Δ Elapsed / %Δ Elapsed.
  - Per-statement CompletionTime line appears showing the current timestamp and Δ vs base.
  - Grand totals IO and Time always rendered at the bottom with totals-of-deltas.
  - Grand total RowsAffected line at the very bottom.
- [ ] Run the same query again (F5). Verify Current + Difference tabs refresh; Base is unchanged.
- [ ] Right-click → **Clear Statistics Base**. Verify Base and Difference tabs disappear; only Current remains. **Clear Statistics Base** is hidden from the right-click menu again.
- [ ] Re-run **Set Statistics Base** while a base already exists — verify it silently replaces the existing base with the current parse result (no prompt, no duplicate tab).
- [ ] Run a query with a different number of statements than the base. Verify Difference tab shows the "Statement counts differ" banner and renders only grand totals (no per-statement sections).
- [ ] Run a query where a table from the base is absent. Verify the row appears in Difference with italic gray "(removed)" styling.
- [ ] Run a query introducing a new table. Verify orange italic "(new)" styling.
- [ ] Run a query that emits an extra `(N rows affected)` line vs the base. Verify the RowsAffected diff line reflects the delta correctly.
- [ ] Switch SSMS theme (light → dark → blue). Verify diff coloring stays readable in all three.
- [ ] Close the query window. Open a new query window. Verify the base does not leak across windows (each docView has its own supervisor).
- [ ] Verify the no-base path still works: in a fresh query window, parsing produces only **Statistics Parser - Current** and **Set Statistics Base** is the only compare-related command visible.

### Diagnostics pane

The "Statistics Parser — Diagnostics" Output pane should remain empty on the happy path. Any reflection / brokered-service failures during PromoteToBase or diff rendering must log there, not silently fail.

## Risks & follow-ups

1. **VsixSynchronizer regeneration** — VSCommandTable.cs may need manual edits if the generator does not re-run. See persistent memory `Keep VSIX generator tool metadata in csproj`.
2. **Shared XAML extraction** — moving grid styles to `Themes/SharedGridStyles.xaml` is a small refactor risk. If diff coloring needs styles the existing control does not have, accept some duplication rather than over-extracting.
3. **SegmentSkipped polarity** — v1 treats it as lower-is-better; this is wrong for some users. Log as TODO follow-up after release.
4. **Statement alignment heuristic** — "same IoGroup count" is a weak signal. Future improvement: align by `TableId` patterns or by query text hash if available. v1 is intentionally simple.
5. **Memory footprint** — supervisor now holds Base text + parsed graph for the life of the query window. Multi-megabyte Messages buffers (rare but possible) double the residency. Acceptable given the window lifetime is bounded.
6. **`BeforeQueryStatus` cost** — must walk `IVsMonitorSelection` and `ConditionalWeakTable.TryGetValue`. Both are cheap, but the OLE menu fires often. Cache nothing; never throw.
7. **Cross-window base** — out of scope. Each docView has its own supervisor; base does not span query windows.

## Critical files referenced

- [source/StatisticsParser.Vsix/InPaneTab/TabPageSupervisor.cs](../source/StatisticsParser.Vsix/InPaneTab/TabPageSupervisor.cs)
- [source/StatisticsParser.Vsix/InPaneTab/ResultsTabInjector.cs](../source/StatisticsParser.Vsix/InPaneTab/ResultsTabInjector.cs)
- [source/StatisticsParser.Vsix/Commands/ParseStatisticsCommand.cs](../source/StatisticsParser.Vsix/Commands/ParseStatisticsCommand.cs)
- [source/StatisticsParser.Vsix/Controls/StatisticsParserControl.xaml.cs](../source/StatisticsParser.Vsix/Controls/StatisticsParserControl.xaml.cs)
- [source/StatisticsParser.Vsix/Controls/StatisticsViewBuilder.cs](../source/StatisticsParser.Vsix/Controls/StatisticsViewBuilder.cs)
- [source/StatisticsParser.Vsix/VSCommandTable.vsct](../source/StatisticsParser.Vsix/VSCommandTable.vsct)
- [source/StatisticsParser.Core/Models/ParseResult.cs](../source/StatisticsParser.Core/Models/ParseResult.cs)
- [source/StatisticsParser.Core/Models/IoGroup.cs](../source/StatisticsParser.Core/Models/IoGroup.cs)
- [source/StatisticsParser.Core/Models/IoRow.cs](../source/StatisticsParser.Core/Models/IoRow.cs)
- [source/StatisticsParser.Core/Parsing/Parser.cs](../source/StatisticsParser.Core/Parsing/Parser.cs)
