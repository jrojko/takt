# 03 – Interfaces and groups

Lamps and a fan implement the interface `ISwitchable`. The group `Group` holds an **array of references to the interface**
and controls its members without knowing their type. The lamps `a` and `b` belong to two groups at once – instances are not copied.

It shows:
* `interface` and `type X : ISwitchable` (the compiler checks that the type implements all methods with the exact signature),
* `ref ISwitchable[] items;` without a length – the length comes from the initializer `[&a, &f, &b]`, separately for each instance,
* `foreach (ref ISwitchable x in items)` and the polymorphic call `x.IsOn()`.

| File | Contents |
|---|---|
| `Groups.takt` | the program |
| `Groups.taktproj` | the project |

## Build and test

```powershell
takt build Groups.taktproj
```

At run time: write `cmd` = 1 (turn all on), 2 (turn all off) or 3 (turn off the lamps); the program clears `cmd`
and sets `anyOn` and `lampsOn`.

**Verified:** the same program (`TaktCompiler/tests/verify/Groups.takt`) on F2 (10/10) and K (10/10). MosaicL (F2) compiled this example.
