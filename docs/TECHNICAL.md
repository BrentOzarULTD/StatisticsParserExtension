# Statistics Parser SSMS Extension — Technical Requirements

> Status: extension renders parsed output as a third tab ("Statistics Parser") inside the
> SSMS query window's `SqlScriptEditorControl` Results/Messages tab strip. The original
> dockable tool-window approach described in the early architecture has been superseded —
> see §5 "In-Pane Results Tab" below.

## Target Environments

| SSMS Version | VS Shell | Bitness | .NET Target | Status |
|---|---|---|---|---|
| SSMS 22 (current) | VS 2026 | 64-bit | .NET Framework 4.8 | Supported |

SSMS 22 requires .NET Framework 4.8 to run. SSMS has not migrated to modern .NET.

## Technology Stack

- **Language**: C# (.NET Framework 4.8)
- **UI Framework**: WPF (Windows Presentation Foundation)
- **Extension Model**: VSIX / MEF (Managed Extensibility Framework)
- **SDK Packages**: SSMS Extension SDK NuGet packages (version-specific per build target)
- **Build System**: MSBuild / Visual Studio solution
- **VCS**: Git

## Solution Structure

The solution contains three projects:

```
StatisticsParserExtension.sln
└── source/
    ├── StatisticsParser.Core/         # .NET Standard 2.0 class library
    │   ├── Models/               # IResultRow, IoRow, IoGroup, TimeRow, etc.
    │   ├── Parsing/              # ParseData, DetermineRowType, ParserLanguage, etc.
    │   └── Formatting/           # ms → hh:mm:ss.ms, percent formatting
    │
    ├── StatisticsParser.Core.Tests/   # xUnit test project, targets net8.0
    │   └── Parsing/              # Parser unit tests
    │
    └── StatisticsParser.Vsix/         # VSIX targeting SSMS 22 (64-bit, VS2026 shell)
        ├── Commands/             # Right-click command handlers (ParseStatistics + Set/Clear Base + About)
        ├── Capture/              # Brokered-service Messages-tab text reader
        ├── InPaneTab/            # ResultsTabInjector + TabPageSupervisor (three-slot tab plumbing)
        ├── Controls/             # WPF UserControls (parser + diff) + shared styles/formatting helpers
        ├── Diagnostics/          # Output-pane logger (silent on success)
        └── source.extension.vsixmanifest
```

`StatisticsParser.Core` targets .NET Standard 2.0, which is compatible with both the .NET Framework 4.8 VSIX host and the .NET 8 test project. All parsing and data model logic lives here; the VSIX project contains only SSMS integration code and WPF UI.

## Extension Architecture

SSMS extensions are MEF-based VSIX packages built on the Visual Studio Isolated Shell. The entry point is a `Package` class (subclass of `AsyncPackage` or `Package`) registered via attributes. SSMS loads the package on demand or at IDE startup depending on the `ProvideAutoLoad` rule set.

Key MEF/VS / SSMS-specific concepts used:
- **VSPackage**: The root package class, handles initialization and command registration.
- **.vsct file**: Defines the "Parse Statistics" command and its placement under the SSMS-specific `queryWindowContextCommandSet` (so right-click in the .sql query body shows it). A Tools-menu placement is included as a fallback entry point.
- **SSMS brokered service `IQueryEditorTabDataServiceBrokered`**: SSMS-22-shipped contracts assembly used to read Messages-tab text. Not a standard VS shell interface — see §3.
- **`SqlScriptEditorControl`**: SSMS-22 WinForms control hosted as the document view of a SQL query window. Its `TabPageHost` property exposes the Results/Messages WinForms `TabControl` into which we inject our own `TabPage`. Reflection-only — see §5.
- **`ElementHost` (WindowsFormsIntegration)**: bridges WPF content (our `StatisticsParserControl`) into the WinForms `TabPage`.

## Key Components

### 1. SSMS Package Registration

The `Package` class ([StatisticsParserPackage.cs](../source/StatisticsParser.Vsix/StatisticsParserPackage.cs)) bootstraps the extension. It:
- Registers the right-click command via `Community.VisualStudio.Toolkit`'s `RegisterCommandsAsync()`.
- Acquires SSMS services lazily as the command runs — there are no eagerly-resolved services and no tool window registration.

