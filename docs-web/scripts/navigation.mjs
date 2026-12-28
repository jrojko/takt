import { sections, topics } from './project.mjs';

const referenceGroups = [
  [{ en: 'Source files and program structure', cs: 'Zdrojové soubory a stavba programu' }, ['lexikalni-stavba', 'preprocesor',
    'klicova-slova-a-identifikatory', 'jmena-a-prostory', 'konfigurace-programu']],
  [{ en: 'Types and declarations', cs: 'Typy a deklarace' }, ['skalarni-typy', 'datum-a-cas', 'retezce-kodovani',
    'vycty-a-aliasy', 'struktury', 'pole', 'reference', 'typove-konverze', 'deklarace-a-inicializace',
    'konstanty-a-staticke-podminky']],
  [{ en: 'Expressions, statements and calls', cs: 'Výrazy, příkazy a volání' }, ['vyrazy-operatori', 'inkrementace-dekrementace', 'prikazy-rizeni', 'prikazy-prirazeni',
    'cyklus-for', 'cyklus-foreach', 'metody-a-volani']],
  [{ en: 'Components and the PLC', cs: 'Komponenty a PLC' }, ['komponenty-a-porty', 'typovane-porty-a-io', 'rozhrani',
    'atributy-taktu', 'procesni-atributy', 'atributy-a-integrace']],
  [{ en: 'Reactivity, timing and events', cs: 'Reaktivita, časování a události' }, ['cyklus-a-reaktivita', 'casova-zakladna', 'casove-sekvence', 'uzivatelske-udalosti']],
  [{ en: 'Working with groups', cs: 'Práce se skupinami' }, ['hromadne-volani-metod', 'agregace-a-hromadne-operace', 'hromadny-odber-udalosti']],
  [{ en: 'Built-in functions', cs: 'Vestavěné funkce' }, ['vestavene-funkce', 'json-funkce']],
  [{ en: 'Mosaic, IEC and target platforms', cs: 'Mosaic, IEC a cílové platformy' }, ['spoluprace-s-iec', 'platformy-plc', 'omezeni-jazyka']],
  [{ en: 'Web and Home Assistant', cs: 'Web a Home Assistant' }, ['kontrakty-entit', 'export-web-a-ha', 'export-rozlozeni-a-konfigurace', 'export-povely-a-klienti']],
];
const present = new Set(topics.map(t => t.id));
const refIds = new Set(topics.filter(t => t.section === 'reference' && !t.hidden).map(t => t.id));
export const referenceSidebar = referenceGroups.map(([{ en: label, ...translations }, ids]) => ({
  label, translations, collapsed: true, items: ids.filter(id => refIds.has(id)),
})).filter(group => group.items.length);
const grouped = new Set(referenceSidebar.flatMap(g => g.items));
for (const id of refIds) if (!grouped.has(id)) referenceSidebar.push(id);

const ids = sections.flatMap(section => section === 'reference'
  ? referenceSidebar.flatMap(g => typeof g === 'string' ? [g] : g.items)
  : topics.filter(t => t.section === section).map(t => t.id));
export const orderedTopics = ids.filter(id => present.has(id)).map(id => topics.find(t => t.id === id));
