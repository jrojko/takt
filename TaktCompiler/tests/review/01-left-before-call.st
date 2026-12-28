FUNCTION Change : DINT
VAR_IN_OUT
    state : DINT;
END_VAR
    state := 7;
    Change := 1;
END_FUNCTION

PROGRAM RefMain
VAR
    state : DINT := 3;
    savedLeft : DINT;
    rightValue : DINT;
    observed : DINT;
    done : BOOL;
END_VAR
    IF NOT done THEN
        savedLeft := state;
        rightValue := Change(state);
        observed := savedLeft + rightValue;
        done := TRUE;
    END_IF;
END_PROGRAM
