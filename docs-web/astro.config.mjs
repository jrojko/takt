import { fileURLToPath } from "node:url";
import { readFileSync } from 'node:fs';
import { defineConfig } from 'astro/config';
import starlight from '@astrojs/starlight';
import { unified } from '@astrojs/markdown-remark';
import { expandSource, diagnosticMessages } from './scripts/markdown.mjs';
import { acronymHints } from './scripts/acronym-hints.mjs';
import { languages, original, translations } from './scripts/languages.mjs';
import { repo, sections, topics } from './scripts/project.mjs';
import { referenceSidebar } from './scripts/navigation.mjs';
import { base, publicSite, outDir, deploymentLinks } from './scripts/deployment.mjs';

const takt = JSON.parse(readFileSync(new URL('TaktWorkbench/syntaxes/takt.tmLanguage.json', repo), 'utf8'));
const { site, introduction, printLink } = languages[original];
const translated = text => Object.fromEntries(translations.map(lang => [lang, text(languages[lang])]));
export default defineConfig({
  output: 'static',
  base: base || '/',
  ...(publicSite ? { site: publicSite } : {}),
  outDir: fileURLToPath(outDir),
  trailingSlash: 'always',
  devToolbar: { enabled: false },
  markdown: { processor: unified({ remarkPlugins: [expandSource, diagnosticMessages, acronymHints, deploymentLinks] }) },
  integrations: [starlight({
    title: { [original]: site, ...translated(l => l.site) },
    logo: { src: './src/mark.svg' },
    favicon: '/mark.svg',
    defaultLocale: 'root',
    locales: {
      root: { label: languages[original].label, lang: original },
      ...Object.fromEntries(translations.map(lang => [lang, { label: languages[lang].label, lang }])),
    },
    customCss: ['@fontsource-variable/inter', '@fontsource-variable/jetbrains-mono', './src/styles/site.css', './src/styles/print.css'],
    components: { Hero: './src/components/Hero.astro' },
    expressiveCode: {
      themes: ['github-light', 'github-dark'],
      shiki: { langs: [{ ...takt, name: 'takt', displayName: 'Takt', aliases: [] }] },
      styleOverrides: { codeFontFamily: '"JetBrains Mono Variable", monospace', borderRadius: '0.75rem' },
    },
    sidebar: [
      ...sections.map(section => ({ label: languages[original].sections[section], translations: translated(l => l.sections[section]),
        items: section === 'reference' ? referenceSidebar
        : [...(section === 'zacatek' ? [{ label: introduction, translations: translated(l => l.introduction), link: '/' }] : []), ...topics.filter(t => t.section === section).map(t => t.id)] })),
      { label: printLink, translations: translated(l => l.printLink), link: '/tisk/' },
    ],
  })],
});
