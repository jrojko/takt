(* D-057: ST program of the Mosaic project using the exported Takt types as function blocks. *)
VAR_GLOBAL
  gPulse : BOOL;
  gEnable : BOOL;
  gCount : DINT;
  gLimit : BOOL;
  gBlink : BOOL;
  gBlinkCycles : DINT;
  gTicks : DINT;
END_VAR

PROGRAM prgUser
  VAR
    fbCounter : EdgeCounter;
    fbBlinker : Blinker;
  END_VAR
  gTicks := gTicks + 1;
  fbCounter(pulse := gPulse);
  gCount := fbCounter.count;
  gLimit := fbCounter.limitReached;
  fbBlinker(enable := gEnable);
  gBlink := fbBlinker.q;
  gBlinkCycles := fbBlinker.cycles;
END_PROGRAM
