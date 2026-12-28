(* X5: existing IEC/ST code using the exported Takt type like any FB (two independent instances). *)
VAR_GLOBAL
  gBtn   : BOOL;
  gRelay : BOOL;
  gRelay2 : BOOL;
END_VAR

PROGRAM prgMain
  VAR
    fb1 : LightFB;
    fb2 : LightFB;
  END_VAR
  fb1(button := gBtn);
  gRelay := fb1.relay;
  fb2(button := NOT gBtn);
  gRelay2 := fb2.relay;
END_PROGRAM
