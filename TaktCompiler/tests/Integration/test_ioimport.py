"""I/O symbols from the IOConfigurator (tests/verify/IoImport.takt and examples/08-io-from-ioconfigurator, D-037): the Takt program uses the aliases of
config.xml; the simulator gets inputs (X) over EPSNET and the outputs (Y) are read back. Direct access and access
through references (ports bound to I/O aliases: LEA + LDIB/WRIB in the X/Y areas). argv: <host:port> <project dir>"""
import sys

from mosaic_sim import Plc, find_map, settle

p = Plc(sys.argv[1], find_map(sys.argv[2]))
# CONFIG.ST declares the aliases as #def macros, the maps list the image members they stand for
# (the example has the same program with English names: the status member is STATUS instead of STAV)
STATUS_NAME = "STAV" if "R9_P4_IN~STAV" in p.map else "STATUS"
TLACITKO, TEPLOTA, STAV, COUNT = "R0_P1_IN~DI~DI1", "R0_P1_IN~AI1", "R9_P4_IN~" + STATUS_NAME, "R0_P0_UNI_CH1_IN~COUNT"
RELE, SVETLO = "R0_P1_OUT~DOS~DO3", "R9_P4_OUT~DOS~DO2"

p.set(TLACITKO, False)
settle()
s0 = p.get(SVETLO)
p.check("input off: IO.Rele = IO.Tlacitko is off (direct access X -> Y)", p.get(RELE) is False)
p.set(TLACITKO, True)
settle()
p.check("input on: IO.Rele on", p.get(RELE) is True)
p.check("light reads the input through its reference and writes IO.Svetlo through its reference: toggled",
        p.get(SVETLO) is (not s0), (s0, p.get(SVETLO)))
p.set(TLACITKO, False)
settle()
p.check("input off again: Rele off, light keeps its state", (p.get(RELE), p.get(SVETLO)) == (False, not s0))
p.set(TLACITKO, True)
settle()
p.set(TLACITKO, False)
settle()
p.check("second press: light toggled back", p.get(SVETLO) is s0, p.get(SVETLO))

p.set(TEPLOTA, 21.5)
p.set(STAV, 7)
p.set(COUNT, -3)
settle()
temp, stav, count = p.get_many("__ROOT~TEMP", "__ROOT~" + STATUS_NAME, "__ROOT~COUNT")
p.check("REAL input IO.Teplota = 21.5", abs(temp - 21.5) < 1e-6, temp)
p.check("BYTE input IO.SvetloStav = 7", stav == 7, stav)
p.check("INT input IO.Ch1Count = -3 (sign extended)", count == -3, count)

c1 = p.get("__ROOT~CYCLES")
settle(0.3)
p.check("program keeps running", p.get("__ROOT~CYCLES") > c1)
p.set(TLACITKO, False)
p.finish()
