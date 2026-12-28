;# Varování: Tento soubor je spravován vývojovým prostøedím Mosaic.
;# Nedoporuèuje se upravovat ho ruènì!

#program ExportPilot , V1.0
;**************************************
;<ActionName/>
;<Programmer/>
;<FirmName/>
;<Copyright/>
;**************************************
;<History>
;</History>
;**************************************
#useoption CPM = 10             ; Typ CPM: L
#useoption RemZone = 0          ; délka remanentní zóny
#useoption AlarmTime = 150      ; první výstraha [ms]
#useoption MaxCycleTime = 750   ; maximální cyklus [ms]
#useoption PLCstart = 1         ; studený start
#useoption AutoSummerTime = 0   ; vnitøní hodiny PLC se neposouvají pøi pøechodu na letní èas
#useoption RestartOnError = 0   ; PLC nebude po tvrdé chybì restartován

#uselib "LocalLib\StdLib_V23_20261021.mlb"
#endlibs

;**************************************
#usefile "IOConfigurator\CONFIG.ST", 'auto'
#usefile "IOConfigurator\CONFIG.HWC", 'auto'
#usefile "out\ExportPilot.public.st"
#usefile "ExportPilot.takt"
#usefile "ExportPilot.mcf", 'auto'
