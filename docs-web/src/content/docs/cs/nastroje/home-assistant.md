---
title: Integrace pro Home Assistant
slug: cs/home-assistant
description: Instalace a nastavení integrace Takt, entity z kontraktů, zápis hodnot, katalog a chování při změně programu.
---

Integrace **Takt** čte stav zařízení přímo z PLC a posílá mu povely po místní síti. Seznam entit si stáhne z PLC sama. Postup prvního připojení je v [návodu](/cs/home-assistant-v-praxi/).

## Instalace a aktualizace

Zkopíruj složku `custom_components/takt` z balíčku integrace (v repozitáři je ve `TaktHA`) do `/config/custom_components/takt` a restartuj Home Assistant. Při aktualizaci nahraď celou složku a restartuj znovu.

Pořadí při přechodu na novější verzi: **nejdřív integrace, potom program**. Integrace čte i katalogy ze starších překladačů, opačně to neplatí.

## Nastavení

| Pole | Výchozí | Význam |
| --- | --- | --- |
| IPv4 adresa PLC | – | Adresa v místní síti. |
| Port EPSNET UDP | `61682` | Komunikační port PLC. |
| Stanice EPSNET | `1` | Číslo stanice. |
| Interval čtení | `5` s | Jak často se čte stav. |

Víc PLC přidej jako samostatné položky. Každé musí mít v projektu jiné [`homeAssistant.controllerId`](/cs/taktproj/#web-a-home-assistant).

## Entity

Druh entity určuje kontrakt na typu nebo proměnné, například `[Light]` nebo `[Switch]`. Integrace vytváří:

- světla, žaluzie, ventilátory, ventily a termostaty,
- spínače, tlačítka, čísla a volby,
- senzory a binární senzory,
- nastavení data a času.

Všechny kontrakty a jejich členy popisuje kapitola [Kontrakty entit](/cs/kontrakty-entit/). Entity jedné komponenty s `[Device]` mají v Home Assistantu společné zařízení.

| Údaj | Pravidlo |
| --- | --- |
| Identita | `controllerId` a označení z `[Expose]`. Změna kteréhokoli z nich založí novou entitu. |
| Název | Z `Name`, lze ho měnit volně. |
| Poloha a jas | Meze vlastnosti se převádějí na rozsah Home Assistantu. |
| `Duration` | Zobrazuje se v sekundách. |
| `DateTime` | Potřebuje [`plcTimeZone`](/cs/taktproj/#web-a-home-assistant). Čas, který při posunu hodin neexistuje nebo je dvojznačný, je neznámý. |

## Zápis hodnot do PLC

Akce `takt.write_block` předá programu skupinu hodnot z Home Assistantu, například předpověď počasí, jedním zápisem. Blok v Taktu tvoří komponenta zpřístupněná pomocí `[Expose]` s členy označenými `[Input]`, viz [Povely a klienti](/cs/export-povely-a-klienti/).

```yaml
action: takt.write_block
data:
  block: weather
  values:
    temperature: 21.5
    rain: false
```

| Pole | Význam |
| --- | --- |
| `block` | Označení instance z `[Expose]`. |
| `values` | **Všechna** pole `[Input]` bloku. Výčet se zapisuje číselným kódem. |
| `config_entry_id` | Které PLC, jen pokud má blok stejného jména víc z nich. |

Když hodnota chybí, přebývá nebo je mimo rozsah, nezapíše se nic a akce skončí chybou.

## Katalog a verze

| Soubor | Kde vznikne | V PLC |
| --- | --- | --- |
| Katalog zařízení `entities.json` | `out`, po `takt mosaic-verify` také `ENTITIES.JSN` v `export.haDirectory` | `//TAKT/ENTITIES.JSN` |
| Mapa symbolů `VAR.PUB` | Jen když projekt používá i [jednotlivé entity](/cs/public-a-integrace/) jako `[HaSensor]` | `//TAKT/VAR.PUB` |

Katalog nese číslo `revision`, které se musí shodovat s `TaktRevision` běžícího programu. Podle toho integrace pozná nesoulad:

| Situace | Chování |
| --- | --- |
| Nahrán nový program s katalogem | Integrace si katalog stáhne a sama se znovu načte. Odebraná zařízení odstraní. |
| V PLC je katalog z jiného překladu | Entity jsou nedostupné, nic se nezapíše. Integrace to zkouší znovu, dokud se katalog neshoduje. |
| Katalog je novější, než integrace zná | Integrace ho odmítne. Aktualizuj ji. |
| PLC je zastavené nebo nedostupné | Entity jsou nedostupné a po obnovení se vrátí samy. |
| Teplý nebo studený restart PLC | Integrace pokračuje bez nového načtení. |

## Povely

Před povelem integrace ověří stav RUN a shodu programu. Povel odešle jednou a stav hned znovu přečte. Nejistý povel neopakuje, takže po výpadku spojení zkontroluj skutečný stav zařízení. Potvrzení znamená, že PLC povel přijalo, ne že se zařízení už pohnulo.

## Omezení

- Komunikace není šifrovaná ani ověřená. Provozuj ji jen v důvěryhodné síti.
- Zápis byl vyzkoušený na CP-1001 a v simulátoru Foxtrotu 2. Simulátor řady K odpověď na zápis upravuje a integrace ji odmítne; skutečné PLC řady K vyzkoušené není.
- Hodnoty delší než 64 bajtů se čtou na více částí, které mohou pocházet z různých cyklů PLC.
- Senzor ukazuje hodnotu uloženou v PLC. Pokud čidlo přestane měřit, musí to rozpoznat program.
