(* Existing ST code of the Mosaic project using the exported Takt type LightFB (stage E test). *)
VAR_GLOBAL
  gBtn    : BOOL;
  gRelay  : BOOL;
  gRelay2 : BOOL;
  gCount  : DINT;
END_VAR

PROGRAM prgUser
  VAR
    fb1 : LightFB;
    fb2 : LightFB;
  END_VAR
  fb1(button := gBtn);
  gRelay := fb1.relay;
  gCount := fb1.count;
  fb2(button := NOT gBtn);
  gRelay2 := fb2.relay;
END_PROGRAM
