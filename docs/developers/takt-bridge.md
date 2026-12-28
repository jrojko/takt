# TaktBridge: internals

The structure of the plugin, the protocol and the rules by which it touches Mosaic. The [handbook](../../docs-web/src/content/docs/nastroje/takt-automation.md) describes the use.

A thin native plugin for Mosaic 2026.1(3) (x86, C++/MSVC, static CRT `/MT`, dependent only on Win32/COM). It handles build hooks, IPC for the project and the build, the check of allowed folders for hooks and reloading of editors. It also controls the built-in K simulator, including projects with online changes on.

[Architecture](architecture.md#decisions-of-the-tools-around-mosaic) describes the reasons and the division of responsibility, [open points](open-points.md#tools) the parts that are not verified.

| File | Contents |
| --- | --- |
| `src/TaktBridge.cpp` | the plugin `IXproPlugin` + the sinks `IXproCompilerEvents`, `IXproProjectEvents`, the gate, conflict of instances, the pipe server, the dispatcher of mutations, BuildFacts, `afterBuild`, the log |
| `src/mosaic_api.h` | the Mosaic interfaces: `#import` makes the declarations at build time from the TYPELIB of the installed `Mosaic.exe`, the repository does not contain them. `PlcControl` and `PlcChannel` offer only the allowed methods of `IMosaicPlcControl` and `IXproCpm`; do not use these interfaces directly |
| `src/bridge_sim.inl` | simulator operations, verification of the target, the thread that watches dialogs, `simulator.connect` |
| `src/sim_logic.h` | pure logic without Mosaic (`.PLC`, the closed list of dialogs and their order, finding menu items from the DFM) |
| `src/sim_win32.h` | owners of UDP 61682, reading dialog windows, the menu tree |
| `src/sim_resources.h` | dialog texts from the string resources of `Mosaic.exe` (Bridge from the running process, tests from the file) |
| `tests/sim_logic_tests.cpp`, `tests/data/` | native unit tests of `sim_logic.h` (the menu against the real DFM and a listing of the menu) |
| `src/minijson.h` | our own header-only JSON (reading `TaktBridge.json`, host results and JSON-RPC requests, writing responses and requests) |
| `src/TaktBridge.idl`, `.rc`, `.def` | the embedded TYPELIB (first coclass = CLSID `{23E28C48-5CD7-4115-B3A4-BA8DC0996E10}`), version resource, exports |
| `build.cmd` | native tests and the build of both variants (`MB_MOSAIC_EXE` = `Mosaic.exe` for the interfaces and the menu test, by default the installed Mosaic 2026.1; it is not started). `build.cmd tests` runs only the native tests, without Mosaic |

## Build

You need: Visual Studio 18 (2026) Community with C++ x86, the Windows SDK (`midl`, `rc`, `cl`) and Mosaic 2026.1(3). CMake is not needed. The build accepts only a `Mosaic.exe` whose SHA-256 is in `kBuiltinMosaicSha256`. The generated `Mosaic.tlh` stays in `out\obj`; do not commit or distribute it.

```powershell
cmd /c C:\Takt\TaktBridge\build.cmd
```

Output:

| File | Purpose |
| --- | --- |
| `out\Release\TaktBridge.dll` | production build |
| `out\EmptyHashList\TaktBridge.dll` | test variant with an empty built-in list of hashes (criterion 1.8, `Comments` in the version resource) |

## Installation

It is installed only with the command `TaktAutomation bridge install` (see [`TaktAutomation/README.md`](takt-automation.md)).
The installer copies the DLL to `<Mosaic>\Application` and writes `TaktBridge.json` next to it. **The registry is not used**: Mosaic
loads every `*.dll` in the application directory, takes the CLSID from the first coclass of the embedded TYPELIB and calls `DllGetClassObject`.

```json
{ "schemaVersion": 1, "hostPath": "C:\\…\\TaktAutomation.exe", "acceptedMosaicSha256": [], "gateHardTimeoutMs": 300000 }
```

## Behaviour: hooks and the gate before a build

- **Activation** (`InstallPlugin`): pinning the module (`GetModuleHandleEx` PIN), the SHA-256 of `Mosaic.exe` against the built-in list
  and `acceptedMosaicSha256`, a check of elevation, `TaktBridge.json` with an existing absolute `hostPath`, QI of the interfaces, `AdviseInterface`
  for both event interfaces, the message-only window of the dispatcher. Any failure = the **inactive** state: nothing is subscribed or started,
  only the reason is written to the log and the plugin description gets the suffix “(inactive)”, in Czech „(neaktivní)“ ([language of messages](takt-automation.md#language-of-messages)).
- **Native Takt**: `GetFileExtension` registers `.takt` for `#usefile`. `CompileFile` returns Windows-1250 xPRO that the approved `taktFrontend` hook created for the same build and the same path. A standard build (from the second build in a Mosaic session) asks for unchanged sources through `CompileString`, to which Mosaic passes the path of the source instead of the text; it gets the same output as with `CompileFile` (another string is still an error). Mosaic links the kept `Sysgen/<STEM>$<number>.mas` of such a source, not the returned text, until the time of the source or of the `.mas` changes (measured in 2026.1). The xPRO of all sources belongs to the first one, so a change in another file would keep the old program. Bridge therefore compares the `.mas` files with the current xPRO in the gate and sets the time of the stale ones before the time of their source; Mosaic then compiles it through `CompileFile`. If no `.mas` has the current xPRO at linking, the build fails with the advice to run Build all. On an error it returns `S_OK` with empty buffers, an unsuccessful result and a message through `IXproCompileServices`. [Sample](../../examples/vscode/TaktToggle/README.md)
- **The gate `OnStartCompiling`**:
  1. a nested start → veto `nestedBuild`; input `bCanCompile == 0` → `hostVeto` without hooks; conflict of instances → `projectConflict`;
  2. no `takt.automation.json` next to `.mpr` or in the project directory → allow, the host is not started (`ran=false`);
  3. otherwise it writes `%TEMP%\TaktAutomation\<buildId>\beforeCompile-request.json`, starts
     `"<hostPath>" hook --request "<file>"` (`CREATE_SUSPENDED | CREATE_NO_WINDOW`, no inherited handles), assigns it to a new
     Job Object with `KILL_ON_JOB_CLOSE` and only then lets it run;
  4. the UI thread only waits in `WaitForMultipleObjects(process, cancel event)` with the deadline `gateHardTimeoutMs`, **without pumping messages**;
  5. exit 0 = allow, 1 = deny (both with a valid result that matches the exit code), otherwise `hostProtocolError`;
     deadline = `timeout`, failure of `CreateProcess` = `hostStartFailed`;
  6. always `TerminateJobObject` and closing the job (it ends processes that the tools left running);
  7. messages through `IXproCompiler.SendError` with the intro `[TaktAutomation]`, file, line and column (info → warning),
     `UpdateTextEditorFile(file, FALSE)` for each path from `reload`;
  8. every veto (except `hostVeto`) leaves at least one error in the panel (Bridge adds it by the reason);
  9. `*bCanCompile = FALSE` on a veto, the return value is always `S_OK`.
- **`OnEndCompiling`**: records facts to the log (link, state of `.prg` before and after, `writerFree`) and deletes `%TEMP%\TaktAutomation\<buildId>`.
- **Conflict of instances**: with a group open it holds `Local\TaktAutomation.Group.<sha256>`, where the hash is the SHA-256 (hex, lower case)
  of the UTF-8 canonical path of `.mpr` (`GetFullPathNameW` → `GetLongPathNameW` → upper case `LCMapStringEx(LOCALE_NAME_INVARIANT)`).
  If the mutex exists, `conflict = true` and every build in the instance is rejected until the group is closed and opened again.
- **Memory and strings**: strings for Mosaic come from `CoTaskMemAlloc`; strings from Mosaic are freed with `CoTaskMemFree` only when
  `DidAlloc == 1`, otherwise they are counted and logged. Conversions go through `CP_ACP`; a path that cannot be represented in `CP_ACP` is not passed
  (a message without a file, the reload is skipped with a message).
- **Log**: `%LOCALAPPDATA%\TaktAutomation\logs\bridge-<yyyymmdd>-<pid>.log`, the 20 newest are kept. The line of the gate:
  `gate buildId=… decision=… reason=… ran=… hostExit=… gateMs=… hostMs=… applyMs=… messages=… hostMessages=… reload=…`
  (`gateMs` = the whole time in `OnStartCompiling`, the source for criterion 1.7; `messages` = all messages sent to the panel including the one
  added by Bridge, `hostMessages` = messages from the host result). After `OnEndCompiling` comes the line `build done … link=… artifactAfter=…`.

- **Modal window** (`instance.status`, `operation.get`, since 0.6.1): besides `windowClass` and `caption`, `interaction` also carries `texts`,
  the texts of visible child windows in reading order (`{windowClass, text}`, 32 at most). They are read with `InternalGetWindowText`, without
  sending messages, so the text shows even for an unknown dialog (`#32770` MessageBox). A VCL `TLabel` has no window and is missing among the texts.
  The build progress window `TCompilerForm` “Compiling” is not an interaction (since 0.6.5).
  Since 0.6.2 a captioned window of the UI thread whose owner is disabled is modal too when the main window stays enabled (a MessageBox
  “Error” owned by the hidden `TMxPrjMngrForm` during `project.open`). Such a window also blocks the start of operations.

## Behaviour: communication and builds

- **Pipe**: `\\.\pipe\TaktAutomation.v1.<instanceId>`, 4 instances (the first with `FILE_FLAG_FIRST_PIPE_INSTANCE`),
  `PIPE_REJECT_REMOTE_CLIENTS`, overlapped I/O, one thread per instance. It is created with a temporary DACL (only the SID of the user,
  `0x0012019F`); after all instances are created, the final DACL `0x0012019B` without `FILE_CREATE_PIPE_INSTANCE` is set, so nobody can create another
  instance of the pipe. A message = one compact JSON per line (`\n`, `\r` is tolerated), the limit is 1 MiB
  (larger → `-32600` and disconnection), a response is written with a timeout of 10 s.
- **Methods**: `hello`, `instance.status`, `operation.get`, `operation.cancel`, `build.get`, `build.list`; the mutations
  `project.open|select|close`, `build.start`, `app.quit`. Errors have `data = {name, reason}`. Notifications are ignored.
- **Queue of mutations**: at most one waiting and one active mutation (`Busy` otherwise). A mutation starts only on the UI thread
  through a dispatcher message, when: `uiDepth == 0`, no build or post-build is running, the last `OnSaveControler` is older than 2 s,
  `TMainForm` is enabled and the instance is not ending. Otherwise it tries every 200 ms (`WM_TIMER`); after 10 s it ends with
  `InteractionRequired` (modal state) or `Busy` and the log has `… not started within 10 s …, no Mosaic call`.
- **Modal state**: a disabled `TMainForm` of the UI thread. The dialog is reported as the class and title of a visible enabled window of
  the thread (except the main one) in this order: the active window of the thread with a caption bar (`WS_CAPTION`), another window with a caption bar
  by z-order, the active window, another window. The modeless popup `TNewUpdatesNotifyForm` (without a caption) thus does not win over a dialog
  (`GetGUIThreadInfo`, `EnumThreadWindows`, `InternalGetWindowText`, without sending messages to the UI thread). It is returned
  in both `instance.status` and `operation.get`.
- **Project**: `LoadGroupFile`, `GetNameIx`, `SetCurProject(ix, FALSE)` (never with communication), `CloseGroupFile(FALSE)`;
  a group that did not close (a question from Mosaic) = `InteractionRequired`.
- **Loading changes before a build** (`build.checkedReload`): if a file is missing or `UpdateTextEditorFile` fails,
  Bridge gives the path of the file and starts neither a standard nor a full build. When the group or the project changed
  against `expected`, it rejects the operation (`StaleProject`).
- **API build**: `UpdateTextEditorFile` for each file from `changedFiles`, then `IXproCompiler.Compile` (= GUI Compile,
  X-3). The gate runs inside `Compile` with the context `origin=api`; facts (callbacks, `compile.hresult/errors/warnings`,
  the state of `.prg` before and after, project epochs, `GetCompileMessages` once after the build, conversion `CP_ACP` → UTF-8, cut at 256 KiB).
  The last 32 BuildFacts are in memory (`build.get`, `build.list`). Bridge **does not classify, hash or parse** the configuration.
- **Full build** (since 0.6.7, `build.start` with `"mode": "full"`, capability `build.full`): instead of `Compile`, Bridge sends the
  main window the `WM_COMMAND` of the item “Build all” (`Program_BuildAll`). It computes its ID from the form `TMAINFORM` of
  the running Mosaic.exe (the index in the DFM + an offset) and verifies it against the whole real Program submenu, like the
  simulator items; when it does not match, it sends nothing and the operation ends with `Unsupported` and `reason = menuNotVerified`. A menu command does not return
  counts: the result is `GetProgramCompiledOK` (`FALSE` = `compile.hresult` S_FALSE and one error). After a build
  started from the menu (both Compile and Build all) the window “Compiling” stays open with the result and an OK button, and the command does not return until
  somebody presses it; in a full build Bridge therefore presses it itself as soon as the window hook sees the result (“No errors.”,
  “No errors but warnings.” or “With errors.”) and a single button with the text OK (Mosaic.exe texts 6311, 1202). The record has
  `mode = "full"`, otherwise the same facts, gate, `codeBytes` and phase after the build as a standard API build.
- **GUI build**: the same BuildFacts with `origin=gui`, `compile = null`; finalization from a timer (up to 50 attempts, 200 ms apart) until
  `.prg` has no writer.
- **`codeBytes`** (since 0.6.6, API and GUI builds): the size of the program code as shown by the window “Compiling” (`TCompilerForm`) in
  the summary “Done: No errors.” / “No errors but warnings.”; otherwise `null` (errors, an unfinished build, another language).
  During a build the field “Code” shows only a running sum; Mosaic writes the final value only with the result, a few ms before
  it clears the window (in an API build too, where the window hides at once). So from `OnStartCompiling` to `OnEndCompiling` Bridge holds
  an in-context WinEvent hook `EVENT_OBJECT_NAMECHANGE` on the UI thread and reads the window at each change of text. The labels are
  compared with the texts of Mosaic.exe (ids 6306, 6312, 6313; Czech and English); the value is the nearest label to the right of “Code:”.
- **The `afterBuild` phase**: after an allowed build with an existing configuration (of the group or the project) the host
  `hook --request afterBuild-request.json` starts (the request contains `facts`) outside the UI thread, in a Job Object; the result is stored in
  `postBuild` and the messages are written to the panel (`IXproMessages.AddMessage`). The host does the classification and the manifest (Mosaic.Client).
- **`app.quit`**: `PostMessage(WM_CLOSE)` to the main window; the client verifies the end of the process.
- **Ending**: `UninstallPlugin` sets `closing`, cancels a waiting gate/post-build, stops the pipe (waits 500 ms at most)
  and releases the COM interfaces.

Log lines: `op accepted|start|completed …`, `api build … Compile called|Compile hr=…`, `build finalized …`, `build done …`,
`rpc hello …`, `project (…) epoch=…`.

`E_PENDING` from `LoadGroupFile`, `SetCurProject` and `CloseGroupFile` (communication with the PLC is on) is `Busy` with
`data.reason = "communicationOn"`.

**IO configuration mode** (since 0.6.3): the Mosaic process is in the mode
IOConfigurator or SelectPlc and `SetCurProject` does not open a project of the other mode (`[ioconfig] iocfg` in `.PLC`): Mosaic shows
a MessageBox “Cannot open project”, waits for the user and closes the group. Only opening from the GUI switches the mode. On a qualified
`Mosaic.exe`, `project.open` and `project.select` therefore compare the `iocfg` of the project with the mode of the process before the COM call (reading
two bytes of the data section of the image) and on a mismatch end with `InteractionRequired` and `data.reason = "ioConfigMode"`; the group
stays unchanged. If `SetCurProject` fails otherwise, the error is `InternalError`, `data.reason = "openFailed"`, with the `HRESULT`
and the `iocfg` of the project. `instance.status.ioConfigMode` is `ioConfigurator`, `selectPlc` or `null` (unknown).

## Behaviour: simulator

Only on a qualified `Mosaic.exe` (a built-in hash) with a verified `IECMan.dll` next to it (SHA-256 in `bridge_sim.inl`);
otherwise `simulator.*` = `Unsupported`. The capability `simulator` and, since 0.5.0, `simulator.deployMethod`.

- **Verification of the target** before every mutation and again right before `SetRun`:
  - `.PLC` of the active project has `connection=3`, `mosaicplc=1`; it is checked first, before any call of
    `IMosaicPlcControl`;
  - only this process holds UDP 61682 (IPv4 and IPv6);
  - `GetConnectionStatus` returns `S_OK` and 0 or 1.
- **`IMosaicPlcControl`:** only `GetConnectionStatus`, `GetRun` and `SetRun` are called. The other slots are not declared as
  callable in the header. The regular state query (1×/s) runs only for a project whose `.PLC` is a simulator (log
  `status polling through IMosaicPlcControl started|stopped`).
- **`simulator.connect`:**
  1. checks `.PLC` (otherwise it sends nothing to Mosaic);
  2. verifies that communication is provably off (state 2, nobody on 61682, `IXproCpm::GetHowRealised` = −1);
  3. finds the menu items `File_SaveAll` and `Control_CommunicationOnOff` by verifying the whole submenu against the DFM `TMAINFORM`;
  4. appends an empty line to the end of `.PLC` and sends **Save all**. Mosaic rewrites the file from the settings in its memory.
     If the line does not disappear (it did not write the file), the switch is not sent and Bridge removes the line again;
  5. the rewritten `.PLC` must be a simulator and the section `[plcselection]` may differ only in `openchannel`;
  6. sends the switch **once** and waits 15 s at most (time with a dialog open does not count) until the verification of the target holds and
     `GetHowRealised` = 3. It does not confirm a dialog, it only reports it.

  It does not turn communication off. If it is already on and verified, it succeeds without an action.
- **Dialogs:** it confirms only D1 to D5 from a closed list (class, title, buttons in visual order, check boxes).
  The texts are not written in Bridge: it reads them by ID from the `RT_STRING` tables of the running `Mosaic.exe`, for Czech and English
  (since 0.4.1). The whole dialog must match one language, otherwise it is unknown. Log: `simulator: dialog texts …` after the start and
  `lang=cs|en` in the lines `dialog appeared` and `confirm`. Other languages of Mosaic are not supported.
  It clicks only during its own operation, in the expected order, after 400 ms at the earliest, once per window and with the check boxes
  not ticked. After any unexpected window, a dialog closed by someone else or a mismatch it confirms nothing more in the operation.
  It reports `interaction` only after 1 s of the same captioned window.
- **Online change** (since 0.5.0): `simulator.deploy` has a required `method` (`standard`/`online`) and for
  `online` a required `ifOnlineUnavailable` (`fail`/`standard`). For a project with `onlinechngs=1`:
  - **D3** “Online changes” (`TFormOnlineStatus1`) is recognized only in the state “Program change WON'T be completed online!” and
    only after it settles (400 ms without a change; an empty title or a disabled “Send” mean waiting; another state is declared
    unrecognized after 2 s). Only “Send” is clicked, or “Cancel” (`online` + `fail`). **“Force online change” is
    never clicked** and no parameter leads to it.
  - **D4** is the system MessageBox “PLC will be in HALT mode during code sending! Continue?”. Control
    ID 6 is clicked, only after our own “Send” in RUN. It opens **above D3**, which stays under it (`sim::HandsOverToD4`).
  - It reads the texts of D3 and D4 from the `RT_STRING` of the loaded `IECMan.dll` (cs, en). It reads the lines of the message list without clicking
    (`onlineChange.messages`, `reasons`).
  - The result is evaluated from the recorded facts (`sim::EvaluateRun`): `OnlineChangeUnavailable` (1011),
    `communicationLost`, `performed`.
- **A program of another name in the PLC** (since 0.6.4): if the project has
  `checkprgname=1` and a program of another name runs in the PLC (`#program` in `.mak`), Mosaic shows after D1 the dialog **D5**
  `TMxPlcCheckProgNames` “Program names verification” (in Czech „Kontrola jmen programů“, text 16600) with the statement
  “Name of the PLC program differes from the sended one.” (16601; 16602 for the name of the action), the check box 14604 and
  the buttons “&Yes”, “&No”. Both names are `TLabel` (not windows), Bridge does not read them. D5 is optional: it is accepted only right
  after our own D1 (`sim::AcceptNameCheck`), otherwise it is a dialog out of order as before. Bridge clicks **“&No”** unless
  `simulator.deploy` has `ifProgramNameDiffers: "replace"`; then nothing is sent, `SetRun` returns `S_OK` and the state of the PLC is
  the same as before the operation. The result is `ProgramNameMismatch` (1012, `reasons`: `programNameMismatch`/`actionNameMismatch`,
  `performed: none`, `programState: old`). With `replace` it clicks “&Yes” and the sequence goes on (D3/D4 by `onlinechngs`,
  D2). The check box “Do not display this message.” must not be ticked. Capability `simulator.programNameCheck`;
  `operation.simulator.nameCheck` = `{reason, answer: "no"|"yes"|null}`.
- **No deadline for `SetRun`**, a running operation cannot be cancelled and nothing is repeated.
- **`lastDeploy`** is written after D1 is confirmed and `SetRun` returns successfully, if there was no deviation during the operation (since
  0.4.3; the only exception is a restart question closed by a person in its own place). After a deviation, for example after the dialog
  “Online changes”, it is `programState: "unknown"`, `sent: null`, the result is not `ok` and the previous record is dropped too
  (`sim::SentAsVerified`). It is also dropped when communication is off (both the state and the event `IMosaicCommStateEvent`), at
  `connect` and after a change of `projectEpoch`.

Simulator log lines: `sim op=… phase=…`, `dialog appeared|closed|confirm`, `SetRun(TRUE|FALSE) called|returned`,
`simulator check (…)`, `IMosaicPlcControl::GetConnectionStatus`, `connect: …`.

