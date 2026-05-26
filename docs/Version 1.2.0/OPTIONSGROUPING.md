# Options page grouping

## Context

The Statistics Parser options page in SSMS 22 (Tools > Options > Statistics
Parser) used to show all 7 settings as a flat list under a single Unified
Settings category. As options accumulated, the page got hard to scan and there
was no obvious home for new settings. This change groups the existing 7
options into three subcategories.

Final layout (top-to-bottom):

- **Display**
  - Font Size
  - Temp Table Names
  - Banded Rows
  - Hide All-Zero Columns
  - Convert Completion Time to local time
- **General**
  - Language
- **Updates**
  - Check for Updates

Display is placed first because it's the group users touch most often. Within
Display, the most visually impactful settings (font size, temp table name
rendering) come before the finer toggles.

## Approach

Unified Settings does **not** support migration between non-legacy monikers
(the editor's own [registration.json][editor-reg] notes this explicitly: *"setting
migration is not supported for non-legacy settings"*). Renaming the property
keys would therefore orphan existing user values.

Instead, Unified Settings provides a `placements` field that lets a property
*visually* appear under any category, regardless of its moniker's dotted
prefix. The moniker stays stable (so saved user values keep working) and the
UI relocates the property.

The change is contained entirely to
[registration.json](../source/StatisticsParser.Vsix/UnifiedSettings/registration.json):

- Three new subcategories under `statisticsParser` (`statisticsParser.display`,
  `statisticsParser.general`, `statisticsParser.updates`) each carrying an
  `order: N` field that controls vertical position in the Tools > Options tree.
- Each existing property gains a `placements` array pointing to its target
  subcategory, plus an `order: N` controlling its position within that
  subcategory.
- No moniker keys, defaults, titles, or descriptions change.

Because monikers are unchanged, no code changes are needed:

- [StatisticsParserOptions.cs](../source/StatisticsParser.Vsix/Options/StatisticsParserOptions.cs)
  reads via the same const strings.
- [StatisticsParserControl.xaml.cs](../source/StatisticsParser.Vsix/Controls/StatisticsParserControl.xaml.cs)
  subscribes to the same monikers and still passes `"statisticsParser"` (the
  root category key) to `cmdidToolsOptions`, which now expands into the three
  subcategories.

## Findings worth keeping

- **The `migration` block in registration.json is legacy-only.** It maps a
  Unified Settings property to an *old* `SettingsManager` store path — useful
  only when porting a pre-Unified-Settings option into the new system. It
  cannot rename one Unified Settings moniker to another. This is stated in
  the editor's registration.json itself: *"setting migration is not supported
  for non-legacy settings."*
- **`placements` decouples the moniker from the display location.** A property
  with moniker `a.b.c` and `placements: [{ "category": "x.y" }]` appears
  under `x.y` in the UI. The moniker prefix `a.b` does not have to be a
  declared category.
- **`order` is per-parent.** A property's `order` sorts it within its
  *placed* category (not its moniker prefix). A category's `order` sorts it
  within its parent category.
- **Reference file.** The editor's
  [registration.json][editor-reg] is the most complete public example of
  Unified Settings schema features. Grep it for `placements`, `order`,
  `enableWhen`, `visibleWhen`, `additionalKeywords`, `legacyOptionPageId`,
  and `enumIntegerToString` when designing a new options page.
- **Concrete `placements` example.** `textEditor.advanced.inCodeLightBulb`
  has moniker prefix `textEditor.advanced` but is placed in `textEditor.margin`
  — exactly the pattern used here.

## Verification

1. `msbuild source/StatisticsParser.Vsix /p:Configuration=Release` succeeds.
2. Reinstall via VSIXInstaller (uninstall + install), run
   `SSMS.exe /UpdateConfiguration /RootSuffix Exp`, then launch.
3. Tools > Options > Statistics Parser shows three subnodes in the order
   **Display**, **General**, **Updates**, with the seven options correctly
   bucketed and the within-Display sequence Font Size → Temp Table Names →
   Banded Rows → Hide All-Zero Columns → Convert Completion Time.
4. **Persistence check**: change a value in a subcategory, close Options,
   reopen — value persists.
5. **No-reset check**: any user who customized a setting before this change
   should see that value preserved after upgrade, because monikers are
   unchanged.
6. **Live update check**: the Statistics Parser tool window honors changes
   immediately (it subscribes to moniker change events) — change Banded Rows,
   parse, confirm rendering follows the new value without restart.

[editor-reg]: file:///C:/Program%20Files/Microsoft%20SQL%20Server%20Management%20Studio%2022/Release/Common7/IDE/CommonExtensions/Microsoft/Editor/UnifiedSettings/registration.json
