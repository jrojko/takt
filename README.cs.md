# Takt

[English](README.md)

**Dokumentace:** <https://takt.rojko.cz/cs/> ([anglicky](https://takt.rojko.cz/))

Takt je programovací jazyk pro PLC **Tecomat Foxtrot** se syntaxí blízkou C#. Program skládáš z komponent se stavem, porty a metodami a sám určuješ, co se v cyklu PLC provede.

```csharp
type Toggle
{
    in  bool button;
    out bool lamp;

    void Takt()
    {
        if (rising(button))
            lamp = !lamp;
    }
}
```

Překladač `takt` vytvoří zdrojové soubory pro **Mosaic**, vývojové prostředí firmy Teco. Strojový kód z nich přeloží a do PLC nahraje Mosaic, takže Takt ho nenahrazuje, ale doplňuje. Oba jazyky lze v jednom projektu kombinovat: Takt používá knihovny i bloky ve Structured Text a ST může používat typy z Taktu.

Vedle překladače tu jsou rozšíření pro VS Code, plugin pro Mosaic, editor webových stránek pro PLC a integrace pro Home Assistant.

> **Stav:** připravuje se první veřejné vydání. Hotové balíčky zatím nejsou k dispozici. Na skutečném PLC je vyzkoušený jen CP-1001, ostatní řady v simulátoru. Přesný stav uvádí [kompatibilita](docs-web/src/content/docs/cs/zacatek/kompatibilita.md).

## Používání na vlastní riziko

- **Teco s tímto projektem nemá nic společného.** Takt je nezávislý projekt a není produktem firmy Teco a. s. Teco ho neposuzovalo ani neschválilo, nenese za něj žádnou odpovědnost a neposkytuje k němu podporu. S problémy s Taktem se na Teco prosím neobracej.
- **Záruku nedává ani autor.** Takt je poskytován tak, jak je. V rozsahu, který dovoluje zákon, autor neodpovídá za žádnou škodu způsobenou jeho používáním, včetně škod na zařízení nebo majetku a ztráty dat, a není povinen poskytovat podporu, opravy ani další verze.
- **Za to, co běží v tvém PLC, odpovídáš ty.** PLC řídí skutečná zařízení. Každý program před nahráním zkontroluj a vyzkoušej a nespoléhej na Takt tam, kde by chyba mohla ohrozit lidi nebo majetek.

Závazné znění je v bodech 7 a 8 [licence](LICENSE) (anglicky).

## Co potřebuješ

- 64bitové Windows,
- [Mosaic 2026.1](https://www.tecomat.cz/) s vlastní licencí od firmy Teco,
- PLC Foxtrot 2, CP-1000 nebo CP-1001; na začátek stačí simulátor v Mosaicu,
- k sestavení ze zdrojů .NET SDK 10 a Javu 11 nebo novější.

## První projekt

```powershell
dotnet build TaktCompiler\Takt.slnx
```

```powershell
TaktCompiler\src\Takt.Cli\bin\Debug\net10.0\takt.exe build examples\01-toggle\Toggle.taktproj
```

Vznikne `examples\01-toggle\out\Toggle.mos`, který zařadíš do projektu v Mosaicu. Celý postup až po běh v simulátoru popisuje [První projekt a překlad](docs-web/src/content/docs/cs/navody/prvni-projekt.md). Další nástroje přidáš podle [instalace](docs-web/src/content/docs/cs/navody/instalace-nastroju.md).

**Příručka:** [webová verze](https://takt.rojko.cz/cs/) nebo její [zdroje](docs-web/README.md). Obsahuje návody, referenci jazyka a vysvětlení všech diagnostik.

## Obsah repozitáře

| Složka | Obsah |
| --- | --- |
| [TaktCompiler](TaktCompiler/README.md) | překladač `takt`, gramatika, knihovny, technická dokumentace a testy |
| [examples](examples/README.md) | příklady od prvního programu po web a Home Assistant |
| [docs-web](docs-web/README.md) | zdroje anglické a české příručky a její generátory |
| [TaktWorkbench](TaktWorkbench/README.md#česky) | rozšíření VS Code pro projekty Mosaicu a Takt |
| [TaktBridge](TaktBridge/README.md) | plugin pro Mosaic |
| [TaktAutomation](TaktAutomation/README.md) | ovládání Mosaicu z příkazové řádky a přes MCP |
| [TaktWeb](TaktWeb/docs/README.md) | Web Designer a runtime pro prohlížeč |
| [TaktHA](TaktHA/README.md) | integrace pro Home Assistant |
| [TaktFuzz](TaktFuzz/README.md), [testing](testing/README.md) | vývojové a testovací nástroje, nevydávají se |
| [packaging](docs/developers/distribution.md) | sestavení a kontrola balíčků |

[Jak přispět](CONTRIBUTING.md#česky) · [Změny](CHANGELOG.md) · [Dokumentace pro vývojáře](docs/README.md) · [Známé chyby a otevřené body](docs/developers/open-points.md) (anglicky)

## Licence

Takt má licenci [Apache License 2.0](LICENSE). Programy, které v Taktu vytvoříš, jsou tvoje: [výjimka pro vygenerované programy a příklady](LICENSE-EXCEPTION.md) dovoluje používat a šířit je za libovolných podmínek i s částmi Taktu, které do nich vložil překladač, a s kódem převzatým z příkladů a příručky. Vydaný `takt.exe` navíc obsahuje běhové prostředí .NET od Microsoftu s vlastními podmínkami ([NOTICE](NOTICE)). Texty licencí jsou anglicky. Cizí součásti a jejich licence shrnuje [distribuce](docs/developers/distribution.md#third-party-parts).
