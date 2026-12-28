(* Editable IEC source. The simulator increments DemoCount every cycle. *)
VAR_GLOBAL
  DemoCount {PUBLIC} : UDINT;
END_VAR

PROGRAM prgSimulation
VAR
  cycles : UDINT;
  test, test2 : INT;
END_VAR
cycles := cycles + 1;
DemoCount := cycles;
END_PROGRAM
