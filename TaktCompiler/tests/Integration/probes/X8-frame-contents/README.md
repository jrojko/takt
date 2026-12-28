# X8 – contents of the Y frame between calls, block move to the frame

**Question (D-017, D-036):** does a frame made by `LINK` contain data of the previous call? And does the pattern of the ST compiler for
initial values of `VAR_TEMP` arrays (`SRC` from a byte table, `LEAY byte x[0]`, `MOV %X0`) work in hand-written xPRO too,
both for a `dint` array and for a bit array?

**Procedure:** `frame.mos` (hand-written xPRO) calls the same POU twice in a row in `P 0` and then another POU at the same
depth. Each first reads its frame and then writes to it (123, 456, 789). `P_Main` also copies the table
`1..16` to `dint[4] arr` and the table `$A5 $5A` to `aligned bool[16] fl`, after which `aligned bool after` lies.
`run-x8.ps1` runs it in a fresh F2 simulator and `test_x8.py` reads the results over EPSNET (`result.txt`).
On K `tests/Integration/Prepare-K.ps1 -Set H` prepares it (the project `K_E1_CAI`).

**Result [E, Foxtrot 2 simulator] – 4/4 PASS:**

* The second call reads `x = 0` and `arr[2] = 0`, although the first call wrote 123 and 456. Another POU at the same depth reads
  `y = 0`. **`LINK` (or `ULNK`) clears the frame.** The assumption that remains of data stay in the frame (D-017, X0) does not hold on F2.
  The behaviour is not documented and is not verified on K or real hardware.
* `SRC byte T_Values / LEAY byte arr[0] / LD 16 / MOV %X0` → `arr[1] = $08070605`: the move to a `dint` array works.
* To a bit array: `$A5` → `fl[0] = 1`, `fl[1] = 0`, `$5A` → `fl[8] = 0`, `fl[9] = 1`. `LEAY byte fl[0]` gives the byte
  address of the beginning of the array, and the bool after the array stayed untouched.
