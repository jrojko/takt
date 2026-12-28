PROGRAM RefMain
VAR
    a : REAL := 16777216.0;
    b : REAL := 1.0;
    sum : REAL;
    runtime : BOOL;
    tiny : REAL := 1.0E-20;
END_VAR
    sum := a + b;
    runtime := sum = a;
END_PROGRAM
