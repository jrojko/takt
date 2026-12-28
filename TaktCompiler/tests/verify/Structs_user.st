(* ST side of the Structs example (D-049): the data structures of the real project (fbZaluzie.st, fbParadox.st, shortened)
   and global variables of these types. Takt imports the STRUCT types and the VAR_GLOBAL variables from iecSources. *)
TYPE
  T_JAL : STRUCT
    (* commands from the web / HA - the PLC clears them after processing *)
    cmd    : USINT;
    sp     : USINT;
    (* state *)
    pos    : USINT;
    uhel   : USINT;
    nahoru : BOOL;
    dolu   : BOOL;
    rucne  : BOOL;
    blok   : BOOL;
    rezim  : USINT;
    t1, t2, t3, t4 : BOOL;
    s1, s2, s3, s4 : BOOL;
  END_STRUCT;

  T_EZS : STRUCT
    ok                : BOOL;
    zabezpeceno       : BOOL;
    poplach           : BOOL;
    pohyb             : BOOL;
    okno_004          : BOOL;
    okno_005          : BOOL;
    vlhkost           : REAL;
  END_STRUCT;
END_TYPE

VAR_GLOBAL
  zal_101 {PUBLIC} : T_JAL;
  zal_103 {PUBLIC} : T_JAL;
  ezs {PUBLIC} : T_EZS;
END_VAR
