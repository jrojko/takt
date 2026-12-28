(* X11: when does the Mosaic ST compiler generate <PROGRAM>__InstanceInit__ ? One PROGRAM per declaration variant. *)
TYPE
  TPlain : STRUCT a : DINT; END_STRUCT;
  TInit  : STRUCT a : DINT := 3; END_STRUCT;
END_TYPE

FUNCTION_BLOCK FbPlain
  VAR x : DINT; END_VAR
  x := x + 1;
END_FUNCTION_BLOCK

FUNCTION_BLOCK FbInit
  VAR x : DINT := 7; END_VAR
  x := x + 1;
END_FUNCTION_BLOCK

FUNCTION_BLOCK FbWithTof
  VAR t : TOF; END_VAR
  t(IN := TRUE, PT := T#1s);
END_FUNCTION_BLOCK

PROGRAM P01_Plain
  VAR v : DINT; END_VAR
  v := v + 1;
END_PROGRAM

PROGRAM P02_Init
  VAR v : DINT := 5; END_VAR
  v := v + 1;
END_PROGRAM

PROGRAM P03_Ton
  VAR t : TON; END_VAR
  t(IN := TRUE, PT := T#1s);
END_PROGRAM

PROGRAM P04_Tof
  VAR t : TOF; END_VAR
  t(IN := TRUE, PT := T#1s);
END_PROGRAM

PROGRAM P05_FbPlain
  VAR f : FbPlain; END_VAR
  f();
END_PROGRAM

PROGRAM P06_FbInit
  VAR f : FbInit; END_VAR
  f();
END_PROGRAM

PROGRAM P07_ArrayInit
  VAR a : ARRAY[0..2] OF DINT := [1, 2, 3]; END_VAR
  a[0] := a[1];
END_PROGRAM

PROGRAM P08_StructPlain
  VAR s : TPlain; END_VAR
  s.a := s.a + 1;
END_PROGRAM

PROGRAM P09_StructInit
  VAR s : TInit; END_VAR
  s.a := s.a + 1;
END_PROGRAM

PROGRAM P10_ExplicitZero
  VAR v : DINT := 0; b : BOOL := FALSE; END_VAR
  v := v + 1;
END_PROGRAM

PROGRAM P11_Constant
  VAR CONSTANT c : DINT := 5; END_VAR
  VAR v : DINT; END_VAR
  v := c;
END_PROGRAM

PROGRAM P12_Retain
  VAR RETAIN r : DINT := 5; END_VAR
  r := r + 1;
END_PROGRAM

PROGRAM P13_String
  VAR s : STRING; END_VAR
  s := 'a';
END_PROGRAM

PROGRAM P14_NestedTof
  VAR f : FbWithTof; END_VAR
  f();
END_PROGRAM

PROGRAM P15_Temp
  VAR_TEMP t : DINT := 1; END_VAR
  VAR v : DINT; END_VAR
  v := t;
END_PROGRAM

PROGRAM P16_ArrayOfTof
  VAR t : ARRAY[0..1] OF TOF; END_VAR
  t[0](IN := TRUE, PT := T#1s);
END_PROGRAM

FUNCTION_BLOCK FbPtr
  VAR p : PTR_TO DINT; END_VAR
  p := ADR(p);
END_FUNCTION_BLOCK

PROGRAM P17_Ptr
  VAR p : PTR_TO DINT; v : DINT; END_VAR
  p := ADR(v);
END_PROGRAM

PROGRAM P18_FbPtr
  VAR f : FbPtr; END_VAR
  f();
END_PROGRAM

PROGRAM P19_InputDefault
  VAR_INPUT i : DINT := 4; END_VAR
  VAR v : DINT; END_VAR
  v := i;
END_PROGRAM
