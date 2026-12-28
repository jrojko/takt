import rr from 'railroad-diagrams';

const literal = /^["']/;
const grammarToken = /\s+|"[^"]*"|'[^']*'|[\p{L}][\p{L}\p{N}_]*|\.\.|[=,|()[\]{};]/guy;

// Wider diagrams would shrink below a readable size on a printed page.
const maxWidth = 800;
/** Build the diagram; break a long top-level sequence into connected rows of similar width. */
function layout(graph) {
  if (!(graph instanceof rr.Sequence) || graph.width <= maxWidth) return rr.Diagram(graph);
  const target = graph.width / Math.ceil(graph.width / maxWidth);
  const rows = [[]];
  let used = 0;
  for (const item of graph.items) {
    const width = item.width + (item.needsSpace ? 20 : 0);
    if (used && used + width / 2 > target) { rows.push([]); used = 0; }
    rows.at(-1).push(item);
    used += width;
  }
  if (rows.length === 1) return rr.Diagram(graph);
  // The library has no stacked sequence. The end mark belongs to the last row, not behind the first one.
  const stack = rr.Skip();
  const diagram = rr.Diagram(stack);
  const end = diagram.items.pop();
  rows.at(-1).push(end);
  const lines = rows.map(row => rr.Sequence(...row));
  const radius = 10, gap = 8;
  const steps = lines.slice(1).map((line, i) =>
    [Math.max(2 * radius, lines[i].down + gap), Math.max(2 * radius, line.up + gap)]);
  stack.width = Math.max(...lines.map(line => line.width)) + 4 * radius;
  stack.up = lines[0].up;
  stack.down = steps.flat().reduce((a, b) => a + b, 0) + lines.at(-1).down;
  stack.format = (x, y) => {
    const left = x + 2 * radius, right = x + stack.width - 2 * radius;
    stack.children.push(`<path d="M${x} ${y}H${left}"></path>`);
    lines.forEach((line, i) => {
      stack.children.push(line.format(left, y, line.width));
      if (i === steps.length) return;
      const [down, up] = steps[i], middle = y + down, next = middle + up, r = radius;
      stack.children.push(`<path d="M${left + line.width} ${y}H${right}a${r} ${r} 0 0 1 ${r} ${r}V${middle - r}a${r} ${r} 0 0 1 ${-r} ${r}` +
        `H${left}a${r} ${r} 0 0 0 ${-r} ${r}V${next - r}a${r} ${r} 0 0 0 ${r} ${r}"></path>`);
      y = next;
    });
    return stack;
  };
  diagram.width = diagram.items.reduce((sum, item) => sum + item.width + (item.needsSpace ? 20 : 0), 1);
  diagram.up = Math.max(diagram.up, stack.up);
  diagram.down = Math.max(diagram.items[0].down, stack.down);
  return diagram;
}

export function makeDiagram(ebnf, rule, title) {
  // Select one standard EBNF production. This adapter only models the ISO-style
  // operators used by the selected productions; unknown syntax fails the build.
  const source = ebnf.replace(/\(\*[\s\S]*?\*\)/g, '');
  const match = new RegExp('^' + rule + '\\s*=\\s*((?:"[^"]*"|\'[^\']*\'|[^"\';])*)\\s*;', 'm').exec(source);
  if (!match) throw Error('Nenalezeno pravidlo EBNF: ' + rule);
  const production = match[1];
  const tokens = [];
  grammarToken.lastIndex = 0;
  let index = 0;
  while (index < production.length) {
    const m = grammarToken.exec(production);
    if (!m) throw Error('Unsupported EBNF token at ' + rule + ': ' + production.slice(index));
    if (m[0].trim()) tokens.push(m[0]);
    index = grammarToken.lastIndex;
  }

  let i = 0;
  const consume = token => {
    if (tokens[i] !== token) return false;
    i++;
    return true;
  };
  const require = token => { if (!consume(token)) throw Error(rule + ': expected ' + token); };
  function atom() {
    if (consume('(')) { const body = choice(); require(')'); return body; }
    if (consume('[')) { const body = choice(); require(']'); return rr.Optional(body); }
    if (consume('{')) { const body = choice(); require('}'); return rr.ZeroOrMore(body); }
    const token = tokens[i++];
    if (literal.test(token)) {
      if (!consume('..')) return rr.Terminal(token.slice(1, -1));
      const end = tokens[i++];
      if (!literal.test(end)) throw Error(rule + ': invalid range');
      return rr.Terminal(token.slice(1, -1) + '–' + end.slice(1, -1));
    }
    if (token !== undefined && /^[A-Za-z][A-Za-z0-9_]*$/.test(token)) return rr.NonTerminal(token);
    throw Error(rule + ': unexpected token ' + token);
  }
  function sequence() {
    const items = [atom()];
    while (consume(',')) items.push(atom());
    return items.length === 1 ? items[0] : rr.Sequence(...items);
  }
  function choice() {
    const items = [sequence()];
    while (consume('|')) items.push(sequence());
    return items.length === 1 ? items[0] : rr.Choice(0, ...items);
  }
  const graph = choice();
  if (i !== tokens.length) throw Error(rule + ': unprocessed end of the rule');
  const escapeXml = value => value.replaceAll('&', '&amp;').replaceAll('<', '&lt;').replaceAll('>', '&gt;');
  const diagram = layout(graph);
  const heading = title ? title + ' (' + rule + ')' : rule;
  const label = escapeXml(heading);
  // Reserve room both above the track and beside narrow diagrams.
  const inset = Math.max(20, Math.ceil((heading.length * 11 + 40 - diagram.width) / 2));
  diagram.format(48, inset, 20, inset);
  const header = '<text class="diagram-heading" x="20" y="30" aria-hidden="true">' + label + '</text>';
  return diagram.toString().replace('<svg ', '<svg xmlns="http://www.w3.org/2000/svg" ')
    .replace(/(<svg[^>]*>)/, (_, open) => open + '<title>' + label + '</title>'
      + '<style>svg{background:#e8f7f3}path{stroke:#276253;stroke-width:1.75;fill:none}rect{fill:#fff;stroke:#398b76;stroke-width:1.2}.non-terminal rect{fill:#d2ede6}text{fill:#16382d;text-anchor:middle;font:13px ui-monospace,monospace}.diagram-heading{text-anchor:start;font:600 16px system-ui,sans-serif}</style>'
      + header);
}
