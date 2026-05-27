# TODO

## Features

- [x] **Compare Statistics Output** — Set a Statistics Parser tab as comparison base, this tab will no longer be updated. Subsequent parses will create two additional tabs. The first new tab will be the output of the messages tab. The second new tab will show the differences between the two.
  - Follow-up: `SegmentSkipped` polarity is treated as lower-is-better in v1, which is wrong for columnstore segment-elimination workloads where higher counts indicate effective pruning. Revisit per-metric polarity (configurable, or auto-detected).

## Distribution

- [ ] **Visual Studio Marketplace** — publish both VSIX packages to the VS Marketplace so users can install directly from SSMS via Extensions > Manage Extensions.
- [ ] **Chocolatey** — create a Chocolatey package for the extension to support automated/enterprise installs.
- [ ] **winget** — submit a winget manifest to the Windows Package Manager Community Repository.
