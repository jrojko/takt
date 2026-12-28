# Third-party components

`bin\takt.exe` is a self-contained executable. It contains these third-party components:

| Component | Version | Licence | Text of the licence |
|---|---|---|---|
| .NET Runtime (Microsoft) | 10, the exact version is in `BUILDINFO.txt` | Microsoft .NET Library License for `coreclr.dll`, MIT for the other parts | `licenses\dotnet-library-LICENSE.txt`, `licenses\dotnet-runtime-LICENSE.txt`, .NET third-party notices: `licenses\dotnet-runtime-THIRD-PARTY-NOTICES.txt` |
| ANTLR 4 C# runtime (`Antlr4.Runtime.Standard`) | 4.13.1 | BSD-3-Clause | `licenses\ANTLR-LICENSE.txt` |

[Microsoft](https://github.com/dotnet/core/blob/main/license-information-windows.md) describes how the .NET licences are divided on Windows.
`takt.exe` may be distributed as a part of a program with its own function and under the terms of the section “Distributable Code” in the first of the licences above. The Apache License 2.0 of Takt does not apply to this runtime; `NOTICE` says what you agree to.

The web runtime inside `takt.exe` and the contract texts are part of Takt. The exception in `LICENSE-EXCEPTION.md` applies to them in generated programs.

The ANTLR tool (`antlr4-4.13.1-complete.jar`, BSD-3-Clause) is used only when the compiler is built, to generate
the parser, and is not in the package.
