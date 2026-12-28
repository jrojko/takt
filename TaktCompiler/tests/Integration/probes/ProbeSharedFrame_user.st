(* ST program of the Mosaic project using the exported Takt type of the probe. *)
VAR_GLOBAL
  gStart  : BOOL;
  gValue  : DINT;
  gResult : DINT;
  gOther  : DINT;
END_VAR

PROGRAM prgUser
  VAR
    fb : FrameUser;
  END_VAR
  fb(start := gStart, value := gValue);
  gResult := fb.result;
  gOther := fb.alternative;
END_PROGRAM