The `.vsct` declares two placements for the `Parse Statistics` command: SSMS-specific `queryWindowContextCommandSet (33F13AC3-80BB-4ECB-85BC-225435603A5E) / queryWindowContextMenu (0x0050)` for query-body right-click, and `IDG_VS_TOOLS_EXT_TOOLS` for a Tools-menu fallback. The query-body placement was discovered via Phase 8c — see [PLAN.md](PLAN.md) and [PHASE8C-FINDINGS.md](PHASE8C-FINDINGS.md).

### 2. Context Menu Integration

A single command — **"Parse Statistics"** — appears in the right-click context menu of the .sql query body, plus on the Tools menu as a fallback. (The Messages-tab right-click menu's GUID/ID were not statically discoverable — see [PHASE8C-FINDINGS.md](PHASE8C-FINDINGS.md).)

Behavior on invocation ([ParseStatisticsCommand.cs](../source/StatisticsParser.Vsix/Commands/ParseStatisticsCommand.cs)):
1. Capture the full text content of the Messages tab (see §3).
2. Pass the text to the Core parser.
3. Inject (or refresh) a "Statistics Parser" tab inside the query window's Results/Messages tab strip and render parsed output into it (see §5).

On the first invocation per query window, the supervisor also subscribes to SSMS query-completion events so subsequent query executions auto-refresh the tab content without requiring another right-click. Failures are reported to the **Statistics Parser — Diagnostics** Output pane; the pane stays empty when everything works.

### 3. Messages Tab Content Capture

The Messages tab in SSMS 22 is **not** an `IVsOutputWindow` pane. It lives inside `SqlScriptEditorControl` (owned by `SQLEditors.dll`) and is unreachable from any standard VS shell extension surface — see [PHASE7-RESEARCH.md](PHASE7-RESEARCH.md) §Spike 2 for the empirical proof. Capture is instead performed via SSMS's brokered service surface, discovered in Phase 8a.

**Path** ([Capture/](../source/StatisticsParser.Vsix/Capture/)):

1. `Microsoft.SqlServer.Management.UI.VSIntegration.SqlEditor.BrokeredContracts.dll` is loaded by reflection from the SSMS install directory ([ContractTypes.cs](../source/StatisticsParser.Vsix/Capture/ContractTypes.cs)).
2. `SVsBrokeredServiceContainer` provides a full-access `IServiceBroker`. We acquire a proxy for `ISqlEditorServiceBrokered` (via `SqlEditorBrokeredServiceDescriptors.SqlEditorService`) and call `GetCurrentConnectionAsync` to obtain a `SqlEditorConnectionDetails` whose `EditorMoniker` identifies the active SQL editor. Empty/null moniker → `MessagesCaptureStatus.NoActiveWindow` ([MessagesBrokeredClient.cs](../source/StatisticsParser.Vsix/Capture/MessagesBrokeredClient.cs)).
3. With that moniker in hand, we acquire a second proxy for `IQueryEditorTabDataServiceBrokered` (via `QueryEditorTabDataServiceDescriptors.QueryEditorTabDataService`).
4. The proxy exposes `GetMessagesTabSegmentAsync(string editorMoniker, int start, int max, CancellationToken)` returning `TextContentSegment { Content, StartPosition, TotalLength }`. We page through 64 KB segments until `TotalLength` characters have been read ([MessagesTabReader.cs](../source/StatisticsParser.Vsix/Capture/MessagesTabReader.cs)).
5. The captured text is a snapshot at command-fire time. If a query is still running and the tab continues to grow, only the prefix that existed when the first segment returned is captured.

The proxy returns `null` when no SQL query window is the active document; the reader surfaces this as `MessagesCaptureStatus.NoActiveWindow`. Per-status messaging is rendered into the WPF control via `StatisticsParserControl.ShowCaptureError(...)`.

**Version-drift recovery**: every brokered type/method is looked up by name through `ContractTypes.GetAsync(...)`, which throws a descriptive `InvalidOperationException` when a name has moved. SSMS minor-version bumps surface immediately at the diagnostics pane rather than as silent failures.

### 4. Parser Engine (`StatisticsParser.Core`)

The C# parser is a port of the JavaScript parser at [github.com/Jorriss/StatisticsParser — parser.js](https://github.com/Jorriss/StatisticsParser/blob/master/src/assets/js/modules/parser.js). It processes a raw string in a single stateful pass and returns a `ParseResult`.

#### Enums

```csharp
enum RowType
{
    None, IO, ExecutionTime, CompileTime, RowsAffected,
    Error, IOTotal, ExecutionTimeTotal, CompileTimeTotal,
    Info, CompletionTime
}

enum IoColumn
{
    NotFound, Table, Scan, Logical, Physical, PageServer,
    ReadAhead, PageServerReadAhead, LobLogical, LobPhysical,
    LobPageServer, LobReadAhead, LobPageServerReadAhead,
    PercentRead, SegmentReads, SegmentSkipped
}
```

#### Models

All result row types implement `IResultRow` (exposing `RowType RowType`):

| C# Class | JS Equivalent | Purpose |
|---|---|---|
| `IoRow` | `StatsIOInfo` | One table's IO stats |
| `IoGroupTotal` | `StatsIOInfoTotal` | Totals row for an IO group |
| `TimeRow` | `StatsTimeInfo` | One compile or execution time entry |
| `TimeTotal` | `StatsTimeInfoTotal` | Running time accumulator |
| `RowsAffectedRow` | `RowsAffectedInfo` | "N rows affected" line |
| `ErrorRow` | `ErrorInfo` | SQL Server error message |
| `InfoRow` | `TextInfo` | Unrecognized / passthrough text |
| `CompletionTimeRow` | `CompletionTimeInfo` | Completion timestamp + the label found before it (`Label`) |

IO rows are grouped into `IoGroup` objects (one per consecutive block of table lines):

```
IoGroup : IResultRow
├── TableId: string           // unique ID, e.g. "resultTable_0"
├── Columns: List<IoColumn>   // columns present in this group
├── Data: List<IoRow>         // one entry per table line
└── Total: IoGroupTotal       // sum of all numeric columns in this group
```

#### Output

```
ParseResult
├── Data: List<IResultRow>    // all parsed elements in input order;
│                             // IoGroup entries appear inline where their
│                             // block of Table lines appeared
├── TableCount: int
└── Total
    ├── ExecutionTotal: TimeTotal
    ├── CompileTotal: TimeTotal
    └── IoTotal
        ├── Columns: List<IoColumn>       // union of columns across all groups
        ├── Data: List<IoGroupTotal>      // one entry per unique table name
        │                                 // across all statements, sorted by name
        └── Total: IoGroupTotal           // sum of Data
```

#### Language Support

`ParseData(string text, ParserLanguage lang)` accepts a `ParserLanguage` instance that maps SQL Server output text to the parser's internal values, mirroring the JS `lang` parameter. `StatisticsParser.Core` ships three static singletons:

- `ParserLanguage.English` — used as the default by `ParseData` when callers don't supply one
- `ParserLanguage.Spanish`
- `ParserLanguage.Italian`

Values are hardcoded in C#, sourced from the three upstream JSON files in [Jorriss/StatisticsParser](https://github.com/Jorriss/StatisticsParser/tree/master/src/public/data) — [languagetext-en.json](https://github.com/Jorriss/StatisticsParser/blob/master/src/public/data/languagetext-en.json), [languagetext-es.json](https://github.com/Jorriss/StatisticsParser/blob/master/src/public/data/languagetext-es.json), [languagetext-it.json](https://github.com/Jorriss/StatisticsParser/blob/master/src/public/data/languagetext-it.json). Maintenance path: re-pull from upstream when language data changes. No JSON parser ships in `StatisticsParser.Core`, preserving its zero-dependency rule.

Identification fields:

| C# property | Type | Values | Purpose |
|---|---|---|---|
| `LangValue` | `string` | `"en"` / `"es"` / `"it"` | BCP-47-style code; matches upstream `langvalue` |
| `LangName` | `string` | `"English"` / `"Español"` / `"Italian"` | Display name; matches upstream `langname` (Italian quirk: upstream uses the English word) |

Parser-relevant fields:

| C# property | Type | English value | Purpose |
|---|---|---|---|
| `Table` | `string` | `"Table"` | IO line prefix; also Table column name |
| `ExecutionTime` | `string` | `"SQL Server Execution Times:"` | Header line equality match |
| `CompileTime` | `string` | `"SQL Server parse and compile time:"` | Header line equality match |
| `CpuTime` | `string` | `"CPU time = "` | Substring in time data line (note trailing space) |
| `ElapsedTime` | `string` | `"elapsed time = "` | Substring in time data line |
| `Milliseconds` | `string` | `"ms"` | Unit token after numeric values |
| `RowsAffected` | `IReadOnlyList<string>` | `["row(s) affected", "row affected", "rows affected"]` | Per-language rows-affected phrases. Used by `Detect` for scoring; row-type detection matches the union of every language's phrases (see *Client-emitted lines* below) |
| `ErrorMsg` | `IReadOnlyList<string>` | `["Msg"]` | Per-language error-line prefixes; a line starting with any entry is an error row. Italian is `["Mes", "Messaggio", "Msg"]`. Row-type detection matches the union of every language's prefixes (see *Client-emitted lines* below) |
| `Scan` | `IReadOnlyList<string>` | `["scan count"]` | Column-name variants for `IoColumn.Scan` |
| `Logical` | `IReadOnlyList<string>` | `["logical reads"]` | `IoColumn.Logical` |
| `Physical` | `IReadOnlyList<string>` | `["physical reads"]` | `IoColumn.Physical` |
| `PageServer` | `IReadOnlyList<string>` | `["page server reads"]` | `IoColumn.PageServer` |
| `ReadAhead` | `IReadOnlyList<string>` | `["read-ahead reads"]` | `IoColumn.ReadAhead` |
| `PageServerReadAhead` | `IReadOnlyList<string>` | `["page server read-ahead reads"]` | `IoColumn.PageServerReadAhead` |
| `LobLogical` | `IReadOnlyList<string>` | `["lob logical reads"]` | `IoColumn.LobLogical` |
| `LobPhysical` | `IReadOnlyList<string>` | `["lob physical reads"]` | `IoColumn.LobPhysical` |
| `LobPageServer` | `IReadOnlyList<string>` | `["lob page server reads"]` | `IoColumn.LobPageServer` |
| `LobReadAhead` | `IReadOnlyList<string>` | `["lob read-ahead reads"]` | `IoColumn.LobReadAhead` |
| `LobPageServerReadAhead` | `IReadOnlyList<string>` | `["lob page server read-ahead reads"]` | `IoColumn.LobPageServerReadAhead` |
| `SegmentReads` | `IReadOnlyList<string>` | `["segment reads"]` | `IoColumn.SegmentReads` |
| `SegmentSkipped` | `IReadOnlyList<string>` | `["segment skipped"]` | `IoColumn.SegmentSkipped` |

Non-English equivalents (Spanish `Tabla`, Italian `Tabella`, etc.) are sourced verbatim from the upstream JSON. Spanish includes synonym phrases for several columns — e.g., `loblogical: ["lecturas lógicas de lob", "lecturas lógicas de línea de negocio"]` — which is why every column-variant field is `IReadOnlyList<string>`.

**Method**: `IoColumn DetermineIoColumn(string columnText)` matches `columnText.Trim()` case-insensitively against each column-variant list and returns the matching `IoColumn` enum value, or `IoColumn.NotFound` if no list contains the input. Mirrors the JS `getIOColumnEnum` pattern.

**Client-emitted lines**: SSMS — not the SQL Server engine — formats the rows-affected line, the error header (`Msg NNN, …`), and the completion-time line, in the SSMS UI language. That language is independent of the session language `Detect` infers from the STATISTICS output (`SET LANGUAGE` changes only the latter). So `Parser` recognizes these three line types against language-independent sets rather than the detected `ParserLanguage`: `RowsAffectedPhrases` and `ErrorMarkers` (the union of every language's `RowsAffected` / `ErrorMsg`), and a fixed `CompletionTimeLabels` list — `"Completion time: "`, `"Hora de finalización: "`, `"Ora di completamento: "`. The matched completion label is stored verbatim on `CompletionTimeRow.Label` so the renderer echoes it back unchanged.

Display fields (used by the rendering layer, not the parser):

| C# property | Type | Purpose |
|---|---|---|
| `NumberFormat` | `NumberSeparators` | Locale grouping/decimal separators from the upstream `numberformat` block — English `(",", ".")`, Spanish/Italian `(".", ",")`. The parser never uses these (SQL Server emits culture-invariant integers); the VSIX formats displayed numbers with them. |
| `Header*` (16 properties) | `string` | Localized column headers for the tool-window grids, from upstream `header*` keys. English values are byte-identical to the strings the VSIX previously hardcoded; embedded `\n` marks column-header line breaks. |
| `CpuLabel` / `ElapsedLabel` / `TotalLabel` / `TotalsLabel` | `string` | Localized time-grid and section labels. |
| `CompileSectionLabel` / `ExecutionSectionLabel` | `string` | Localized time-section labels (the `compiletime`/`executiontime` headers without trailing colon). |

**Detection**: `static ParserLanguage Detect(string text)` scores each language by counting unambiguous markers in the text (IO-line table prefix, the CPU-time fragment, the execution/compile-time headers, rows-affected phrases) and returns the strictly-highest scorer; falls back to `English` on null/empty input, no markers, or a tie.

`Parser.ParseData` records the language it used on `ParseResult.Language`, so the rendering layer can drive localized headers/labels and number formatting from the parsed result.

**VSIX wiring**: the extension's `statisticsParser.language` Unified Setting (`Auto` / `English` / `Spanish` / `Italian`, default `Auto`) is resolved by `StatisticsParserOptions.ResolveLanguage(text)` — a fixed choice maps to the matching singleton; `Auto` calls `Detect`. All three VSIX parse call sites use this instead of a hardcoded `English`.

#### Algorithm

`ParseData` splits the input on newlines and iterates line by line, maintaining:

- `prevRowType` — type of the previous line; used to detect IO block boundaries
- `currentGroup` — the active `IoGroup` being built
- `executionTotal` / `compileTotal` — running `TimeTotal` accumulators
- `tableIoGrandTotal` — `List<IoGroupTotal>` accumulating cross-statement totals by table name
- `ioColumns` / `ioTotalColumns` — column presence trackers

**Row type detection** (`DetermineRowType`):

| Condition | RowType |
|---|---|
| Line starts with `lang.Table` | `IO` |
| Line equals `lang.ExecutionTime` | `ExecutionTime` |
| Line equals `lang.CompileTime` | `CompileTime` |
| Line contains any `RowsAffectedPhrases` string (all languages) | `RowsAffected` |
| Line starts with any `ErrorMarkers` prefix (all languages) | `Error` |
| Line starts with any `CompletionTimeLabels` entry | `CompletionTime` |
| Otherwise | `None` |

**IO block handling**: IO rows form groups by consecutive occurrence. When a non-IO row follows one or more IO rows, the current group is finalized: per-group totals are computed, `% Logical Reads` (to 3 decimal places) is calculated for each row, and `IoColumn.PercentRead` is appended to the column list. The `IoGroup` is already in `Data`; only its properties are filled in at close time.

**Segment reads special case**: If a parsed IO line yields `SegmentReads > 0` or `SegmentSkipped > 0`, those values are merged into the last `IoRow` already in the current group rather than appending a new row. SQL Server outputs segment statistics as a continuation line for the same table.

**Time parsing (two-line look-ahead)**: When a `CompileTime` or `ExecutionTime` header is detected, the iterator advances by one to read the actual data line containing `CPU time = N ms, elapsed time = N ms`. CPU and elapsed are stored as raw `int` milliseconds. For `ExecutionTime` rows, `DetermineSummaryRow` checks whether the values match the sum of all prior execution and compile totals (within ±5 ms on elapsed). If so, `TimeRow.Summary = true` and the row is excluded from `executionTotal` to prevent double-counting.

**Error parsing (two-line capture)**: An `Error` row causes two `ErrorRow` objects to be appended to `Data` — the current line and `lines[i+1]`. The iterator advances past the second line. SQL Server errors span two output lines.

**Grand total IO**: After each IO row is appended to the current group it is also merged into `tableIoGrandTotal` via `ProcessGrandTotal`, which accumulates numeric columns by table name. At the end of the parse, `% Logical Reads` is recomputed against the grand total and the list is sorted alphabetically by table name.

### 5. In-Pane Results Tab

The Stats Parser output is rendered as up to three tabs inside the SSMS query window's `SqlScriptEditorControl` Results/Messages tab strip, alongside the native Results and Messages tabs. There is no separate dockable tool window.

Tab strip layout (in stable order):

| Slot | Header | When present | Refresh |
|---|---|---|---|
| Current | `Statistics Parser - Current` (or `Statistics Parser` before the compare feature has been used in the session) | After the first **Parse Statistics** invocation | Every F5 |
| Base | `Statistics Parser - Base` | After **Set Statistics Base** | Never (frozen snapshot) |
| Difference | `Statistics Parser - Difference` | While a base is active | Every F5 |

This is achieved by reflecting into `SqlScriptEditorControl`'s WinForms `TabPageHost` (a `DisplaySqlResultsTabControl` that derives from or contains a `System.Windows.Forms.TabControl`) and calling its public `TabPages.Insert(...)` to insert each `TabPage` at a slot-stable index. Each TabPage hosts a WinForms-Forms-Integration `ElementHost` whose `Child` is either the WPF `StatisticsParserControl` (Current and Base tabs) or the WPF `StatisticsDiffControl` (Difference tab). SSMS code paths and the WinForms TabControl API are stable, public, and well-documented; the only fragile step is the reflection on the `TabPageHost` property name itself. Both `SqlScriptEditorControl.TabPageHost` (public property) and the private `tabPagesHost` field are tried as fallbacks.

#### Components

- [InPaneTab/ResultsTabInjector.cs](../source/StatisticsParser.Vsix/InPaneTab/ResultsTabInjector.cs) — thin entry point. Resolves the active query window's docView via `IVsMonitorSelection.SEID_DocumentFrame → __VSFPROPID.VSFPROPID_DocView`, then delegates to a per-docView `TabPageSupervisor`. Also exposes `TryPromoteBase`, `TryClearBase`, and `QueryState` for the Set/Clear base commands and their `BeforeQueryStatus` callbacks.
- [InPaneTab/TabPageSupervisor.cs](../source/StatisticsParser.Vsix/InPaneTab/TabPageSupervisor.cs) — one instance per `SqlScriptEditorControl`. Owns three independently-nullable slots (Base / Current / Difference), each with its own `TabPage` and WPF control. Caches the most recent Current-side `ParseResult` and Messages text so `PromoteToBase()` can snapshot without re-reading Messages. Stored in a `ConditionalWeakTable<object, TabPageSupervisor>` keyed on the docView so the supervisor (and its event subscriptions) get garbage-collected together with the docView when the query window closes — no explicit unhook needed.

#### Lifecycle

1. **First invocation** (right-click → Parse Statistics): the supervisor is created, the Current `TabPage` is added, the WPF control is filled in, and the new tab is selected. The supervisor reflects across `SqlScriptEditorControl` and its `m_sqlResultsControl` (a `DisplaySQLResultsControl`) for events whose names match the heuristic pattern `Completed | Executed | Finished | Stopped | Done` and subscribes to all matches via dynamically-built delegates (`Expression.Lambda(delegateType, ...)` adapts arbitrary event signatures).
2. **Subsequent query executions** (F5): SSMS clears its tab strip on query start, so when our hooked completion event fires, the supervisor (a) re-resolves `TabPageHost` via reflection (in case SSMS replaced the tab control instance), (b) re-inserts each present slot's `TabPage` at its stable index if it's missing, (c) re-captures Messages text via the brokered service, (d) re-renders the Current WPF control, (e) if a base is set, recomputes `Comparer.Compare(_baseParseResult, parsed, _baseCapturedAt)` and re-renders the Difference WPF control. Selection is left at whatever SSMS chose.
3. **Set Statistics Base**: `TabPageSupervisor.PromoteToBase()` snapshots the cached Current `ParseResult` + text + the current UTC time, creates the Base and Difference tabs if they do not exist, renders the Base WPF control once (it never refreshes again), and immediately renders the Difference WPF control (initially all-zero deltas since base and current are identical at promotion time). Re-promotion silently replaces the existing base.
4. **Clear Statistics Base**: `TabPageSupervisor.ClearBase()` removes the Base and Difference `TabPage`s from the strip and drops the cached base snapshot. The Current tab is untouched.
5. **Query window closes**: docView is disposed, supervisor, all three WPF controls, and event subscriptions are collected. The base does not span query windows.

#### WPF rendering inside the TabPage

The WPF `StatisticsParserControl` ([Controls/StatisticsParserControl.xaml](../source/StatisticsParser.Vsix/Controls/StatisticsParserControl.xaml)) currently shows a minimum-viable display: a status line ("Captured N chars; parsed N rows") plus a read-only monospace `TextBox` containing the captured Messages text. Phase 9 (deferred) replaces this with structured rendering of `ParseResult`:

- **Rows affected**: Bold text label (`100 rows affected`).
- **IO Statistics table**: WPF `DataGrid` — one row per table, plus a pinned Total row at the bottom. Only columns present in `IoGroup.Columns` are shown.
- **Execution time table**: WPF `DataGrid` with CPU and Elapsed columns; values formatted as `hh:mm:ss.ms`. Rows with `TimeRow.Summary = true` are not rendered as additive entries.
- **Error messages**: Highlighted text.
- **Completion time**: Plain text label, with the date formatted in the SSMS UI display language (`CurrentUICulture`, not the Windows regional-format `CurrentCulture`). The label is echoed verbatim from the message.
- **Totals section** (after all statements): Grand IO total `DataGrid` and grand time total `DataGrid`.

The WPF control should respect the active SSMS color theme by binding to VS resource keys (Phase 10). Theming flow across the `ElementHost` boundary is preserved by ambient property inheritance.

**Sorting**: Deferred — see [TODO.md](TODO.md).

### 6. Comparison Engine

The Difference tab is driven by `StatisticsParser.Core.Comparison.Comparer`, a static, dependency-free diff algorithm that takes two `ParseResult` instances plus the base-capture timestamp and returns a `ComparisonResult`.

#### Diff models ([source/StatisticsParser.Core/Comparison/](../source/StatisticsParser.Core/Comparison/))

| Type | Purpose |
|---|---|
| `DiffPresence` (enum) | `BothMatched` / `OnlyInBase` / `OnlyInNew` — set on every per-row diff for rendering to drive polarity coloring. |
| `IoRowDiff` | Per-table IO diff. For each numeric metric on `IoRow`, carries the base value, new value, signed delta, and percent change. Base/New are retained on the model for tooltip and report use even though the Difference tab renders only Δ / %Δ columns. |
| `IoGroupDiff` | Per-statement IO diff: `TableId`, `Columns` (union — base-order preserved, then new-only appended, `PercentRead` last), `Data: List<IoRowDiff>`, `Total: IoRowDiff`, `Aligned`. |
| `IoGrandTotalDiff` | Grand IO diff: `Columns` (union), per-table-name diffs sorted alphabetically case-insensitive, plus grand `Total`. |
| `TimeRowDiff` | CPU + elapsed diff with `RowType`. |
| `RowsAffectedDiff` | Per-statement and grand-total rows-affected diff, including label echoed from the new side. |
| `CompletionTimeDiff` | Per-statement completion-time diff. `Delta = new - base` as a `TimeSpan`. |
| `StatementDiff` | Pairs `IoGroupDiff` + per-statement `TimeRowDiff` list + `RowsAffectedDiff` + `CompletionTimeDiff` (any of which may be null when absent on both sides). |
| `ComparisonResult` | Top-level: `StatementsAligned`, `Statements`, grand IO/time/rows-affected diffs, language, base-capture timestamp. |

#### `Comparer.Compare(baseResult, newResult, baseCapturedAt)` algorithm

1. Null-guard both arguments → throws `ArgumentNullException`.
2. Extract `List<IoGroup>` from each `ParseResult.Data` and set `StatementsAligned = baseGroups.Count == newGroups.Count && baseGroups.Count > 0` (this is the user's stated semantic — IoGroup count parity drives per-statement alignment).
3. If aligned, walk each `ParseResult.Data` once and slice it into **statement frames**. A frame opens on the first non-CompletionTime row after the previous frame, and closes when either (a) a `CompletionTimeRow` arrives, (b) a second `IoGroup` arrives while the frame already holds one, or (c) a second `RowsAffectedRow` arrives while the frame already holds one. Each frame collects at most one of: `IoGroup`, `RowsAffectedRow`, `CompletionTimeRow`, plus zero or more non-summary `TimeRow` entries. Summary `TimeRow`s, `ErrorRow`s, and `InfoRow`s are dropped from the comparison surface.
4. Frames are filtered to those containing an `IoGroup`. The i-th IO-bearing frame on each side is paired into a `StatementDiff`.
5. For each `IoGroupDiff`:
   - Column union: base order preserved, new-only columns appended at the end, `PercentRead` always last.
   - Row pairing by case-insensitive ordinal `TableName`. Matched pairs come first in base order; `OnlyInBase` rows follow in base order; `OnlyInNew` rows follow in new order.
   - For every numeric metric: `Delta = New - Base` (or null if either side is null); `PercentChange = 100.0 * (New - Base) / Base` (or null when Base == 0).
6. For each frame pair: `TimeRowDiff` list (paired by index across the frame's non-summary `TimeRow`s); `RowsAffectedDiff` (`OnlyInBase` / `OnlyInNew` when only one side present); `CompletionTimeDiff` similarly.
7. **Grand IO diff** is always built from each side's `ParseResult.Total.IoTotal` data, paired by case-insensitive ordinal table name and sorted alphabetically.
8. **Grand time diffs** are always built from each side's `Total.CompileTotal` / `Total.ExecutionTotal`.
9. **Grand rows-affected** is the sum of all `RowsAffectedRow.Count` values across the whole `Data` stream on each side, with `OnlyInBase` / `OnlyInNew` when one side has no rows-affected lines at all.
10. `Language` is taken from `newResult.Language ?? baseResult.Language ?? ParserLanguage.English`.

#### Rendering

The diff is rendered by `StatisticsDiffViewBuilder` into the `StatisticsDiffControl`'s content panel. Unlike the per-result builder, the diff builder uses a plain `Grid` panel rather than `DataGrid` for IO/time sections, because per-cell foreground brushes can be set directly during construction without per-cell `DataTrigger`s — and sortable columns are not needed on the diff view. Color polarity:

- **Better** (delta < 0 for lower-is-better metrics): green
- **Worse** (delta > 0 for lower-is-better metrics): red
- **Neutral** (delta is zero or null): default tool-window text color
- **OnlyInNew**: orange italic
- **OnlyInBase**: gray italic

In v1, every numeric metric on `IoRow` plus `CpuMs` / `ElapsedMs` is treated as lower-is-better. `SegmentSkipped` polarity is acknowledged in [TODO.md](TODO.md) as a follow-up (it is ambiguous for columnstore segment-elimination workloads).

## Build & Packaging

A single VSIX targets SSMS 22 on both AMD64 and ARM64 (VS 2026 shell). CI produces one release artifact:

| Artifact | Target |
|---|---|
| `StatisticsParser.vsix` | SSMS 22 (AMD64 + ARM64) |

Build configurations:
- `Debug | AnyCPU` → VSIX project (development)
- `Release | AnyCPU` → VSIX project (release artifact)

Both `StatisticsParser.Core` and `StatisticsParser.Vsix` build as `AnyCPU`. Install eligibility is enforced via two `<InstallationTarget>` entries in [source.extension.vsixmanifest](../source/StatisticsParser.Vsix/source.extension.vsixmanifest) — `<ProductArchitecture>amd64</ProductArchitecture>` and `<ProductArchitecture>arm64</ProductArchitecture>` — not the assembly platform. The Vsix is pure managed code (no `DllImport`, no native references), so the single AnyCPU assembly loads correctly into both 64-bit SSMS host processes. `StatisticsParser.Core`'s .NET Standard 2.0 output is referenced by both the VSIX project (at runtime on .NET Framework 4.8) and the test project (at runtime on .NET 8).

## Distribution

Releases are published to **GitHub Releases**. Each release includes:
- `StatisticsParser.vsix`
- Release notes describing changes

Installation: users download `StatisticsParser.vsix` and double-click to install via the VSIX installer. SSMS must be closed during installation.

See [TODO.md](TODO.md) for planned future distribution channels.
