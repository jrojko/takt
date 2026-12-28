(* ST program of the Mosaic project using the exported Takt type of the probe. *)
VAR_GLOBAL
  gPulse : BOOL;
  gCount : DINT;
END_VAR

PROGRAM prgUser
  VAR
    fbCounter : PulseCounter;
  END_VAR
  fbCounter(pulse := gPulse);
  gCount := fbCounter.count;
END_PROGRAM
