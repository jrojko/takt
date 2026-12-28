# Czech–English glossary of the handbook

Binding pairs of terms for both language versions of the handbook. The [glossary of Takt and PLCs](src/content/docs/zacatek/slovnik.md) explains the meaning of the terms, here is only their form. American English is used.

Names of keywords, attributes, parameters, options, files and messages are not translated. Texts from the windows of Mosaic and Home Assistant are taken literally from the resources of the given language version. In the Web Designer the English texts are in the source code and the Czech ones in `TaktWeb/designer/src/texts-cs.js`.

## Language

| Czech | English | Note |
| --- | --- | --- |
| instance | instance | |
| komponenta | component | a `type` in Takt, not a function block |
| kořenový program | root program | |
| datový člen | data member | not field |
| port, vazba, zapojení | port, binding, wiring | connection only for a network |
| reference | reference | not pointer |
| pole; pole referencí | array; reference array | |
| struktura, výčet, alias | structure, enumeration, alias | |
| řetězec, kapacita | string, capacity | |
| rozhraní | interface | |
| kontrakt entity | entity contract | |
| skupinová reference, skupinový adaptér | group reference, group adapter | |
| hromadné volání | group call, calling methods on groups | |
| agregace, projekce, redukce | aggregation, projection, reduction | |
| příkaz | statement | command is only for a device command or the command line |
| výraz, přiřazení | expression, assignment | |
| přetypování, převod | cast, conversion | |
| výřez bitů | bit slice | |
| jmenný prostor | namespace | |
| překladové dotazy | compile-time queries | |
| výchozí hodnota, inicializátor | default value, initializer | |

## Time, reactivity and running

| Czech | English | Note |
| --- | --- | --- |
| cyklus PLC | PLC cycle | loop is a loop in a program |
| cyklus `for`, smyčka | `for` loop, loop | |
| proces | process | a native Foxtrot process, not a Windows one |
| vstup procesu | process entry point | |
| reaktivní konstrukce, reaktivní výraz | reactive construct, reactive expression | |
| hrana náběžná, sestupná | rising edge, falling edge | |
| událost, vyvolat, obsluha, odběr | event, raise, handler, subscription | |
| prodleva, doběh | delay, off-delay | |
| časová základna | time base | |
| teplý, studený restart | warm, cold restart | |
| remanentní | retentive | |
| obraz vstupů a výstupů | I/O image | |

## Tools and export

| Czech | English | Note |
| --- | --- | --- |
| překladač, překlad, sestavení | compiler, compilation, build | |
| nahrát do PLC | upload to the PLC | Mosaic “send” only in literal texts |
| cíl překladu | compilation target | |
| katalog, segment, značka změny | catalog, segment, change mark | |
| schránka na povely | command mailbox | |
| povel | command | |
| zveřejnit, zrcadlo PUBLIC | publish, PUBLIC mirror | |
| přímý zápis | direct write | |
| žaluzie | blind | the type of the entity in HA is cover |
| webový přehled | web overview | |
| mapování | mapping | |
| závažnost: chyba, varování, informace | severity: error, warning, information | |
