# Lighting control of a house

Learning sources for the topic `/rizeni-osvetleni-domu/`. This is not a finished project of a particular electrical installation.

## Files and build

- `HouseLighting.takt` + `HouseLighting.taktproj`: a complete application for F2 with simulated inputs and outputs `pins` (a global struct, default values false).
- `HouseLighting.st` + `FakeIO.st`: the corresponding ST application. In the Mosaic project, put the global symbols `FakeIO.st` first and `HouseLighting.st` after them. MosaicL compiles all POUs from one file. When importing into the editor by hand, the POUs can be created one by one. Add the standard library with the block `TON` and bind the instance of the program `House` to the cyclic task number 0. If the project already has the same global symbols, use the existing declarations.
- `TimedSequence.takt` + `TimedSequence.st`: a smaller separate demonstration of a sequence in time, its restart and its cancellation. In ST, create an instance `fbTimedSequence` and call it once in every cycle with the logical inputs `Button` and `Stop`. Watch the output `Light`. In this example a new press restarts the whole interval, while in the house application a press during normal light turns the light off.
- `IO.csv`: names, types and directions of real aliases. To connect the IOConfigurator, remove the simulated struct `HousePins` and the global `pins` from the Takt source, replace `pins.` with `IO.` in the configuration of `program House` and set `ioConfig` in the project. Leave the rest of the source unchanged. Addresses and modules are deliberately not defined – they depend on the actual PLC.

Building the Takt sources in an environment with the current CLI:

```console
takt build HouseLighting.taktproj -o out
takt build TimedSequence.takt -o out/sequence
```

The script of the web handbook `npm run check:examples` builds both complete Takt sources thanks to the `source=` links in the chapter, including the sources shown by regions.

## Exact rules of the application

The inputs are debounced logical signals from the PLC image. The outputs are relay commands, not feedback from a real light. No mode is retained; a cold restart of Takt turns the house off. The first sample of a detector does not create an artificial edge, even if the button is already pressed. A long press without a previously observed rising edge is not carried out.

- Plain light: every new rising edge toggles it, holding and releasing do not.
- Main light of a room: it usually toggles on the rising edge; if the main light is off and some secondary light is active, turning on is postponed until a short release. A long press turns off the whole room once. If the room was completely dark, the rising edge turns the main light on and reaching the long press turns it off; this is a deliberate compromise in favor of an immediate reaction.
- Order in a room: secondary lights first, then the main control; the group off wins over a secondary edge in the same cycle. If a secondary light changes its state between the press and the release of the main button, the decision to postpone that was already made is not evaluated again.
- Timed light: a rising edge from the off state starts timed light. Holding the same press up to the threshold (default 1 s) switches to the permanent mode, if it is allowed. A press during normal or permanent light turns it off; a press during the warning or the following grace period switches to the permanent mode. With the warning turned off (`warningEnabled=false`), the light goes off right after the normal interval, without a grace period. For the example, `timeout > longPressTime > 0ms` and `gracePeriod > 0ms` should hold. `permanentOnLongPress=false` forbids only the switch by a long press, not the acknowledgement of the warning.
- Warning: 3 dark phases of 1 s, each followed by 2 s of light; then 30 s (or `gracePeriod`) of continuous light. The Takt `then` enters the next phase only at the next sample, so the lengths are nominal. The last lit phase continues smoothly into the grace period. `IsOn()` stays true even during the dark part of the warning.
- A press is processed before the time transitions. On the boundary of the normal and the warning phase, the meaning of the press by the mode so far wins (off); on the boundary of the end of the grace period, it can still be acknowledged.
- The staircase uses the common level `lower || upper`, not an OR of the individual edges. If one button is held, pressing the other does not create a new edge. Holding the sum continuously counts as one press.
- `AllOff` is a level-controlled central command. After the cyclic work, Takt turns off the whole house, including postponed presses and permanent modes; ST passes the blocking straight to the FBs. When `AllOff` is released, no earlier request comes back by itself. During continued blocking, the final values of the output image matter, not intermediate results inside P0.
- This program is the only owner of the outputs. It is not a safety function and it does not verify that anything has physically switched.

