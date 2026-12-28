(* D-057: task configuration of the Mosaic project - it runs the ST program, Takt generates no cyclic process. *)
CONFIGURATION LibraryDemo
  RESOURCE CPM
    TASK FreeWheeling(Number := 0);
    PROGRAM User WITH FreeWheeling : prgUser ();
  END_RESOURCE
END_CONFIGURATION
