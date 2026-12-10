# Walkthrough: .NET 8 to .NET 10 (LTS)

Branch `claude/dotnet10-upgrade`, from `main` at 85ad2c2 (0.3.2). Not pushed, not merged.

Support for .NET 8 ended on 10 November 2026. .NET 10 is the current LTS. Releases are self-contained, so users still install no .NET.

## What changed

| File | Change |
|---|---|
| `Glance.Core`, `Glance.App`, `Glance.Tests`, `Glance.Demo`, `UsbProbe` `.csproj` | `net8.0` -> `net10.0` |
| `Glance.Runner`, `Glance.Service` `.csproj` | `net8.0-windows` -> `net10.0-windows` |
| `.github/workflows/ci.yml` | `dotnet-version: 8.0.x` -> `10.0.x` |
| `src/Glance.Tests/ReviewFixTests.cs` | the fake development paths in the `DevPaths.FindSibling` tests now say `bin\Release\net10.0[-windows]` (the code itself never names a TFM) |
| `AGENTS.md`, `README.md`, `docs/WALKTHROUGH.md`, `build/publish.ps1` | exe paths, ".NET 10 (LTS), C# 14", the SDK hint (`winget install Microsoft.DotNet.SDK.10`), the Desktop Runtime for `-FrameworkDependent`, and the new package sizes |

| `installer/Glance.iss` | after the review: `[InstallDelete]` names the 201 .NET 8 files the new package no longer ships, one file at a time (see "Upgrade leftovers" below) |
| `global.json` (new) | after the review: pins SDK 10.0.x (`10.0.100`, `rollForward: latestFeature`), so a PC with only an older SDK gets a clear "install the 10.0 SDK" message |

`build/make-installer.ps1` needed no change. The installer takes `dist\Glance\*` with a wildcard.
`RunnerEnvironment.cs` still says "Measured with .NET 8.0". That is a record of when the measurement was made, so it stays as written.

### NuGet packages: none moved

All of them restore and build on net10.0 as they are, and none is reported vulnerable (`dotnet list package --vulnerable --include-transitive`):
Avalonia 12.2.0 (+ ColorPicker, Desktop, Fonts.Inter, Themes.Fluent), CommunityToolkit.Mvvm 8.4.2, SkiaSharp 4.157.0,
LibreHardwareMonitorLib 0.9.6, xunit 2.5.3, xunit.runner.visualstudio 2.5.3, Microsoft.NET.Test.Sdk 17.8.0, coverlet.collector 6.0.0.
The test packages are old but work, and updating them is not needed for this change.

### Warnings

- No new warnings and no new errors. CA2007 is still an error in Core, and it found nothing. No SYSLIB obsoletions or new analyzer rules fired.
  Unique warning lines were compared file by file and line by line.
- Two warnings went away. Both were `CS9057`: Avalonia 12's own analyzers and source generators (`Avalonia.Analyzers.CSharp`, `Avalonia.Generators`)
  are built for Roslyn 4.14, and the .NET 8 SDK's compiler (4.11) could not load them. On the .NET 10 SDK they load and run for the
  first time. They found nothing, and the editor builds its UI in code, so they generate nothing for it.
- Ten CA1416 warnings went away too. In .NET 10 the `PipeAccessRights` enum members no longer carry the Windows-only mark. The affected uses are in `ServicePipeSecurity.cs`
  and `RunnerServiceTests.cs`.
- Every warning that is left is the same, file and line, as on .NET 8. Most are CA1416 in the tests, plus xUnit1031, CS0618, xUnit2013, xUnit2000, CS8602 and CS0649.

## What was verified

