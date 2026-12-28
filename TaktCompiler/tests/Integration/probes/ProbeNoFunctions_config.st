(* Task configuration of the Mosaic project: the library has no Takt program. *)
CONFIGURATION ProbeNoFunctionsDemo
  RESOURCE CPM
    TASK FreeWheeling(Number := 0);
    PROGRAM User WITH FreeWheeling : prgUser ();
  END_RESOURCE
END_CONFIGURATION
