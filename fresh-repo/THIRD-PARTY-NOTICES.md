# Third-party notices

Glasstake is proprietary software (see `LICENSE`). It uses the third-party components below, each under its own
license. Those licenses apply to those components; nothing in Glasstake's license limits them.

> **Draft for attorney review (R1, 2026-12-13).** Generated from the real NuGet restore of the shipped programs
> (`Glasstake.Studio`, `Glasstake.Cli`, `Glasstake.Mcp`; `net9.0-windows10.0.19041.0`, `win-x64`, self-contained, as
> `installer/build.ps1` publishes them). License names come from each package's `.nuspec` (`<license>` /
> `<licenseUrl>`), not from memory. Items marked **CHECK** are unclear and need a decision before the first release.
> Before each release, re-run the restore and compare (see `MIGRATION.md`, "Keeping this file current").
>
> For the shipped installer, the full license texts (not only names and links) must be included, for example as a
> `licenses/` folder installed next to the programs. MIT and Apache-2.0 both require the license text (and Apache-2.0
> any NOTICE file) to go with binary copies. **TODO**: add the texts and install them with the setup.

## 1. Bundled in the installer (redistributed)

### .NET runtime (self-contained)

The installer contains the .NET 9 runtime, because the programs are published self-contained.

| Component | Version (restore of 2026-12-13) | License | Link |
| --- | --- | --- | --- |
| .NET runtime (`Microsoft.NETCore.App.Runtime.win-x64`) | 9.0.x (9.0.23 at restore; the CI SDK decides) | MIT | https://github.com/dotnet/runtime/blob/main/LICENSE.TXT |
| Windows Desktop runtime incl. WPF (`Microsoft.WindowsDesktop.App.Runtime.win-x64`) | 9.0.x | MIT | https://github.com/dotnet/wpf/blob/main/LICENSE.TXT |
| Windows SDK projection for .NET (`Microsoft.Windows.SDK.NET.dll`, `WinRT.Runtime.dll` from `Microsoft.Windows.SDK.NET.Ref`) | 10.0.19041.57 | **CHECK**: nuspec only says `licenseUrl` https://aka.ms/WinSDKLicenseURL (Windows SDK license terms). `WinRT.Runtime.dll` comes from C#/WinRT (https://github.com/microsoft/CsWinRT, MIT). Confirm that the SDK license allows redistribution of `Microsoft.Windows.SDK.NET.dll` with an app (it is copied into every self-contained .NET Windows app by the SDK, which suggests so, but the terms should be read). | https://aka.ms/WinSDKLicenseURL |

Notes on the runtime:
- The .NET runtime pack carries its own `THIRD-PARTY-NOTICES.TXT` (45 notices at 9.0.23: zlib-ng, Brotli, xxHash,
  mimalloc, LLVM parts, Unicode data, …). **CHECK**: ship that file with the installer (for example as
  `licenses/dotnet-runtime-THIRD-PARTY-NOTICES.txt`); a self-contained publish does not copy it by itself.
- The Windows Desktop pack contains native files (`D3DCompiler_47_cor3.dll`, `vcruntime140_cor3.dll`,
  `wpfgfx_cor3.dll`, `PresentationNative_cor3.dll`, `PenImc_cor3.dll`). The package license is MIT (Copyright .NET
  Foundation and Contributors). **CHECK**: `D3DCompiler_47` and `vcruntime140` are Microsoft redistributables inside
  that MIT package; confirm no separate terms apply.

### NuGet packages (direct and transitive) that ship

"Used by" lists the program that pulls the package in; all three programs are merged into one folder.

| Package | Version | License (from nuspec) | Copyright (from nuspec) | Used by | Link |
| --- | --- | --- | --- | --- | --- |
| WPF-UI | 4.3.0 | MIT | Copyright (C) 2021-2026 Leszek Pomianowski and WPF UI Contributors | Studio (Mcp via Studio) | https://github.com/lepoco/wpfui |
| WPF-UI.Abstractions | 4.3.0 | MIT | same | Studio | https://github.com/lepoco/wpfui |
| Vortice.MediaFoundation | 3.6.2 | MIT | Copyright (c) Amer Koleci and Contributors | Export (all) | https://github.com/amerkoleci/Vortice.Windows |
| Vortice.DirectX | 3.6.2 | MIT | Copyright (c) Amer Koleci and Contributors | Export (all) | https://github.com/amerkoleci/Vortice.Windows |
| Vortice.Mathematics | 1.9.2 | MIT | Copyright (c) Amer Koleci and Contributors | Export (all) | https://github.com/amerkoleci/Vortice.Mathematics |
| SharpGen.Runtime | 2.2.0-beta | MIT | (c) 2010-2017 Alexandre Mutel, 2017-2023 Jeremy Koritzinsky, … | Export (all) | https://github.com/SharpGenTools/SharpGenTools |
| SharpGen.Runtime.COM | 2.2.0-beta | MIT | same | Export (all) | https://github.com/SharpGenTools/SharpGenTools |
| ModelContextProtocol | 2.2.0 | Apache-2.0 | © Model Context Protocol a Series of LF Projects, LLC. | Mcp | https://github.com/modelcontextprotocol/csharp-sdk |
| ModelContextProtocol.Core | 2.2.0 | Apache-2.0 | same | Mcp | https://github.com/modelcontextprotocol/csharp-sdk |
| Microsoft.Extensions.AI.Abstractions | 10.8.3 | MIT | © Microsoft Corporation | Mcp | https://github.com/dotnet/extensions |
| Microsoft.Extensions.Hosting (+ .Abstractions) | 10.0.13 | MIT | © Microsoft Corporation | Mcp | https://github.com/dotnet/runtime |
| Microsoft.Extensions.Caching.Abstractions | 10.0.10 | MIT | © Microsoft Corporation | Mcp | https://github.com/dotnet/runtime |
| Microsoft.Extensions.Configuration (+ .Abstractions, .Binder, .CommandLine, .EnvironmentVariables, .FileExtensions, .Json, .UserSecrets) | 10.0.13 | MIT | © Microsoft Corporation | Mcp | https://github.com/dotnet/runtime |
| Microsoft.Extensions.DependencyInjection (+ .Abstractions) | 10.0.13 | MIT | © Microsoft Corporation | Mcp | https://github.com/dotnet/runtime |
| Microsoft.Extensions.Diagnostics (+ .Abstractions) | 10.0.13 | MIT | © Microsoft Corporation | Mcp | https://github.com/dotnet/runtime |
| Microsoft.Extensions.FileProviders.Abstractions, .Physical; Microsoft.Extensions.FileSystemGlobbing | 10.0.13 | MIT | © Microsoft Corporation | Mcp | https://github.com/dotnet/runtime |
| Microsoft.Extensions.Logging (+ .Abstractions, .Configuration, .Console, .Debug, .EventLog, .EventSource) | 10.0.13 | MIT | © Microsoft Corporation | Mcp | https://github.com/dotnet/runtime |
| Microsoft.Extensions.Options (+ .ConfigurationExtensions), Microsoft.Extensions.Primitives | 10.0.13 | MIT | © Microsoft Corporation | Mcp | https://github.com/dotnet/runtime |
| System.Diagnostics.DiagnosticSource, System.Diagnostics.EventLog, System.IO.Pipelines, System.Text.Encodings.Web, System.Text.Json | 10.0.13 | MIT | © Microsoft Corporation | Mcp | https://github.com/dotnet/runtime |
| System.Net.ServerSentEvents | 10.0.10 | MIT | © Microsoft Corporation | Mcp | https://github.com/dotnet/runtime |

