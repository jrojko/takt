(* Task configuration of the Mosaic project: it runs the ST program, Takt generates no cyclic process (D-057).
   In a real project, the assignment of the program belongs to the .mcf of the project. *)
CONFIGURATION Library
  RESOURCE CPM
    TASK FreeWheeling(Number := 0);
    PROGRAM User WITH FreeWheeling : prgUser ();
  END_RESOURCE
END_CONFIGURATION
