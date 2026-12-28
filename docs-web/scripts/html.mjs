export function* walk(node) {
  yield node;
  for (const child of node.childNodes ?? []) yield* walk(child);
}
export const attr = (node, key) => node.attrs?.find(x => x.name === key)?.value;
export const matchesClass = (node, value) => (attr(node, 'class') ?? '').split(/\s+/).includes(value);
export const escape = s => s.replace(/[&<>"']/g, c => ({'&':'&amp;','<':'&lt;','>':'&gt;','"':'&quot;',"'":'&#39;'})[c]);
