# Issue #9 — Finish Spanish/Italian language support in the VSIX

## Context

`StatisticsParser.Core` already parses Spanish and Italian `STATISTICS IO` / `STATISTICS TIME`
output — `ParserLanguage.Spanish` / `.Italian` are fully populated and covered by
`ParserSpanishTests` / `ParserItalianTests`. But the VSIX never uses them: all three parse
call sites hardcode `ParserLanguage.English`, so users on a Spanish- or Italian-localized
SQL Server get wrong or empty results. This change makes non-English support usable
end-to-end. It closes the three language items under **Features** in `docs/TODO.md`.

Three pieces of work, all driven off the parsed `ParserLanguage`:

1. **Detect the language** of the captured Messages text (with an explicit user override).
2. **Format displayed numbers** in the VSIX using the parsed language's separators.
3. **Localize the tool-window headers and labels** to the parsed language.

### Two decisions confirmed with the user

- **Settings UI** — the issue text says "DialogPage", but this codebase was deliberately
  migrated off `DialogPage`/`BaseOptionModel` to **Unified Settings** (`registration.json`).
  The override is a Unified Settings enum, consistent with the 5 existing options.
- **Number formats** — SQL Server's `STATISTICS` output is **not** digit-grouped on any
  server locale, so there is **no parsing change**. The locale concern is purely
  *display*: the VSIX formats numbers using the parsed language's separators
  (English `1,234` / Spanish-Italian `1.234`). Work item 2 is a VSIX-side concern.

Out of scope (separate bug, pinned by an existing test — do **not** touch): the Italian
`Messaggio` error-row misclassification
(`ParserItalianTests.ParseData_ItalianSample_MessaggioErrorIsCurrentlyInfoRow`).

## Approach

Language travels with the data: `Parser.ParseData` records the language it used on
`ParseResult.Language`; the VSIX renderer reads it back to drive both number formatting
and localized labels.

### Part A — Core: `ParserLanguage.cs`

- **Number format data.** Add a small immutable `NumberSeparators` type
  (`ThousandSeparator`, `DecimalSeparator` strings) and a
  `public NumberSeparators NumberFormat { get; set; }` property. English →
  `(",", ".")`; Spanish / Italian → `(".", ",")`. Data only — Core does not parse with it.
- **Localized UI strings.** Add string properties, English defaults equal to the strings
  currently hardcoded in `StatisticsViewBuilder` (English output stays byte-identical);
  es/it values transcribed verbatim from upstream `languagetext-{es,it}.json`:
  - Column headers (one per `IoColumn` in `StatisticsViewBuilder.ColumnSpec`):
    `HeaderRowNum`, `HeaderTable`, `HeaderScan`, `HeaderLogical`, `HeaderPhysical`,
    `HeaderPageServer`, `HeaderReadAhead`, `HeaderPageServerReadAhead`,
    `HeaderLobLogical`, `HeaderLobPhysical`, `HeaderLobPageServer`, `HeaderLobReadAhead`,
    `HeaderLobPageServerReadAhead`, `HeaderPercentRead`, `HeaderSegmentReads`,
    `HeaderSegmentSkipped`. Keep the `\n` break positions the current headers use.
  - Labels: `CpuLabel`, `ElapsedLabel`, `TotalLabel`, `CompileSectionLabel`,
    `ExecutionSectionLabel`, `TotalsLabel` (en `"Totals:"` / es `"Totales:"` /
    it `"Totali:"`), `RowsAffectedSuffix` / `RowAffectedSuffix` (leading space already
    in the JSON values), `CompletionTimeDisplayLabel`.
- **`Detect(string text)`.** New `public static ParserLanguage Detect(string text)`:
  - null / whitespace → `English`.
  - Score each language in `All` by scanning lines for **unambiguous** markers — the IO
    line prefix (`Table` / `Tabla` / `Tabella`, reusing the exact follow-char predicate
    from `Parser.DetermineRowType`, matched as a whole word so `Tabella` is not also
    counted as `Tabla`), the `CpuTime` fragment, the `ExecutionTime` / `CompileTime`
    headers, and `RowsAffected` variants.
  - Strictly-highest score wins; tie or zero → `English`.

### Part B — Core: `Parser.cs` / `ParseResult.cs`

- Add `public ParserLanguage Language { get; set; }` to `ParseResult`.
- `Parser.ParseData` sets `result.Language = lang`. **No other parser changes** — the
  three numeric regexes and `int.TryParse(..., InvariantCulture)` stay exactly as-is.

