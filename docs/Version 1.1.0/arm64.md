# Issue #23 — Support ARM64 SSMS 22

## Context

The VSIX manifest only advertised `<ProductArchitecture>amd64</ProductArchitecture>`, so
the VSIX installer refused to install on ARM64 SSMS 22 (Windows-on-ARM). Erik Ejlskov
Jensen (`ErikEJ`) requested ARM64 support in issue #23, and `CR12-Allied` confirmed in
the same thread that the extension functions correctly on Windows-11-ARM64 / SSMS 22
ARM64 (Parallels on Apple Silicon M4 Pro) after rebuilding with `PlatformTarget=AnyCPU`
and adding `arm64` to the manifest.

The Vsix is pure managed code — no `DllImport`, no native references; `IntPtr` usage is
HWND interop only — so a single AnyCPU VSIX with two `<InstallationTarget>` entries
covers both architectures. No separate ARM64 artifact and no native payload needed.

This change also makes [docs/TECHNICAL.md](../TECHNICAL.md)'s Build & Packaging section
accurate: it already claimed "Both `StatisticsParser.Core` and `StatisticsParser.Vsix`
build as `AnyCPU`", but the csproj / .sln / appveyor / README all pinned the Vsix to
`x64`. They no longer do.

## Approach

Single AnyCPU VSIX, two `<InstallationTarget>` entries, drop `x64` everywhere the build
pipeline still hardcodes it. No code changes in `StatisticsParser.Core` (already AnyCPU
via SDK-style csproj defaults) or `StatisticsParser.Core.Tests`.

### Part A — VSIX manifest

[`source/StatisticsParser.Vsix/source.extension.vsixmanifest`](../../source/StatisticsParser.Vsix/source.extension.vsixmanifest) —
add a second `InstallationTarget` after the existing `amd64` one:

```xml
<Installation>
    <InstallationTarget Id="Microsoft.VisualStudio.Ssms" Version="[22.0,]">
        <ProductArchitecture>amd64</ProductArchitecture>
    </InstallationTarget>
    <InstallationTarget Id="Microsoft.VisualStudio.Ssms" Version="[22.0,]">
        <ProductArchitecture>arm64</ProductArchitecture>
    </InstallationTarget>
</Installation>
```

### Part B — VSIX project file (PlatformTarget → AnyCPU)

[`source/StatisticsParser.Vsix/StatisticsParser.Vsix.csproj`](../../source/StatisticsParser.Vsix/StatisticsParser.Vsix.csproj):

- Default `<Platform>` → `AnyCPU`.
- Both `'$(Configuration)|$(Platform)'` PropertyGroup conditions → `Debug|AnyCPU` /
  `Release|AnyCPU`.
- Both `<PlatformTarget>` → `AnyCPU`.
- `<OutputPath>` drops the `x64\` segment: `bin\Debug\` and `bin\Release\`.

### Part C — Solution file

[`StatisticsParserExtension.sln`](../../StatisticsParserExtension.sln) — all eight
Vsix project mappings (`{9D8C7B6A-…}.*`) point at `Any CPU` on both sides.
`SolutionConfigurationPlatforms` retains both `Any CPU` and `x64` entries so the old
`/p:Platform=x64` muscle memory still resolves (the Vsix just routes to `Any CPU`).

### Part D — CI / build scripts

- [`appveyor.yml`](../../appveyor.yml): `platform: Any CPU`; drop `/p:Platform=x64`;
  artifact paths drop the `x64\` segment.
- [`README.md`](../../README.md): build/install snippet drops `/p:Platform=x64` and the
  artifact path drops `x64\`.

### Part E — Docs

- [`docs/TECHNICAL.md`](../TECHNICAL.md) Build & Packaging — note both architectures,
  reference both `<ProductArchitecture>` entries.
- This file — `docs/Version 1.1.0/arm64.md`.

### Part F — Tests / verification

`StatisticsParser.Core.Tests` is unaffected. The VSIX has no test project. Verification
is build + manual smoke; ARM64 functional confirmation comes from CR12-Allied's
issue-thread comment.

## Verification

1. `dotnet build StatisticsParserExtension.sln`
2. `dotnet test source\StatisticsParser.Core.Tests`
3. `msbuild source\StatisticsParser.Vsix /p:Configuration=Release` (no `/p:Platform=x64`)
   — produces `source\StatisticsParser.Vsix\bin\Release\StatisticsParser.vsix`.
4. **AMD64 smoke** — uninstall the old build, reinstall via VSIXInstaller, run
   `SSMS.exe /UpdateConfiguration /RootSuffix Exp`, confirm Parse Statistics still works.
5. **ARM64 smoke** — relying on CR12-Allied's confirmation in issue #23.

## Order

A → B → C → D → E → verification.
