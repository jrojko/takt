// The CLI prints file(line,col): error TKnnnn: message. A code in a filename,
// warning or explanatory text must never satisfy a negative example.
export function hasCompilerError(output, code) {
  return output.split(/\r?\n/).some(line =>
    /^.*?\(\d+,\d+\): error (TK\d{4}):/.exec(line)?.[1] === code);
}

// A source= fence may show only a named region of a complete example.
// The compiler check always builds the entire source/project, never the region.
export function parseExampleSource(meta = '') {
  const source = /(?:^|\s)source=([^\s]+)(?=\s|$)/.exec(meta);
  const region = /(?:^|\s)region=([^\s]+)(?=\s|$)/.exec(meta);
  if (region && !source) throw Error('region= requires source=.');
  if (!source) return null;
  if (region && !/^[a-z0-9][a-z0-9-]*$/.test(region[1]))
    throw Error('Invalid name of a region: ' + region[1]);
  return {
    path: source[1], region: region?.[1],
    remainingMeta: meta.replace(source[0], '').replace(/(?:^|\s)region=[^\s]+(?=\s|$)/, '').trim(),
  };
}

export function selectExampleRegion(text, region, path = 'zdroj') {
  if (!region) return text.trimEnd();
  const lines = text.replace(/\r\n/g, '\n').split('\n');
  function markers(kind) {
    const line = new Set([`// #${kind} ${region}`, `(* #${kind} ${region} *)`]);
    return lines.flatMap((s, i) => line.has(s.trim()) ? [i] : []);
  }
  const start = markers('region');
  const end = markers('endregion');
  if (start.length !== 1 || end.length !== 1 || end[0] <= start[0])
    throw Error(`${path}: region ${region} must have exactly one start and one end in the right order.`);
  const result = lines.slice(start[0] + 1, end[0]).join('\n').trimEnd();
  if (!result.trim()) throw Error(`${path}: empty region ${region}.`);
  return result;
}

// The public Markdown export uses the same source selection as the HTML renderer.
export function expandExampleFences(raw, readSource, localize = code => code) {
  return raw.replace(/^(```|~~~)(\w+)([^\r\n]*)\r?\n\1[ \t]*\r?$/gm,
    (block, fence, lang, meta) => {
      const spec = parseExampleSource(meta);
      if (!spec) return block;
      const code = localize(selectExampleRegion(readSource(spec.path), spec.region, spec.path), spec.path);
      return fence + lang + (spec.remainingMeta ? ' ' + spec.remainingMeta : '') + '\n' + code + '\n' + fence;
    });
}