| Check | .NET 8 (SDK 8.0.428, baseline on this branch's base) | .NET 10 (SDK 10.0.405) |
|---|---|---|
| `dotnet build src/Glance.sln -c Release` | 0 errors, 194 unique warning lines | 0 errors, 182 unique warning lines (2 CS9057 and 10 CA1416 gone, none new) |
| `dotnet test src/Glance.Tests -c Release` | 1488 passed, 0 failed | **1488 passed, 0 failed** (about 21 s); after the review fixes **1489** (the new `[InstallDelete]` test) |
| `.\build\publish.ps1` (self-contained, ReadyToRun) | 216.7 MB, 517 files; zip 90.0 MB (the 0.3.2 package in the main checkout) | **173.5 MB, 323 files; zip 70.6 MB** (40 s) |
| `.\build\make-installer.ps1` (Inno Setup 6, unsigned; after the review) | `Glance-Setup-0.3.2.exe` 65.7 MB | **compiles, 52.4 MB** (still named 0.3.2: the version is not bumped on this branch; not run) |

These tests include the source scans: ConfigureAwait guard, UI-thread blocking, manifest `asInvoker`, service layout and installer text.
The published `Glance.Runner.runtimeconfig.json` and `Glance.Service.runtimeconfig.json` target `net10.0` and still have
`System.StartupHookProvider.IsSupported: false`.

### Why the package is 43 MB smaller

The .NET 8 package carried the whole WPF stack, which a WinForms app does not need: `PresentationFramework*`, `PresentationCore`,
`wpfgfx_cor3`, `D3DCompiler_47_cor3`, `System.Xaml` and the UIAutomation assemblies. Each of the 13 language folders (`de\`, `fr\`, `ja\`, ...)
also held 13 localized WPF resource files. The .NET 10 self-contained Windows Desktop runtime leaves all of that out. The language folders
still ship, each with its 4 localized WinForms resource files (`System.Windows.Forms`, `.Primitives`, `.Design`, `Microsoft.VisualBasic.Forms`),
so WinForms' built-in messages stay localized as on .NET 8. The new files are
`System.Private.Windows.Core`/`GdiPlus` (WinForms' shared code, now split out), `System.Formats.Nrbf`, `System.Linq.AsyncEnumerable`,
`System.Net.ServerSentEvents`, `clrgcexp` and the 10.0 `mscordaccore`.

## Not checked by hand

- **The tray app, the editor and the service were not started** from this build, from `bin` or from `dist`, and nothing was looked at on the real
  USB display, the desktop widget or the full-screen display. That covers frames on the display, sensors through LibreHardwareMonitor/PawnIO in the
  service, blanking on shutdown and sleep, the tray menu at PerMonitorV2, the editor's Avalonia windows (Skia rendering, ColorPicker, the
  `--setup`, `--new` and `--gallery` windows), FFmpeg video, and the pipes between the three processes on a real install. The tests cover the logic,
  not these.
- **The installer was built but not run** (`make-installer.ps1`, Inno Setup 6, unsigned). An upgrade over 0.3.2 has not been tried.
- **CET (review finding 1):** since .NET 9 the apphost is linked `/CETCOMPAT`. The three Glance exes now get hardware-enforced stack protection
  on a CPU with shadow stacks, and `libusb0.dll`, `libSkiaSharp.dll` and `libHarfBuzzSharp.dll` are not marked. This is expected to work in the
  default compatibility mode, but nothing has loaded libusb0 under it yet. The test install on the owner's Ryzen 7 5800X (Zen 3, CET-capable) covers it.
  If a Glance process dies with `0xC0000409` during USB I/O or rendering, add `<CETCompat>false</CETCompat>` to that project.
- **Upgrade leftovers (fixed after the review, not run):** an upgrade over 0.3.2 would leave 201 old .NET 8 files in Program Files, next to the
  SYSTEM service: 31 WPF and `*_cor3` DLLs, `mscordaccore_amd64_amd64_8.*.dll`, and the 13 WPF resource files in each of the 13 language folders.
  `[InstallDelete]` now names each one. There are no folder deletes and no broad patterns, because `WindowsBase.dll` and the 4 WinForms resource files per
  language folder still ship. `ReviewFixTests.N4_the_dotnet8_leftovers_...` checks that rule against a list of files that still ship. The list came from
  comparing the 0.3.2 package with this branch's package. The installer compiles, but it was not run: a test install over 0.3.2 should show those files gone,
  with the rest of Program Files intact.
- CI on GitHub was not run (nothing was pushed). `windows-latest` with `setup-dotnet` `10.0.x` is expected to work the same way as local.

## Suggested test install

1. `.\build\publish.ps1`, then `.\build\make-installer.ps1` on this branch.
2. Install over 0.3.2. Check that the service starts, that the tray app draws the theme on the USB display, that sensors show (CPU temperature needs the service),
   that the editor opens and its live preview reaches the display, and that the desktop widget and full screen work.
3. Sleep and wake, then shut down with the display attached, and look that it blanks.
