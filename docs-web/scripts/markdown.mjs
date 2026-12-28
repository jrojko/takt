import { readFileSync } from 'node:fs';
import { visit } from 'unist-util-visit';
import { compiler, repositoryFile, topicsIn } from './project.mjs';
import { parseExampleSource, selectExampleRegion } from './example-source.mjs';
import { diagnosticMessageNodes, loadDiagnosticCatalog } from './diagnostic-catalog.mjs';
import { languageOf } from './languages.mjs';
import { localizeSource } from './shared-texts.mjs';

export function expandSource() {
  return (tree, file) => visit(tree, 'code', node => {
    const meta = node.meta ?? '';
    const spec = parseExampleSource(meta);
    if (!spec) return;
    if (node.value.trim()) throw Error('A block with source= must be empty: ' + spec.path);
    const code = selectExampleRegion(readFileSync(repositoryFile(spec.path), 'utf8'), spec.region, spec.path);
    node.value = localizeSource(code, languageOf(file.path), spec.path);
    node.meta = spec.remainingMeta;
  });
}


let diagnosticCatalog;
export function diagnosticMessages() {
  return (tree, file) => {
    const lang = languageOf(file.path);
    // Limit expansion to the diagnostic catalogue's explicit H3 headings.
    for (let i = tree.children.length - 1; i >= 0; i--) {
      const node = tree.children[i];
      if (node.type !== 'heading' || node.depth !== 3 || node.children.length !== 1) continue;
      const code = node.children[0].value;
      if (!/^TK\d{4}$/.test(code ?? '')) continue;
      diagnosticCatalog ??= loadDiagnosticCatalog(compiler);
      const entry = diagnosticCatalog.get(code);
      if (!entry) throw Error('Unknown diagnostic code ' + code);
      tree.children.splice(i + 1, 0, ...diagnosticMessageNodes(entry, topicsIn(lang), lang));
    }
  };
}
