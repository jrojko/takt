(* I/O declarations as the IOConfigurator generates them into CONFIG.ST for
   the folder IOConfigurator of this example (types from the descriptors, images, aliases).
   The F2 simulator has no I/O modules; this file stands in for the generated part of CONFIG.ST. *)
TYPE
   TBIN_DI8 : STRUCT
      DI1, DI2, DI3, DI4, DI5, DI6, DI7, DI8 : BOOL;
   END_STRUCT;
   TBIN_DO4 : STRUCT
      DO1, DO2, DO3, DO4 : BOOL;
   END_STRUCT;
   T_STAT_ARRAY : ARRAY[0..31] OF BYTE;
   T_UNI_IN : STRUCT
      Count : INT;
   END_STRUCT;
   T_MOD_IN : STRUCT
      DI : TBIN_DI8;
      AI1 : REAL;
   END_STRUCT;
   T_MOD_OUT : STRUCT
      DOs : TBIN_DO4;
   END_STRUCT;
   T_CDEV_IN : STRUCT
      Status : BYTE;
   END_STRUCT;
   T_CDEV_OUT : STRUCT
      DOs : TBIN_DO4;
   END_STRUCT;
END_TYPE

VAR_GLOBAL_INPUT
   r0_p0_UNI_CH1_IN : T_UNI_IN;
   UNI_ETH1_UNI0_IN : T_UNI_IN;
   r0_p1_IN : T_MOD_IN;
   r0_p3_CIB_STAT : T_STAT_ARRAY;
   r9_p4_IN : T_CDEV_IN;
END_VAR

VAR_GLOBAL_OUTPUT
   r0_p1_OUT : T_MOD_OUT;
   r9_p4_OUT : T_CDEV_OUT;
END_VAR

VAR_GLOBAL
   Ch1Count AT r0_p0_UNI_CH1_IN.Count;
   EthCount AT UNI_ETH1_UNI0_IN.Count;
   Button {PUBLIC} AT r0_p1_IN.DI.DI1;
   Temperature AT r0_p1_IN.AI1;
   Relay {PUBLIC} AT r0_p1_OUT.DOs.DO3;
   ModuleOut AT r0_p1_OUT;
   Valve AT r0_p1_OUT.DOs.DO1;
   CibStat AT r0_p3_CIB_STAT;
   Lamp {PUBLIC} AT r9_p4_OUT.DOs.DO2;
   LampStatus AT r9_p4_IN.Status;
END_VAR
