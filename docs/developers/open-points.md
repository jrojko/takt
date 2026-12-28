# Open points

The only list of unfinished work. Another document can refer to a point but does not keep a list of its own. A resolved point is deleted and its result goes where it belongs.

**Priority:** P1 can cause wrong control or blocks a release, P2 limits common use, P3 is an improvement. **Not verified** means that there is no evidence either for correctness or for a bug.

## Publishing obstacles

| Point | P | Impact | State | Closed when |
| --- | --- | --- | --- | --- |
| Mosaic interface in Bridge | P1 | The built plugin uses the interfaces of Mosaic. The repository does not contain their declarations; the build makes them from the type library of the installed Mosaic ([`mosaic_api.h`](../../TaktBridge/src/mosaic_api.h)). | The right to distribute the built plugin has not been assessed. The owner publishes the sources first and asks Teco afterwards. | Teco answers, or the owner decides about the package with the plugin. |
| Weather forecast | P2 | The web runtime reads Open-Meteo; free access is only for non-commercial use. | The handbook and the package point it out. | The owner confirms that the notice is enough. |
| Installation on a clean computer | P1 | A new user can run into a hidden prerequisite. | The installation and removal of Bridge and the way from editing a source to a run in a simulator were not done on a clean computer. | The procedure passes on a computer without a previous installation with the released versions. |
| Numbers of the release | P2 | A compiler built from the sources reports 1.0.0, which is more than the released package. | The [rules](distribution.md#versioning) are proposed, the proposed number is 0.4.0. | The owner confirms the rules and the number and decides about the version of a development build. |
| Publisher account | P1 | The extension cannot be published without the account, and somebody else can take the name first. For VS Code a change of the publisher means a different extension. | The files state the publisher `takt-lang` ([D-123](../../TaktCompiler/docs/design-decisions.md#d-123-licence-and-publisher)), the account is not registered. | The owner registers it in the VS Code Marketplace. |

## Known bugs

| Point | P | Expected and actual behaviour | Closed when | Test |
| --- | --- | --- | --- | --- |
| `int.MinValue / -1` and `% -1` on F2 | P1 | The program should go on, the simulator process ends (`0xC0000095`), in pure ST too. A real Foxtrot 2 was not tried. | Teco fixes it, or a check in Takt is decided ([D-097](../../TaktCompiler/docs/design-decisions.md#d-097-the-target-decides-division-by-zero-at-run-time)). | – |
| Loss of unchanged `retain` values | P1 | See [Retain](#retain). | | |
| Test error without output | P3 | When a Python test crashes, `Run-E2E.ps1` does not save its output, so the log lacks the cause. | The log contains the output on an error too. | – |

Bugs of Mosaic and the simulators that Takt works around are in the [overview of the platform](platform.md).

## Unverified behaviour with an impact on control

### Retain

P1. After a change of the retentive declarations, F2 also lost the values of variables that did not change. The rule of the language is that values are kept over a warm restart; nothing is specified for a changed program.

- It is not known whether pure ST behaves the same, that is whether it is a property of the platform or of the Takt output (`#rem` for each global).
- A power failure, K and any real PLC are not verified. A simulator process ended in RUN lost the values.
- An initial value (TK9001) waits for a decision when to set it, because `P 58` runs after a warm restart too.

It is closed by a comparison with ST on the same changes, a run on a real PLC including switching the power off, and a decision about the initial value. Procedure: [retention](../../TaktCompiler/tests/Integration/retention/README.md).

### System stack

P1. The compiler watches the call depth, not the sum of the frames along a path. On K and L, 24 frames of 200 B ended with the error `E-93-80`, which stops the PLC. It is closed by measuring the capacity, computing the sum at compile time and a warning or an error. The use inside library blocks remains unknown.

### Others

| Point | P | What is missing |
| --- | --- | --- |
| Online change of the program | P1 | What happens to hidden state (`once`, timers, `Cycle`), to default values of blocks and to bindings when `P 58` does not run. Until it is verified, use an upload with a restart. |
| Dependence on `P 58` | P2 | The manual TXV 001 09 (chapter 10.1) lists `P 58` as a system process that is not to be used, and Takt does its whole initialization there. The ST compiler of Mosaic 2026.1 puts the initialization of its programs into the same process (output for the CP-2000 and the CP-1000), so a change would probably affect ST too, but nothing guarantees it for Takt. It is closed by an answer from Teco: Takt may use the process, or which place replaces it after both a cold and a warm restart. |
| A real Foxtrot 2 and CP-1000 | P1 | There is no measurement on a PLC for F2. Taking over the CP-1001 results for the CP-1000 is an assumption. |
| Overflow of `%SL52` | P2 | The arithmetic was tried with an adjusted state, a real overflow after 49.7 days was not. |
| Calling Takt from an interrupt | P2 | `P 41` to `P 48` can interrupt a static parameter block that is being written. |
| JSON and string rules D-112, compile-time constructs D-114 | P2 | Verified in tests, D-112 partly on F2. Not on K or a PLC. |
| Retentive and temporary instances in ST | P2 | An exported type as `VAR_TEMP` or `RETAIN`. |

## Export, web and Home Assistant

<a id="export-web-a-home-assistant"></a>

| Point | P | Kind | State and closing condition |
| --- | --- | --- | --- |
| PLC clock moved back | P2 | risk | After a restart the change mark can repeat an earlier value and a client can miss a change. The switch from daylight saving time is not verified either. A test with a moved clock closes it. |
| Direct write and program upload | P2 | accepted risk | There is a short gap between the identity check and the write ([D-107](../../TaktCompiler/docs/design-decisions.md#d-107-common-commands-from-the-web-by-a-direct-write)). The program and the web are therefore uploaded together. |
| Write to an output in the Y area | P2 | not verified | A bit in Y is verified, an output of a fitted module is not. |
| Upload from the Mosaic window | P2 | limit | It does not pass the gate in TaktAutomation. Only the revision check in the clients protects it. |
| K: upload of another build | P2 | not verified | `ExportFull` and `ExportCommands` passed in the built-in simulators of K and L, the upload of another build was not tried there. |
| `ExportSplit` on K and L | P3 | to be decided | 28 of 29 checks passed. The mark with period 0 counts cycles and was 106 and 107 behind the clock in milliseconds; the test allows 100, a value from F2. The marks with a period agree. Whether the limit has a meaning on other series closes it. |
| The same run identifier | P3 | accepted risk | It comes from the clock; two starts at the same time give the same one. |
| A mailbox for each web window | P3 | proposal | Today two windows compete for shared mailboxes and the second one waits. |
| Packed web on the CP-1000 | P3 | not verified | It was tried on the CP-1001. |
| More economical segments | P3 | proposal | A checksum instead of a periodic mark, packing bits across instances and `full` without internal members. The last one changes [D-091](../../TaktCompiler/docs/design-decisions.md#d-091-the-full-strategy-an-instance-as-a-block-in-a-segment) and the owner decides about it. |
| Needless decoding | P3 | proposal | The integration also decodes a segment that did not change. |

## Language and compiler

| Point | P | Kind | Description |
| --- | --- | --- | --- |
| Debugging in the source | P2 | unfinished | The output has no `#srcline`, you step in xPRO. Mapping Mosaic errors to Takt lines is missing too. |
| Continuous analysis in the editor | P2 | unfinished | There is no language server. Diagnostics come from the `takt` command, some of them only after a save. |
| TK9001 forms | P2 | unfinished | A method shared by interfaces, an array of instances with `ref T[]`, two run-time indexes in a path, a local array in `[IecExport]`. List and reasons: [semantics](semantics.md#limits-of-the-current-compiler). |
| `on` handlers inside a `type`, events from `[IecExport]` types | P3 | deferred | Today only in a program. |
| A structure as a function result, a local array of structures | P3 | deferred | TK2008. |
| An exported type in several ST tasks | P2 | limit | The parameter blocks are shared; the compiler does not recognize use in several tasks. |
| Handling of `int.MinValue / -1` | P2 | to be decided | A check would make every division by an unknown value more expensive. |
| `atan2`, `floor` and more mathematics | P3 | proposal | |
| `static foreach`, `defer`, `post`, filtering of events, a state for each element of an aggregation | P3 | deferred | L51, L54, E07, E08, A12, A16, A19 in the [catalog](../../TaktCompiler/docs/language-constructs/README.md). |
| Optimizations | P3 | unfinished | O02, O05 to O09 and O11 to O13 cover only a part of the design, there are no mode presets. |
| JSON inputs over 255 B, UTF-8 | P3 | proposal | |

Rejected constructs (S11 to S14, X12) are in the catalog with reasons. They are reopened only with a new argument.

## Tools

| Point | P | Kind | Description |
| --- | --- | --- | --- |
| More CPU types for `plc deploy` | P2 | unfinished | Only the CP-1001 is allowed. Another type requires verifying its IDENT response and adding it to `PlcConstants.QualifiedIdents`. |
| L simulator | P2 | unfinished | TaktAutomation controls only the K simulator: `simulator connect` refuses the answer `Sim   L` (`SimulatorConstants.Ident`). A project for the CP-1001 runs in the L simulator only from the Mosaic window. |
| HALT and RUN of a PLC with Mosaic connected | P3 | proposal | The PLC refuses them while Mosaic holds the programming connection. Bridge could send them through Mosaic as in the simulator. |
| State of communication with a PLC | P3 | proposal | Bridge reports it only for a simulator, so **Upload to PLC…** finds out that it is off only after the build and the confirmation. |
| A project with online changes in the simulator | P3 | to be decided | Whether to support a restart without a question. In a trial Mosaic turned the question on again by itself. |
| Extent of the check of an upload from the window | P3 | not verified | English, the command Compile, the initial state RUN. |
| Completeness of `.prg` | P3 | accepted limit | Freshness and the hash are checked, not the internal format. |
| Continuous watching of values and a VS Code debugging interface | P3 | deferred | |

## Tests

| Point | P | Description |
| --- | --- | --- |
| The state `Verified` in the catalog | P2 | For most constructs nobody compared the described rules with the checks of the run-time tests. The conditions are in [development](development.md#when-something-is-verified). |
| Gaps of TaktFuzz | P2 | The generator does not create timers, exports, optimizations except the allowed passes, `retain` or integrations. |
| Code and data on K and L | P2 | The largest sizes are not measured, TaktFuzz knows only F2. |
| Event parameters `double`, `date`, `dt`, `tod` | P3 | `test_events.py` does not try them. |
| Size and cycle on the CP-1000 | P3 | The savings D-108 to D-111 are measured on F2 and the CP-1001. |
| xUnit integration | P3 | A test without Mosaic is skipped; the list of skipped tests has to be read. |

## Guides in the handbook

The English text of the handbook and of the documentation for developers was made by translation from Czech and was read by neither a native speaker nor a second expert. For the handbook the build checks the match of both languages only in code, structure and links, not in the meaning of sentences.

Steps that have not yet been done completely by the text of a guide:

- installation on a clean computer without development tools, installation of Bridge into Mosaic and of the extensions into VS Code,
- a build in the Mosaic window and the built-in K and L simulator with the example `web-and-ha`,
- deployment of the program, the web and the catalog to a real PLC,
- adding the integration in the Home Assistant window; with the example only its client ran against the F2 simulator,
- dragging a device from the catalog in the Web Designer and **Upload the web to the PLC**.
