# Contributing

[Česky](#česky)

Bug reports, proposals and changes are welcome, in English or in Czech. The project is under the [Apache License 2.0](LICENSE). By sending a change you agree that it is published under the same licence with the [exception for generated programs and examples](LICENSE-EXCEPTION.md), and you confirm that you have the right to give it. Mark code taken from elsewhere with its source and licence.

## Reporting a bug

State:

- the output of `takt --version` or the version of the tool, the target (`F2`, `K`, `L`) and the version of Mosaic,
- the smallest program that shows the problem,
- what you expected and what happened; for an error at run time also whether it was a simulator or a real PLC.

Before you send it, remove passwords, PLC addresses and names of devices in your home. Do not attach files from a Mosaic installation. Known bugs are in the [open points](docs/developers/open-points.md).

## Changing the code

1. Prepare the environment as described in [development](docs/developers/development.md#environment). The compiler can be built and tested without Mosaic and a PLC:

   ```powershell
   dotnet test TaktCompiler\Takt.slnx
   ```

2. Read the [rules of the repository](AGENTS.md). Propose a change of the language, diagnostic codes or file formats before you implement it.
3. Add a test to the change and update the handbook in both languages ([procedure](docs-web/README.md#languages)).
4. Run the [common check](verify.ps1), or at least the tests from the [table](docs/developers/development.md#what-to-run-when), and write what did not run.

Git does not convert line endings. Mosaic sources (`.st`, `.mos`, `.mak`) use CRLF. Comments in the code and diagnostics are in English.

Do not upload anything to a real PLC without the consent of the person it belongs to.

# Česky

Hlášení chyb, návrhy i změny jsou vítané, česky i anglicky. Projekt má licenci [Apache License 2.0](LICENSE). Odesláním změny souhlasíš, že bude zveřejněná pod stejnou licencí s [výjimkou pro vygenerované programy a příklady](LICENSE-EXCEPTION.md), a potvrzuješ, že na to máš právo. U převzatého kódu uveď zdroj a licenci. Dokumentace pro vývojáře je anglicky.

### Hlášení chyby

Uveď:

- verzi z `takt --version` nebo verzi nástroje, cíl (`F2`, `K`, `L`) a verzi Mosaicu,
- nejmenší program, na kterém se chyba projeví,
- co jsi čekal a co se stalo; u chyby za běhu i to, zda šlo o simulátor, nebo o skutečné PLC.

Před odesláním odstraň hesla, adresy PLC a názvy zařízení ze své domácnosti. Nepřikládej soubory z instalace Mosaicu. Známé chyby jsou v [otevřených bodech](docs/developers/open-points.md).

### Změna v kódu

1. Připrav prostředí podle [vývoje](docs/developers/development.md#environment). Překladač stačí sestavit a otestovat bez Mosaicu a PLC:

   ```powershell
   dotnet test TaktCompiler\Takt.slnx
   ```

2. Přečti si [pravidla repozitáře](AGENTS.md). Změnu jazyka, kódů diagnostik nebo formátů souborů nejdřív navrhni.
3. Ke změně přidej test a uprav příručku v obou jazycích ([postup](docs-web/README.md#languages)).
4. Spusť [společnou kontrolu](verify.ps1) nebo aspoň testy podle [tabulky](docs/developers/development.md#what-to-run-when) a napiš, co neběželo.

Konce řádků Git nepřevádí. Zdroje Mosaicu (`.st`, `.mos`, `.mak`) mají CRLF.

Na skutečné PLC nic nenahrávej bez souhlasu toho, komu patří.
