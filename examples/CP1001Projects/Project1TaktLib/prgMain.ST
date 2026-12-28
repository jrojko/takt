(* The logic is in Takt (Project1TaktLib.takt); this program only assigns its input and output.
   Input_DI0 and Output_DO1 are aliases from the IOConfigurator. *)
PROGRAM prgMain
  VAR
    copier : InputCopy;
  END_VAR

  copier(input := Input_DI0);
  Output_DO1 := copier.output;
END_PROGRAM
