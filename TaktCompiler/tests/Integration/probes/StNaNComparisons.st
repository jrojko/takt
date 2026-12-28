(* Comparisons of REAL and LREAL with NaN in plain ST, compiled by the Mosaic ST compiler without any Takt output.
   Not part of any test suite. Measured by st_nan_probe.py, built and run by Run-StNaNProbe.ps1 (local simulators only).
   The PC writes the operands gRA, gRB (REAL) and gLA, gLB (LREAL) as bit patterns; every cycle the program computes
     ..V[0..5]  the result of  a = b, a <> b, a < b, a > b, a <= b, a >= b  assigned to a variable
     ..V[6..7]  a = a, a <> a
     ..I[0..5]  the same six comparisons as the condition of IF
     ..N[0..5]  NOT (a op b)
   gMake = 1 lets the PLC produce NaN itself: 0/0 and infinity - infinity (gInfR, gInfL are written by the PC). *)
VAR_GLOBAL
  gRA : REAL;
  gRB : REAL;
  gLA : LREAL;
  gLB : LREAL;
  gRV : ARRAY[0..7] OF BOOL;
  gRI : ARRAY[0..5] OF BOOL;
  gRN : ARRAY[0..5] OF BOOL;
  gLV : ARRAY[0..7] OF BOOL;
  gLI : ARRAY[0..5] OF BOOL;
  gLN : ARRAY[0..5] OF BOOL;
  gMake : INT;
  gZeroR : REAL;
  gZeroL : LREAL;
  gInfR : REAL;
  gInfL : LREAL;
  gDivR : REAL;
  gDivL : LREAL;
  gSubR : REAL;
  gSubL : LREAL;
  gCycles : DINT;
END_VAR

PROGRAM prgMain
  (* REAL: result assigned to a variable *)
  gRV[0] := gRA = gRB;
  gRV[1] := gRA <> gRB;
  gRV[2] := gRA < gRB;
  gRV[3] := gRA > gRB;
  gRV[4] := gRA <= gRB;
  gRV[5] := gRA >= gRB;
  gRV[6] := gRA = gRA;
  gRV[7] := gRA <> gRA;
  (* REAL: condition of IF *)
  IF gRA = gRB THEN
    gRI[0] := TRUE;
  ELSE
    gRI[0] := FALSE;
  END_IF;
  IF gRA <> gRB THEN
    gRI[1] := TRUE;
  ELSE
    gRI[1] := FALSE;
  END_IF;
  IF gRA < gRB THEN
    gRI[2] := TRUE;
  ELSE
    gRI[2] := FALSE;
  END_IF;
  IF gRA > gRB THEN
    gRI[3] := TRUE;
  ELSE
    gRI[3] := FALSE;
  END_IF;
  IF gRA <= gRB THEN
    gRI[4] := TRUE;
  ELSE
    gRI[4] := FALSE;
  END_IF;
  IF gRA >= gRB THEN
    gRI[5] := TRUE;
  ELSE
    gRI[5] := FALSE;
  END_IF;
  (* REAL: negated *)
  gRN[0] := NOT (gRA = gRB);
  gRN[1] := NOT (gRA <> gRB);
  gRN[2] := NOT (gRA < gRB);
  gRN[3] := NOT (gRA > gRB);
  gRN[4] := NOT (gRA <= gRB);
  gRN[5] := NOT (gRA >= gRB);
  (* LREAL: result assigned to a variable *)
  gLV[0] := gLA = gLB;
  gLV[1] := gLA <> gLB;
  gLV[2] := gLA < gLB;
  gLV[3] := gLA > gLB;
  gLV[4] := gLA <= gLB;
  gLV[5] := gLA >= gLB;
  gLV[6] := gLA = gLA;
  gLV[7] := gLA <> gLA;
  (* LREAL: condition of IF *)
  IF gLA = gLB THEN
    gLI[0] := TRUE;
  ELSE
    gLI[0] := FALSE;
  END_IF;
  IF gLA <> gLB THEN
    gLI[1] := TRUE;
  ELSE
    gLI[1] := FALSE;
  END_IF;
  IF gLA < gLB THEN
    gLI[2] := TRUE;
  ELSE
    gLI[2] := FALSE;
  END_IF;
  IF gLA > gLB THEN
    gLI[3] := TRUE;
  ELSE
    gLI[3] := FALSE;
  END_IF;
  IF gLA <= gLB THEN
    gLI[4] := TRUE;
  ELSE
    gLI[4] := FALSE;
  END_IF;
  IF gLA >= gLB THEN
    gLI[5] := TRUE;
  ELSE
    gLI[5] := FALSE;
  END_IF;
  (* LREAL: negated *)
  gLN[0] := NOT (gLA = gLB);
  gLN[1] := NOT (gLA <> gLB);
  gLN[2] := NOT (gLA < gLB);
  gLN[3] := NOT (gLA > gLB);
  gLN[4] := NOT (gLA <= gLB);
  gLN[5] := NOT (gLA >= gLB);

  IF gMake = 1 THEN
    gDivR := gZeroR / gZeroR;
    gDivL := gZeroL / gZeroL;
    gSubR := gInfR - gInfR;
    gSubL := gInfL - gInfL;
  END_IF;

  gCycles := gCycles + 1;
END_PROGRAM
