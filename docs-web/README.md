# Takt / web handbook

This folder contains the sources of the [Takt web handbook](https://takt.rojko.cz/). It is built from the current checkout; neither the build nor the deployment changes the compiler or Mosaic projects.

## Build

On Windows run in this folder:

```bat
build.bat
build.bat public
```

Without an argument (or with the argument `local`) the script builds `dist/` for the root of a web, from which the local IIS reads.
Only `build.bat public` creates `dist-public/` for the public web at the address from the variables `TAKT_DOCS_SITE` and `TAKT_DOCS_BASE`.
The script only builds, it uploads nothing to the public hosting. If dependencies are missing,
it installs them with `npm ci`; after a change of the lockfile run `npm ci` again by hand.
At the end it generates `Takt-handbook.pdf` and `Takt-prirucka.pdf` with an installed Chrome or Edge.
You can give your own path of the browser in `TAKT_DOCS_BROWSER`.


If you start `build.bat` from Salamander or a terminal with administrator rights,
it hands the build over to the ordinary Explorer session and opens a separate console.
In an ordinary terminal it builds directly.

It needs Node.js **22.23.4 or newer** and npm **9.6.5 or newer**. The first time run `npm ci` in this folder
(the dependencies are locked in the lockfile). Then this is enough:

```sh
npm run build
npm run preview
```

Open `http://127.0.0.1:4321/`. Any HTTP server can serve the static output in `dist/`
from the root of its address space, without Node, internet access or an application server. Local
addresses, fonts, diagrams and the Pagefind index are part of the output. `file://` is not supported; for a subdirectory use the procedure below. `npm run dev` serves for work with Markdown; the search
index and the continuous print are created only by a production build.

If you test against a complete checkout in another place, set `TAKT_REPO_ROOT` to its root. In `generated/temata.json`, `revision` gives the HEAD commit of this repository, not a fingerprint of uncommitted changes. Without Git or with unpacked sources the value is `null`.
The default is the root of this repository. Do not put the created redundancy in Git: `public/generated/`
and `dist/` are not sources.

Before a clean build you can run `clean.bat`. It deletes `.astro/`,
`public/generated/`, `dist-public/` and `dist/`, and also the cache `node_modules/.astro/data-store.json`.
It does not touch other files in `node_modules/` or the sources.
`clean.bat public` keeps `dist/`, so the local IIS stays available.
After a full cleanup renew the local web with the command `build.bat local`.

## Languages

The English handbook is the source and has the addresses in the root of the web. The Czech one is in `src/content/docs/cs/` with the same files and its addresses differ only by the prefix `/cs/`, so the language switch leads to the matching chapter. Texts added by scripts (navigation, print, diagnostics catalog) are in `scripts/languages.mjs`.

Examples, syntax diagrams, the grammar and drawn diagrams exist once. Drawn diagrams have English labels, source files of the examples have English comments, and `scripts/cs-texts.json` gives the Czech wording of both. A missing translation stops the build.

`npm run translations:check` is a part of every build. It checks:

- that every English chapter has a Czech one and the other way round,
- the same number and level of headings, the same tables and highlighted blocks,
- identical examples (only comments may differ), diagrams and targets of links including anchors and diagnostic codes,
- that the English chapter has not changed since the last check of the translation.

The last point compares a fingerprint of the title, the description and the text of the English chapter with `translations.json`. The procedure after a change of an English chapter:

1. `npm run translations:check` lists the chapters whose source changed.
2. `git diff` of the English chapter shows what to carry over. Edit the Czech chapter by the [glossary](TRANSLATION-GLOSSARY.md).
3. Read both versions of the changed part and confirm the check: `npm run translations:confirm -- cyklus-for` (the introduction has the name `uvod`).
4. Commit the English chapter, the Czech chapter and `translations.json` together.

A confirmation means that someone compared the meaning of the translation. Do not confirm it just to make the build pass. Code in the text may have translated placeholder names (`<name>` and `<jméno>`); with the variable `TAKT_DOCS_INLINE=1` the check lists the differences to go through by hand.

## Print

For a single chapter press Ctrl+P. For the whole handbook open **Complete handbook for printing** in the navigation
(in Czech **Souvislá příručka k tisku**); a title page with an automatic clickable table of contents is followed by chapters compiled from
the same sources as the web. In Chrome/Edge 131+ you get headers and page numbers from CSS.
Turn off the default headers and footers of the browser in the dialog so that they are not doubled. The table of contents has no printed
numbers of the pages it refers to; links in the PDF stay clickable.

## Verifying the examples

```sh
npm run check:examples
```

In a working copy the command first builds the current Takt compiler (.NET SDK by
`global.json` in the root of the repository); `takt` does not have to be in PATH. To use another build set
`TAKT_CLI` to the path of the executable or `TAKT_DLL` to the path of `takt.dll`
(it needs `dotnet`; it has priority over `TAKT_CLI`). If the source of the compiler is not available
and neither variable is set, the command looks for `takt` in PATH.
It compiles the examples for the F2 target to a separate
temporary folder. For positive cases it requires a successful build and for negative cases the matching
error code. It does not try PLC timing or a run in Mosaic. The example `../examples/handbook/house-lighting/`
also contains an ST counterpart, a map of aliases and run scenarios. `region=` in code blocks
shows a named part of the same complete source; the compilation test builds the whole project.
Inline Takt code uses `verify=full` (a whole source), `verify=body` (the body of a method), `verify=members` (members of a type) or `verify=timing` (time expressions in a prepared program). Snippets with `verify=fragment`, which cannot be compiled alone, do not count in the compilation results. The [instructions for authors](AGENTS.md) describe the available context.

The helper functions for excerpts can be tested separately with the command `node --test scripts/example-source.test.mjs`.
The guide is in the [README of the lighting example](../examples/handbook/house-lighting/README.md). Every build of the web checks the targets
of local links and anchors and rejects links to external runtime styles and scripts.

## Choice of technology

- [Astro Starlight](https://starlight.astro.build/) provides the navigation, the table of contents of a chapter, themes and the search interface.
  [Pagefind](https://pagefind.app/) runs locally. [Expressive Code](https://expressive-code.com/key-features/syntax-highlighting/)
  with Shiki loads the existing TextMate grammar of Takt Workbench, so there is no second dictionary of tokens.
- [MkDocs Material](https://squidfunk.github.io/mkdocs-material/setup/building-for-offline-usage/)
  can do the same kind of offline distribution and has excellent navigation. For this project the direct use of the
  TextMate grammar in Shiki, against the default integration of MkDocs with Pygments, and the easy change of the cover in Starlight decided.
- [Paged.js](https://pagedjs.org/en/about/) was examined for printing. For the chosen extent
  the [native paging of Chromium](https://developer.chrome.com/blog/print-margins) is enough: print CSS
  and one assembled document. We do not add another JS pager.

The build also checks (`scripts/check-interfaces.mjs`) that the chapters about tools list all options of `takt`,
the keys of `.taktproj`, the settings of the VS Code extension, the options of TaktAutomation, the MCP tools and the Home Assistant actions.

A reader starts with **practical guides**, goes on with scenarios in **Takt in practice** and looks for details in the **language reference**.
The guide contains whole examples and how they run; reference fragments belong as close as possible to the matching diagrams.

Instructions for new chapters and machine outputs: [AGENTS.md](AGENTS.md).

## Publishing at your own address

```powershell
$env:TAKT_DOCS_SITE = 'https://example.org'
$env:TAKT_DOCS_BASE = '/takt'
npm run build:public
```

Upload the **contents** of `dist-public/` to the matching directory of the hosting; without `TAKT_DOCS_BASE` to the root of the web. This
variant keeps the public addresses of the chapters and automatically sets links, CSS,
Pagefind and print for this path. `npm run build` still creates `dist/` for
the root of a web (the local IIS or your own subdomain). Run the two builds one after the other,
because they share a working directory with generated contents.

The machine index of topics `generated/temata.json` refers to
the complete source of the chapters in `.txt` files with Markdown; they also work on a shared IIS
that may not serve `.md`. The original `.md` outputs stay for compatibility.

## Offline handbook in the distribution

After `npm ci` you can run `node scripts/prepare.mjs --offline <new-folder> [en|cs]` from the directory `docs-web`; without a language it creates the English one. The parent folder must exist, the target must not. The result is the table of contents of the handbook in the file `README.md`, chapters with the examples inserted, SVG diagrams, files of the examples and machine indexes with local paths. The command checks the targets of links to files, not anchors in individual chapters. It does not change the output of the local IIS and does not need Chromium. In the index `temata.json`, `revision` gives the HEAD commit. The separate field `workingTreeDirty` says whether there was a difference from HEAD anywhere in the repository during the generation, including new files that are not ignored. An unavailable value is `null`. The script `TaktCompiler/tools/Make-Dist.ps1` runs it for every distribution package.
