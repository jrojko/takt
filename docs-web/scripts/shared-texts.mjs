import { readFileSync } from 'node:fs';
import { original } from './languages.mjs';

// Example sources and hand-drawn diagrams exist once, with English comments and labels.
// The other language replaces only these texts; a text missing from the map stops the build.
const maps = new Map();
function texts(lang) {
  if (!maps.has(lang))
    maps.set(lang, JSON.parse(readFileSync(new URL('./' + lang + '-texts.json', import.meta.url), 'utf8')));
  return maps.get(lang);
}
const letters = /\p{L}/u;

/** Translate the comments of a Takt or ST source. Code and strings stay as they are. */
export function localizeSource(code, lang, path = 'source') {
  if (lang === original) return code;
  const { comments } = texts(lang);
  function translate(text) {
    const value = text.trim();
    if (!letters.test(value) || /^#(?:end)?region\b/.test(value)) return text;
    const translated = comments[value];
    if (translated === undefined) throw Error(path + ': comment without a translation (' + lang + '): ' + value);
    return text.replace(value, () => translated);
  }
  // Strings are matched first so that a comment marker inside them is not a comment.
  const token = /"(?:[^"\\\n]|\\.)*"|'(?:[^'\\\n]|\\.)*'|\/\/([^\n]*)|\/\*([\s\S]*?)\*\/|\(\*([\s\S]*?)\*\)/g;
  return code.replace(token, (whole, line, block, st) => {
    if (line !== undefined) return '//' + translate(line);
    if (block !== undefined) return '/*' + translate(block) + '*/';
    if (st !== undefined) return '(*' + translate(st) + '*)';
    return whole;
  });
}

/** Translate the visible texts and the description of a hand-drawn SVG. */
export function localizeDiagram(svg, lang, path = 'diagram') {
  if (lang === original) return svg;
  const { diagrams, neutral } = texts(lang);
  return svg.replace(/<style[\s\S]*?<\/style>|>([^<>]+)(?=<)/g, (whole, text) => {
    const value = text?.trim() ?? '';
    if (Object.hasOwn(diagrams, value)) return '>' + text.replace(value, () => diagrams[value]);
    // Names from the program and units are the same in every language, but they have to be listed.
    if (letters.test(value) && !neutral.includes(value)) throw Error(path + ': text without a translation (' + lang + '): ' + value);
    return whole;
  });
}
