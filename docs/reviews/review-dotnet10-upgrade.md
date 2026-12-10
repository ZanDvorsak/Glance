# Review: .NET 8 to .NET 10 retarget (`claude/dotnet10-upgrade`, b1ea4c8)

## Verdict

**Merge after fixes.** The fixes are small. The retarget is clean: it builds, all 1488 tests pass, and no .NET 9/10 breaking change hits the code.
One doc claim is wrong (finding 3). Before a release, do the test install by hand. It should cover CET (finding 1) and the upgrade over 0.3.2 (finding 2).

## Findings, most severe first

### 1. Medium (unverified risk): the exes are now CET-compatible, and the USB and Skia native DLLs are not

- Where: `src/Glance.Service/Glance.Service.csproj:6`, `src/Glance.Runner/Glance.Runner.csproj:5`, `src/Glance.App/Glance.App.csproj:5` (the TFM change).
- What changes: since .NET 9 the apphost is linked with `/CETCOMPAT`. I read the PE headers. The new `Glance.Service.exe`, `Glance.Runner.exe` and
  `Glance.App.exe` are marked CETCOMPAT. The 0.3.2 exes are not. `C:\Windows\System32\libusb0.dll` (libusb-win32 from Zadig), `libSkiaSharp.dll`
  and `libHarfBuzzSharp.dll` are not marked. On a CPU with shadow stacks (Intel 11th gen or newer, AMD Zen 3 or newer), Windows now enforces
  hardware stack protection in these processes. In the default compatibility mode, a violation inside a module without the mark is tolerated,
  so this should work. But libusb0 is the core path of a LocalSystem service, and neither CI nor the tests load it.
- If it goes wrong: the service, tray app or editor dies with a fast-fail (`0xC0000409`) during USB I/O or rendering. The service then
  restarts in a loop.
- Suggestion: on a CET-capable PC, test the installed service with the real display. Also test the tray app and the editor.
  Check Windows Security > Device security > Core isolation > "Kernel-mode Hardware-enforced Stack Protection" and the
  exploit-protection "Hardware-enforced Stack Protection" status. If anything crashes, add `<CETCompat>false</CETCompat>` to the affected
  project. Add one line on this to the walkthrough's "Not checked by hand" list.

### 2. Low: an upgrade over 0.3.2 leaves 201 stale .NET 8 files in Program Files

- Where: `installer/Glance.iss:48-50` (`[InstallDelete]` only removes `Glance.SensorHost.*`).
- What happens: I compared the 0.3.2 package (`dist\Glance` in the main checkout, runtime 8.0.34) with this branch's package. 201 files exist only in the old one:
  - 32 top-level files: the WPF assemblies, `DirectWriteForwarder.dll`, `WindowsFormsIntegration.dll` and `UIAutomation*.dll`. Also four native WPF DLLs
    (`wpfgfx_cor3`, `PresentationNative_cor3`, `PenImc_cor3`, `D3DCompiler_47_cor3`), `vcruntime140_cor3.dll` and `mscordaccore_amd64_amd64_8.0.*.dll`.
  - 169 WPF satellite resource files, 13 in each of the 13 language folders.

  They are harmless at run time:
  - Each self-contained app loads only what its `.deps.json` lists, and those files are replaced.
  - Every file name that is in both versions is overwritten, because `[Files]` uses `ignoreversion`.
  - None of the leftover native DLL names matches a DLL that anything loads by bare name. That matters because the service searches its
    own folder (`src/Glance.Service/Program.cs:20`, `LoadLibrarySearchApplicationDir`).
  - The folder is admin-only.
  - Uninstall removes them, because Inno appends to the 0.3.2 uninstall log.

  Still, they waste about 40 MB, and they leave unused native binaries next to a SYSTEM service.
- Suggestion: add precise `[InstallDelete]` lines. `WindowsBase.dll` is still shipped, and the language folders keep 4 WinForms files each, so
  do not delete whole folders or broad patterns. For example:
  `{app}\Presentation*.dll`, `{app}\*_cor3.dll`, `{app}\UIAutomation*.dll`, `{app}\DirectWriteForwarder.dll`, `{app}\ReachFramework.dll`,
  `{app}\System.Printing.dll`, `{app}\System.Xaml.dll`, `{app}\System.Windows.Controls.Ribbon.dll`, `{app}\System.Windows.Input.Manipulations.dll`,
  `{app}\System.Windows.Presentation.dll`, `{app}\WindowsFormsIntegration.dll`, `{app}\mscordaccore_amd64_amd64_8.*.dll`, and in each
  language folder `Presentation*.resources.dll`, `ReachFramework.resources.dll`, `System.Xaml.resources.dll`,
  `System.Windows.Controls.Ribbon.resources.dll`, `System.Windows.Input.Manipulations.resources.dll`, `UIAutomation*.resources.dll`,
  `WindowsBase.resources.dll` and `WindowsFormsIntegration.resources.dll`. `ReviewFixTests.N4_*` only checks that the SensorHost line is present,
  so extra lines do not break it. This can also be a separate change. If it is, say so in the walkthrough (it already does).

### 3. Low (docs): the walkthrough says the language folders are gone. They are not.

- Where: `docs/walkthroughs/dotnet10-upgrade.md:53-57`, and `:68` ("the language folders").
- What is wrong: the new package still has all 13 language folders (`cs` ... `zh-Hant`). Each one holds 4 WinForms resource DLLs:
  `System.Windows.Forms`, `.Primitives`, `.Design` and `Microsoft.VisualBasic.Forms`. That is 52 files. Only the 13 WPF resource DLLs in each folder went away.
  So "WinForms' built-in framework messages are English only now" is false. They are still localized, as on .NET 8.
