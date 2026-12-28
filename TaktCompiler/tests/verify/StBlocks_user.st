(* D-070: function blocks and a function declared in the ST sources of the project, called from Takt. *)
FUNCTION_BLOCK Latch
  VAR_INPUT
    trg : BOOL;
  END_VAR
  VAR_OUTPUT
    q : BOOL;
  END_VAR
  VAR
    cnt : DINT := 0;
  END_VAR
  IF trg THEN
    q := TRUE;
    cnt := cnt + 1;
  END_IF;
END_FUNCTION_BLOCK

FUNCTION_BLOCK Accum
  VAR_INPUT
    run_ : BOOL;
    stepBy : DINT := 1;
    top : DINT := 10;
  END_VAR
  VAR_OUTPUT
    total : DINT;
    hit : BOOL;
  END_VAR
  VAR
    lt : Latch;
  END_VAR
  IF run_ THEN
    total := total + stepBy;
    IF total > top THEN total := top; END_IF;
  END_IF;
  lt(trg := total >= top);
  hit := lt.q;
END_FUNCTION_BLOCK

FUNCTION Scale : DINT
  VAR_INPUT
    x : DINT;
    k : DINT;
  END_VAR
  Scale := x * k + 1;
END_FUNCTION
