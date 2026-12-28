(* D-071: function blocks of the project's ST sources with VAR_IN_OUT of a structure,
   called from Takt with the address of the variable: rec: ref sumA. *)
TYPE
  T_SUM : STRUCT
    total : DINT;
    cnt   : DINT;
    last  : INT;
    ok    : BOOL;
  END_STRUCT;
END_TYPE

FUNCTION_BLOCK Adder
  VAR_INPUT
    add : DINT;
  END_VAR
  VAR_OUTPUT
    done : BOOL;
  END_VAR
  VAR_IN_OUT
    rec : T_SUM;
  END_VAR
  rec.total := rec.total + add;
  rec.cnt := rec.cnt + 1;
  rec.last := DINT_TO_INT(add);
  rec.ok := rec.total > 10;
  done := TRUE;
END_FUNCTION_BLOCK

(* two VAR_IN_OUT of the same structure, only read here *)
FUNCTION_BLOCK Tally
  VAR_OUTPUT
    grand : DINT;
  END_VAR
  VAR_IN_OUT
    first : T_SUM;
    second : T_SUM;
  END_VAR
  grand := first.total + second.total;
END_FUNCTION_BLOCK
