(* D-072: the standard math functions of ST as the reference for the Takt functions sin, cos, tan, asin, acos, atan, sqrt, exp, ln, log, abs, pow
   (the same xPRO instructions) and for the shading-angle formula of a real project (bridge.st), written the ST way. *)
FUNCTION_BLOCK MathSt
  VAR_INPUT
    x : REAL;
    d : LREAL;
    sunVer : REAL;
    y : REAL;
    e : LREAL;
    i : DINT;
  END_VAR
  VAR_OUTPUT
    rSin : REAL;
    rCos : REAL;
    rTan : REAL;
    rAsin : REAL;
    rAcos : REAL;
    rAtan : REAL;
    rSqrt : REAL;
    dSin : LREAL;
    dCos : LREAL;
    dTan : LREAL;
    dAsin : LREAL;
    dAcos : LREAL;
    dAtan : LREAL;
    dSqrt : LREAL;
    shade : REAL;
    rExp : REAL; rLn : REAL; rLog : REAL; rAbs : REAL; rPow : REAL;
    dExp : LREAL; dLn : LREAL; dLog : LREAL; dAbs : LREAL; dPow : LREAL;
    absI : DINT;
  END_VAR
  VAR
    a : REAL;
  END_VAR
  rSin := SIN(x); rCos := COS(x); rTan := TAN(x); rAsin := ASIN(x); rAcos := ACOS(x); rAtan := ATAN(x); rSqrt := SQRT(x);
  dSin := SIN(d); dCos := COS(d); dTan := TAN(d); dAsin := ASIN(d); dAcos := ACOS(d); dAtan := ATAN(d); dSqrt := SQRT(d);

  rExp := EXP(x); rLn := LN(x); rLog := LOG(x); rAbs := ABS(x); rPow := EXPT(x, y);
  dExp := EXP(d); dLn := LN(d); dLog := LOG(d); dAbs := ABS(d); dPow := EXPT(d, e);
  absI := ABS(i);

  (* DEG and RAD of the project are OSCAT functions with MODR; inside 0..360 they are the plain factors *)
  a := ATAN(80.0 / 90.0) * 57.29577951308232;
  IF (sunVer > 0.0) AND (sunVer < a) THEN
    a := sunVer + ACOS(COS(0.0174532925199433 * sunVer) * 80.0 / 90.0) * 57.29577951308232;
    shade := LIMIT(0.0, a / 90.0, 1.0);
  ELSE
    shade := 1.0;
  END_IF;
END_FUNCTION_BLOCK