### Part C — VSIX: language override setting

- **`registration.json`** — add `statisticsParser.language`: `type` `"string"`,
  `default` `"auto"`, `enum` `["auto","en","es","it"]`,
  `enumItemLabels` `["Auto-detect","English","Spanish","Italian"]` (arrays equal length).
- **`StatisticsParserOptions.cs`** — add `enum LanguageOption { Auto, English, Spanish,
  Italian }`, `const string LanguageMoniker = "statisticsParser.language"`, a
  `static LanguageOption Language = Auto` field, and a string-compare cascade in
  `Refresh()` (same shape as `FontSize`). Add
  `public static ParserLanguage ResolveLanguage(string text)` — fixed option → matching
  `ParserLanguage` singleton; `Auto` → `ParserLanguage.Detect(text)`.
- **`StatisticsParserControl.xaml.cs`** — add `LanguageMoniker` to the settings-change
  subscription list and to the `needsReparse` test in `OnSettingsChanged`.

### Part D — VSIX: wire the three call sites

Replace `ParserLanguage.English` with `StatisticsParserOptions.ResolveLanguage(<text>)`:

- `InPaneTab/TabPageSupervisor.cs:292` — `capture.Text`
- `Commands/ParseStatisticsCommand.cs:46` — `result.Text`
- `Controls/StatisticsParserControl.xaml.cs:122` — `_lastText`

### Part E — VSIX: localized labels + locale-aware number display

- In `StatisticsParserControl.Render()`, derive once:
  `var lang = parsed?.Language ?? ParserLanguage.English;` and a `NumberFormatInfo`
  built from `lang.NumberFormat`. Pass both into the builder calls that need them;
  `BuildSectionLabel("Totals:")` → `BuildSectionLabel(lang.TotalsLabel)`.
- **Localized labels** — replace the static `ColumnSpec` dictionary with a
  `BuildColumnSpec(ParserLanguage)`. Thread `lang` through `BuildIoSection` /
  `BuildGrandIoSection` / `BuildIoTable` / `AddIoColumns` / `BuildTimeSection` /
  `BuildGrandTimeSection` / `BuildTimeGrid` / `AddTimeColumns`. Replace hardcoded
  `"Row Num"`, `"Table"`, `"CPU"`, `"Elapsed"`, the `CompileLabel` / `ExecutionLabel` /
  `TotalLabel` consts, the `BuildRowsAffected` suffix, and the `BuildCompletion`
  `"Completion time: "` prefix with `lang.*` properties.
- **Locale-aware number display** — replace `CultureInfo.CurrentCulture` in the three
  integer-formatting sites (`IntegerThousandsConverter.Convert`, `RowNumDisplay`,
  `BuildRowsAffected`) with the language-derived `NumberFormatInfo`, and format the
  percent column with the same `NumberFormatInfo`. `BuildCompletion`'s *date* formatting
  stays on `CurrentCulture`. `TimeFormatter` is locale-neutral and unchanged.

### Part F — Tests

- **Must still pass unchanged** — all existing test files, including the pinned Italian
  `Messaggio` test. They pass because the parser is untouched.
- **New / extended tests:**
  - `ParserLanguageTests.cs` — `Detect` cases: English / Spanish / Italian samples →
    correct singleton; `""` / `null` / whitespace / non-statistics text → English; a
    `Tabella`-prefixed line is not misdetected as Spanish. `NumberFormat` assertions.
  - `ParserTests.cs` — assert `ParseData` sets `result.Language`.
- The VSIX has no test project — verified by build + manual smoke.

### Part G — Docs

- `docs/TODO.md` — remove the three completed Features items.
- `docs/TECHNICAL.md` §4 "Language Support" — document `NumberFormat`, the new
  localized-string properties, `Detect()`, and `ParseResult.Language`.

## Verification

1. `dotnet build StatisticsParserExtension.sln`
2. `dotnet test source/StatisticsParser.Core.Tests` — all existing + new tests green.
3. `msbuild source/StatisticsParser.Vsix /p:Configuration=Release /p:Platform=x64`.
4. Reinstall into SSMS 22 and smoke-test Auto-detect + fixed-language override + that
   English output is visually identical to before.

## Order

A → B → F (gate on green tests) → C → D → E → G → verification.