## Verification scenarios

Before every test, do a cold restart or reset the state explicitly. In scenario 02, set the held button before the first PLC sample. In the other scenarios, first let the PLC process a cycle with all inputs `false`. Measure times in the time base of the PLC and record the actual cycle length. Compare the final logical results of Takt and ST and read the actual samples on the time boundaries.

| ID | Action | Expected result |
| --- | --- | --- |
| 01 | Cold restart, all inputs 0 | All outputs 0, indicator 0 |
| 02 | Restart with a button already held | No artificial action; after a release and a new press, normal control |
| 03 | Press / hold / release of the floor lamp | One toggle on the rising edge, no other |
| 04 | A second press of the lamp | Off |
| 05 | Main light off, no secondary light on, short press | The main light turns on at once |
| 06 | Main light on, short press | The main light goes off at once, the secondary lights do not change |
| 07 | Main light off, lamp on, short press | The main light turns on only at the release |
| 08 | The same initial state, held ≥ 1 s | The main light does not light up even for one sample; all circuits of the room go off |
| 09 | Main and secondary lights on, long press | The main light goes off on the edge, the secondary ones after 1 s |
| 10 | The whole room dark, long press | The main light turns on on the edge and goes off after 1 s |
| 11 | A rising edge of a secondary light exactly in the sample of the long press of the main one | The final state of the whole room is off |
| 12 | Keep holding the long press, then release | No repeated group off and no postponed turning on |
| 13 | Turn off the living room with a long press while the kitchen is lit | The kitchen and the hall do not change |
| 14 | Short press in the hall from the off state | Lit at once; the warning after 60 s |
| 15 | No further action | Three dark intervals of about 1 s with 2 s of light between them; after the last lit phase 30 s of light; then off |
| 16 | Watch the indicator during the dark phase of the only active light | The indicator is lit |
| 17 | Press in the hall in a dark phase of the warning | Permanent light at once, no more blinking |
| 18 | Press during a lit phase of the warning | Permanent light |
| 19 | Press in the last 30 s | Permanent light even after the original deadline |
| 20 | Long press from the off state | Lit at once, permanent mode after 1 s, no warning |
| 21 | Press during the normal phase | Goes off at once; does not light up by itself later |
| 22 | Press in the permanent mode, even if held longer than 1 s | Turns off and stays off until a new press |
| 23 | Press on the staircase down / up | Controls the same instance, time 45 s |
| 24 | Overlap the presses of both staircase buttons | A single common edge; the next press only after both are released |
| 25 | `AllOff` in every phase, including the warning and the permanent mode | All outputs and the indicator 0 at the end of the cycle |
| 26 | `AllOff` during a postponed main press, then release | The main light does not turn on |
| 27 | `AllOff` together with a local rising edge or a long press | `AllOff` wins; after the blocking is released, nothing lights up without a new edge |
| 28 | After a central off during the warning, turn on again with the nearest possible new edge | A new full normal interval, nothing of the old warning |
| 29 | Start two timed circuits one after the other | Independent sequences and states |
| 30 | `warningEnabled=false`, short press | Goes off after timeout, without a warning and a grace period |
| 31 | `permanentOnLongPress=false`, long press | Stays timed, the warning and the delay as usual |
| 32 | Change the timeout of the hall, the long press time of the kitchen and the gracePeriod of the staircase only in the configuration | The new values apply, the other circuits do not change |
| 33 | Add a secondary light to `Room.others` | It is executed once per cycle and belongs to the group OFF and to the indicator, without editing the root method |
| 34 | Check `TimedSequence` separately: a new press in every phase | Restart of the full interval; `stop` has priority over a new press |
| 35 | Press on the boundary of the normal/warning phase and on the boundary of the end of Grace | The mode so far decides; see the rules above |

Add a test of the actual binding `IO.StairsLowerButton || IO.StairsUpperButton` to the port `in`; compare it with the simulated struct. Check also that the implicit state of all detectors and sequences is sampled exactly once per cycle and that the references of groups do not lead to double execution.
