(* ST side of the Arrays example (D-054, experiment X15): IEC arrays with a lower bound other than 0 and with several
   dimensions, in globals and in a STRUCT. Takt imports them with their bounds and dimensions. *)
TYPE
  T_REC : STRUCT
    v : ARRAY[1..3] OF REAL;
    g : ARRAY[0..1, 0..1] OF BOOL;
  END_STRUCT;
END_TYPE

VAR_GLOBAL
  iecShift : ARRAY[1..5] OF INT;
  iecNeg   : ARRAY[-2..2] OF DINT;
  iecM     : ARRAY[0..2, 0..3] OF INT;
  iecM1    : ARRAY[1..3, 1..4] OF INT;
  iecRec   : T_REC;
END_VAR
