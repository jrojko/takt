TYPE Meter :
    STRUCT
        sample : DINT := 7;
        values : ARRAY[0..1] OF DINT := [3, 4];
    END_STRUCT;
END_TYPE

PROGRAM RefMain
VAR
    instrument : Meter := (sample := 42, values := [8, 9]);
    observed : DINT;
END_VAR
    observed := instrument.sample * 100 + instrument.values[0] * 10 + instrument.values[1];
END_PROGRAM