- Suggestion: say that the WPF satellite resources went away and the WinForms ones stay. Drop the "English only" sentence.
  Optional: if the localized WinForms strings are not wanted, `<SatelliteResourceLanguages>en</SatelliteResourceLanguages>` in the Runner
  would remove the 52 files. That is a separate decision.

### 4. Low: nothing pins or checks the SDK version

- Where: `build/publish.ps1:28-30`. There is no `global.json`.
- What happens: on a PC with only the .NET 8 SDK, the script's check passes (`dotnet` exists). Then every project fails with NETSDK1045
  ("does not support targeting .NET 10.0"). That error is less clear than the script's own hint.
- Suggestion: make `publish.ps1` check `dotnet --list-sdks` for a `10.` SDK and throw the existing winget hint if none is found.
  Or add a `global.json` with `"version": "10.0.100", "rollForward": "latestFeature"`. CI is fine as it is (`setup-dotnet 10.0.x`).

### 5. Info: LibreHardwareMonitorLib now uses its net10.0 build

- Where: `dist\Glance\Glance.Service.deps.json`. It now loads `runtimes/win-x64/lib/net10.0/LibreHardwareMonitorLib.dll`. On .NET 8 it loaded `.../net8.0/...`.
- Same package version (0.9.6), but a different binary runs the sensors in the service. Nothing to change. The sensor check in the test install
  covers it. NuGet pruning also dropped framework-provided packages (`System.Threading.AccessControl`, the non-Windows `System.IO.Ports`
  natives) from the deps files. That has no effect on Windows.

### 6. Info: .NET 10 no longer handles CTRL_SHUTDOWN_EVENT and CTRL_CLOSE_EVENT

- `Glance.Service` is a console-subsystem exe. On .NET 8 the runtime turned these console events into a graceful exit (`ProcessExit`). On .NET 10
  the OS default applies, which ends the process at once. Glance does not rely on `ProcessExit`. It blanks on `SERVICE_CONTROL_PRESHUTDOWN`
  and `SHUTDOWN`, which come first (`src/Glance.Service/NativeService.cs:106-107`), and `ServiceLog` writes each line unbuffered with
  `File.AppendAllText`. So no change is expected. The shutdown-blanking hand check covers it.

## What I checked

- `git diff main...HEAD`. All seven projects moved, the CI version moved, and the test paths were updated. `git grep` finds no other `net8`/`.NET 8`/`8.0.x`
  reference except the historical note in `RunnerEnvironment.cs:11`, which is fine to keep.
- Built with SDK 10.0.405: `dotnet build src/Glance.sln -c Release` (also `--no-incremental`). 0 errors. The warnings are CA1416, CS0618 (SkiaSharp),
  CS0649, CS8602 and xUnit only. There are no SYSLIB or NU19xx (transitive audit) warnings. CA2007 stays an error in Core and nothing fires.
- `dotnet test src/Glance.Tests -c Release`: 1488 passed, 0 failed.
- The published package already in the worktree's `dist\` (this branch): 175 MB, 323 files, zip 70.6 MB. This matches the docs.
  The runtimeconfigs target 10.0.16. `StartupHookProvider.IsSupported` is still false for the service and the tray app. The Runner's
  `EnableUnsafeBinaryFormatterSerialization` went from true to false. Nothing uses BinaryFormatter: there is no `.resx`, `Clipboard`,
  `DataObject` or `[Serializable]` use.
- The package file list compared with 0.3.2, as in findings 2 and 3. Nothing the apps use disappeared: no source file uses WPF types. The removed files are
  WPF only, and the Runner's deps.json no longer lists any `Presentation*`. All third-party and native DLLs are still there (SkiaSharp,
  HarfBuzz, ANGLE, HidSharp, System.Management, LibreHardwareMonitor and its dependencies).
- CET marks read from the PE headers (finding 1).
- The .NET 9 and .NET 10 breaking-change lists, checked against the code:
  - P/Invoke: all imports use `DllImportSearchPath.System32` (libusb0 at assembly level). The .NET 10 `AssemblyDirectory`-only change and the
    single-file change do not apply.
  - System.Text.Json: no `JsonPolymorphic` or `ReferenceHandler`, so the new metadata-name conflict check does not apply.
  - Pipes: there is no listed behaviour change. The real-pipe ACL, owner and CurrentUserOnly tests pass.
  - WinForms: no StatusStrip, no `OutOfMemoryException` catches, and no obsolete Clipboard APIs.
  - Saturating float-to-int casts: the byte and colour casts are clamped first, and NaN is filtered (`Theme.Bound`, `SensorService.Finite`).
  - Empty environment variables: no child-process environment edits.
  - Zip UTF-8 flag: the theme import validates every path whatever its encoding.
  - Env-var precedence over runtimeconfig: there is no environment variable for `StartupHookSupport`. The service's environment comes from the SCM.
  - C# 14: no `field` identifier. The only `.Reverse()` is on an `ObservableCollection`, so it is not affected by span overloads.
- Docs: the README, AGENTS.md, WALKTHROUGH.md and publish.ps1 texts are accurate, apart from finding 3. .NET 8 support does end on 10 November 2026.

## Only checkable by hand

- The test install over 0.3.2 (the installer was not built or run here). After it, the service starts, the display shows the theme, the sensors
  (CPU temperature) work, and the editor's live preview, the desktop widget and the full-screen display work.
- Run the same steps on a CET-capable CPU (finding 1).
- Blanking on sleep, shutdown and sign-out with the display attached.
- The tray menu and the widget at PerMonitorV2 on a scaled monitor, and the editor's Avalonia windows (now with Avalonia's analyzers and generators active).
- That Program Files holds the leftovers from finding 2 after the upgrade, and that uninstall removes them.
- CI on GitHub (nothing was pushed).
