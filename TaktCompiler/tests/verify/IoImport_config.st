(* I/O declarations as the IOConfigurator generates them into CONFIG.ST for
   tests/Takt.Tests/TestData/ioconfig/IOConfigurator (types from the descriptors, images, aliases).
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
      Stav : BYTE;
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
   Tlacitko {PUBLIC} AT r0_p1_IN.DI.DI1;
   Teplota AT r0_p1_IN.AI1;
   Rele {PUBLIC} AT r0_p1_OUT.DOs.DO3;
   ModulOut AT r0_p1_OUT;
   Ventil AT r0_p1_OUT.DOs.DO1;
   CibStat AT r0_p3_CIB_STAT;
   Svetlo {PUBLIC} AT r9_p4_OUT.DOs.DO2;
   SvetloStav AT r9_p4_IN.Stav;
END_VAR
