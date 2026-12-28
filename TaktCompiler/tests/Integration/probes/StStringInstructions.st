(* Mosaic string instructions from plain ST, the counterpart of the faults found in the Takt string tests
   (docs/developers/platform.md in the repository root). Not part of any test suite.
   gOp selects the one statement which runs; 0 clears the results. WARNING: ops 1-4 and 6 stop the F2 simulator
   for operands of about 252-254 bytes of repeated digits (operands of only 'A' or 'x' did not stop it in a
   smaller example), ops 31 and 32 for gL = -1. Use only a local simulator.
   Project: one ST source with StdLib and
     CONFIGURATION StProbe  RESOURCE CPM  TASK FreeWheeling(Number := 0);
     PROGRAM Main WITH FreeWheeling : prgMain ();  END_RESOURCE  END_CONFIGURATION
   The ST compiler rejects a CONCAT nested in a CONCAT. *)
TYPE
  TBox1 : STRUCT
    v : STRING[1];
    guard : STRING[20];
  END_STRUCT;
  TBox3 : STRUCT
    v : STRING[3];
    guard : STRING[20];
  END_STRUCT;
END_TYPE

VAR_GLOBAL
  gS : STRING[255];
  gT : STRING[255];
  gP : INT;
  gL : INT;
  gI : INT;
  gOp : INT;
  gCycles : DINT;
  big : STRING[255];
  small : STRING[8];
  one : TBox1;
  three : TBox3;
END_VAR

PROGRAM prgMain
  CASE gOp OF
    0:  one.guard := 'GGGGGGGGGG';
        three.guard := 'GGGGGGGGGG';
        one.v := '';
        three.v := '';
        big := '';
        small := '';
    (* long results *)
    1:  big := gS;
        big := INSERT(big, big, 1);
    2:  big := gS;
        big := REPLACE(big, big, 0, 1);
    3:  big := INSERT(gS, gS, 1);
    4:  big := REPLACE(gS, gS, 2, 1);
    5:  big := CONCAT(gS, gS);
    6:  small := INSERT(gS, gS, 1);
    (* destinations shorter than the result *)
    11: one.v := RIGHT(gS, gL);
    12: one.v := DELETE(gS, gL, gP);
    13: one.v := MID(gS, gL, gP);
    14: one.v := LEFT(gS, gL);
    15: one.v := INSERT(gS, gT, gP);
    16: one.v := REPLACE(gS, gT, gL, gP);
    21: three.v := RIGHT(gS, gL);
    22: three.v := DELETE(gS, gL, gP);
    23: three.v := MID(gS, gL, gP);
    24: three.v := LEFT(gS, gL);
    25: three.v := INSERT(gS, gT, gP);
    26: three.v := REPLACE(gS, gT, gL, gP);
    (* length -1 and other edges into a long destination *)
    31: big := DELETE(gS, gL, gP);
    32: big := REPLACE(gS, gT, gL, gP);
    (* a conversion behind other text *)
    41: big := CONCAT(gS, ':', INT_TO_STRING(gI));
    42: big := gS + ':' + INT_TO_STRING(gI);
    43: big := INT_TO_STRING(gI) + '/' + INT_TO_STRING(gI);
    44: big := CONCAT(gS, INT_TO_STRING(gI));
  END_CASE;
  gCycles := gCycles + 1;
END_PROGRAM
