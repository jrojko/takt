---
title: Installing the tools and checking the environment
slug: instalace-nastroju
description: Which tools you need for what, how to install them and how to check that they work together.
sidebar: { order: 10 }
related: [kompatibilita, prvni-projekt, nastroje-a-mosaic, vscode, takt-automation]
sources: [TaktCompiler/tools/dist/README.md, TaktCompiler/README.md, TaktWorkbench/package.json, docs/developers/takt-automation.md]
---

For a first program, the compiler and Mosaic are enough. Add the other tools when you need them: none of them changes what the program does in the PLC.

| I want to | I need |
| --- | --- |
| Write and compile a program | the `takt` compiler |
| Run it in a simulator or in a PLC | also **Mosaic 2026.1** |
| Get completion and errors right in the editor | also VS Code and the **Takt Workbench** extension |
| Build and run Mosaic from VS Code or from the command line | also **TaktAutomation** and **TaktBridge**, for VS Code also **Takt Workbench** |
| Design a web hosted on the PLC | also **Web Designer** and Node.js |
| Control devices from Home Assistant | also the **Takt** integration in Home Assistant |

## Prerequisites

- A computer with 64-bit Windows and permission to install programs.
- Exact versions, and what has been tried on what, are summarized in the [compatibility table](/kompatibilita/). Check it mainly for your PLC series and Mosaic version.
- If you do not have ready-made packages, you need a complete checkout of the Takt repository and build tools. They are listed in the individual steps.

## 1. Mosaic

Install [Mosaic 2026.1](https://www.tecomat.cz/index.php/sw-nastroje/mosaic-programovani-plc/mosaic-ke-stazeni-aktualni-verze) from Teco. The scope of the license and the need for a license key are determined by the manufacturer; Takt changes nothing about them.

**Check:** Mosaic starts, and the installation folder has a `LIB` subfolder with libraries, for example `C:\Program Files (x86)\Teco\Mosaic 2026.1\LIB`. The compiler looks for `.mlb` libraries there by itself.

## 2. The takt compiler

**From the package.** Unpack the compiler archive for Windows x64 into a permanent folder, for example `C:\Tools\takt`. The program `bin\takt.exe` does not need .NET to be installed. Add the `bin` folder to the `PATH` variable of your account and open a new terminal.

**From the repository.** Install .NET SDK 10 and Java 11 or newer and follow [Building the compiler](/nastroje-a-mosaic/#building-the-compiler).

**Check:**

```powershell
takt --version
```

It prints the version, the language designation and the build fingerprint. If PowerShell cannot find the command, try the full path:

```powershell
& 'C:\Tools\takt\bin\takt.exe' --version
```

## 3. VS Code

Install [VS Code](https://code.visualstudio.com/Download) 1.100 or newer. The **Takt Workbench** extension is a `.vsix` file. Install it in **Extensions** with **Install from VSIX…**. If you do not have the package, `npm ci` and `npm run package` in the root of the repository create it; they need Node.js 22 or newer.

The extension finds the compiler in `PATH`. If it is not there, enter its absolute path in the user settings:

```jsonc
{
  "taktWorkbench.takt.compilerPath": "C:\\Tools\\takt\\bin\\takt.exe"
}
```

**Check:** open a folder with a `.taktproj` project, confirm that you trust the folder and run **PLC: Check Takt Project** from the command palette. The task ends without errors. Details are in [VS Code](/vscode/).

## 4. TaktAutomation and TaktBridge

You need this step for compiling `.takt` directly in Mosaic, for running from VS Code and for automatic verification of the web and the Home Assistant catalog.

1. Install the **.NET 10 Runtime** for x64.
2. Save `TaktAutomation.exe` and `TaktBridge.dll` into one permanent folder, for example `C:\Tools\TaktAutomation`. To build them from the repository, follow the [developer instructions](/takt-automation/#building-from-the-repository).
3. Close Mosaic and install Bridge into its `Application` folder:

```powershell
& 'C:\Tools\TaktAutomation\TaktAutomation.exe' bridge install --mosaic 'C:\Program Files (x86)\Teco\Mosaic 2026.1\Application'
```

4. Allow the folder with your projects. Without this, nothing runs during compilation and a build of a project with Takt ends with an error:

```powershell
& 'C:\Tools\TaktAutomation\TaktAutomation.exe' allow-root C:\Projects
```

:::caution[An allowed folder runs other people's commands]
Every project in an allowed folder can, during compilation, run a program named in its `takt.automation.json`. Allow only the folder where you keep your own projects, never a folder with downloaded files or a whole drive.
:::

**Check:** the `doctor` command checks the Bridge installation, the settings and the running Mosaic. Without problems it ends with code 0:

```powershell
& 'C:\Tools\TaktAutomation\TaktAutomation.exe' doctor --mosaic 'C:\Program Files (x86)\Teco\Mosaic 2026.1\Application'
```

Bridge knows the fingerprint of the verified version of `Mosaic.exe`. The installer refuses any other version; what to do about it is described in [installing Bridge](/takt-automation/#installing-bridge).

The VS Code extension finds this installation by itself; its **Tools** view shows both programs with their paths.

## 5. Web Designer and Home Assistant

Install these tools when their turn comes: Web Designer in the guide [Your own web on the PLC](/web-na-plc/), the integration in the guide [Devices in Home Assistant](/home-assistant-v-praxi/).

## Updating

Every tool has its own version and is updated separately. The `README.md` in the package also describes how to remove it.

| Tool | Procedure |
| --- | --- |
| The compiler | Unpack the new version into a new folder and change the path in `PATH`, in `taktWorkbench.takt.compilerPath` (if you use it) and in `takt.automation.json`. Incompatible changes are in `CHANGELOG.md`. |
| The VS Code extension | Install the new `.vsix` file in the same way as the first time and reload the window. |
| TaktAutomation and TaktBridge | Close Mosaic, replace both files in the same folder and repeat `bridge install`. |
| Web Designer | Stop the server and replace the whole folder. Neither your projects nor the settings are in it. |
| The Home Assistant integration | Replace the whole folder and restart Home Assistant. |

If you update everything, start with the integration and TaktAutomation, then replace the compiler. Finally build the project again and upload the program, the web and the catalog together.

## Where to go next

Continue with the [first project](/prvni-projekt/). If a step did not work, see [troubleshooting](/reseni-problemu/).