Apache-2.0 (ModelContextProtocol): the license requires its text and any `NOTICE` file of the project to go with
redistributed binaries. **CHECK**: whether the csharp-sdk repository has a NOTICE file at the shipped version; include
it if so.

`SharpGen.Runtime` is a pre-release (`2.2.0-beta`) chosen by Vortice; license is MIT all the same.

### Fonts, icons, images

- No font files, icon files or images from third parties are in the repository or the installer (checked: no
  `.ttf`, `.otf`, `.woff`, `.ico` outside build output; the WPF UI package contains no font file).
- Studio uses **Segoe UI / Segoe Fluent Icons / Segoe MDL2 Assets** through WPF UI. These fonts are part of Windows
  and are **not** shipped; they are used from the user's system. **CHECK**: confirm nothing else is needed for
  screenshots or videos in marketing that show these glyphs (Microsoft font redistribution rules do not apply
  when the font is not redistributed).
- The app has no icon yet (waits for the Glasstake logo). When it gets one, record its origin here.

### Installer: Inno Setup

| Component | License | Link |
| --- | --- | --- |
| Inno Setup 6 (compiler `ISCC.exe` on the build machine; its setup and uninstaller stub is part of every `Glasstake-Setup-*.exe`) | "Inno Setup License" (permissive; "Permission is granted to anyone to use this software for any purpose, including commercial applications …"); Copyright (C) 1997-2026 Jordan Russell, portions Copyright (C) 2000-2026 Martijn Laan | https://github.com/jrsoftware/issrc/blob/main/license.txt |

Read from `license.txt` in the jrsoftware/issrc repository on 2026-12-13. Conditions: keep copyright notices and the
web addresses that are in place in binaries (the setup's About box); do not misrepresent the origin; acknowledgment
in product documentation "would be appreciated but is not required".

**CHECK**: the Inno Setup web site (jrsoftware.org) also talks about commercial licenses for commercial users; it
could not be reached from this session (DNS), so whether a commercial license is expected for Glasstake (a paid
product) is **not verified**. Read https://jrsoftware.org/isorder.php before the first paid release.

## 2. Not shipped (development, tests, CI)

Used to build and test Glasstake, never part of the installer.

| Component | Version | License (from nuspec / manifest) | Note |
| --- | --- | --- | --- |
| .NET SDK | 9.0.x | MIT | Build |
| xunit (and xunit.core, .assert, .abstractions, .analyzers, .extensibility.*) | 2.4.1 | Apache-2.0 per `licenseUrl` https://raw.githubusercontent.com/xunit/xunit/master/license.txt (**CHECK**: the nuspec has only a URL, no license expression) | Tests |
| xunit.runner.visualstudio | 2.4.3 | MIT | Tests |
| Microsoft.NET.Test.Sdk, Microsoft.TestPlatform.*, Microsoft.CodeCoverage | 17.1.0 | "Microsoft Software License Terms – Microsoft .NET Library" (file `LICENSE_NET.txt` in the package) | Tests, not redistributed |
| Electron (`samples/electron`, devDependency, not committed) | 44.6.0 | MIT | Sample app for tests only |
| GitHub Actions: actions/checkout@v4, actions/setup-dotnet@v4, actions/upload-artifact@v4 | v4 | MIT | CI; referenced, not copied |
| Chocolatey `innosetup` package | latest | installs Inno Setup (see above) | CI (`release.yml`) |

## 3. Explicitly not used

- No GPL/LGPL/AGPL component is bundled: no FFmpeg, no Gifski. GIF and APNG encoders are Glasstake's own; MP4 uses
  Windows Media Foundation (part of Windows) through Vortice.
- No code from the earlier open-source fork is in the fresh repository (see `MIGRATION.md`, "Clean-room evidence").
- Windows OCR (`Windows.Media.Ocr`) and UI Automation are Windows APIs, used from the user's system, not shipped.
