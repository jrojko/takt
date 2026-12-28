# Editing the Takt web handbook

- Topics are valid Markdown with YAML metadata in `src/content/docs/`. The source is English,
  the Czech translation is a file of the same name under `src/content/docs/cs/`.
  The folder decides the group in the left navigation; `sidebar.order` is the order in the group.
- Change an English chapter and its translation together. The metadata of a Czech chapter have only `title`, `slug` (`cs/` and the slug of the source),
  `description` and possibly `tableOfContents`; the rest comes from the English one. Its links start with `/cs/`, diagrams with `/generated/cs/`.
  Translate by the [glossary](TRANSLATION-GLOSSARY.md) and confirm the translation after you compare both texts: [procedure](README.md#languages).
- `slug` is a **permanent identifier and the URL**. Choose it once, for example `cyklus-for`;
  do not change it when you rename a heading or move the file. Link to `/cyklus-for/`,
  not to the file name. Missing optional relations are not an error.
- Use `grammars` for names of existing rules in `Takt.ebnf`, `diagnostics` for TK codes,
  `related` and `implementation` for stable slugs, `sources` for paths from the root of the repository.
  Important links must be usable for a reader in the text too, not only in the metadata.
- `praxe/` teaches on a continuous scenario: the problem, the reason for the choice, the program, how it runs and what to try.
  Look for ideas in the Reason sections of `../TaktCompiler/docs/language-constructs/`.
- `reference/` serves to look up exact syntax and semantics. Next to a diagram show a short
  fragment of the drawn notation (it need not be a whole program). Do not copy full scenarios to the reference,
  link to the guide. Keep edge cases and diagnostics.
  Describe the behaviour, conditions and limits of the language or the target, not the course of editorial
  checking. Test results and data about their coverage belong in test records, not in the text of the
  handbook. Keep concrete differences between platforms or between a simulator and a PLC.
  For each member show the whole notation first: for example `byte.MaxValue` (a constant of the type),
  `reading.IsFinite` (a property of the value) or `table.GetLength(1)` (a call).
  Say what is really returned or changed; the wording “the type has X” is not enough.
  Do not hide new keywords, built-in functions and other named elements in running text
  where they are primarily explained. Put them directly in the heading, or use a clear table
  with a row of its own for each notation, even if the section has only one.
  Place diagrams after a brief explanation and a short example, before the detailed text.
  Show all forms of the construct; a partial rule is useful only as a part of a
  labelled whole. Draw non-trivial boxes in a following named diagram;
  if it is in another chapter, link directly to its section with diagrams. Do not use one general box
  for two branches with different rules if the difference in notation stops being visible.
  Prefer rules from Takt.ebnf; if the general grammar is too wide for a reader,
  you can add reader rules to `syntax/<slug>.ebnf` without touching the grammar of the compiler.
  Mark real examples with the language `takt`; placeholder names belong in a diagram, not in an example.
  When you describe individual arguments, use the same names as in the diagram or example
  and mark them as code, for example “The argument `count` is an integer constant”.
  Write names of rules and descriptions of nonterminals in diagrams in English; keep terminals
  exactly as in Takt. Give the caption as the title of the image in the language of the chapter, for example
  `![Text description](/generated/syntax/forStmt.svg "The for loop")`; the build adds the name of the rule to the header of the SVG, so “The for loop (forStmt)”.
  Check that the rule is in `grammars`.
- For whole existing examples use an empty Markdown code fence with the info string
  `takt source=examples/01-toggle/Toggle.takt`. The named file remains the source
  of the example. To show a part of a complete source you can add `region=name`
  and mark it in the source with a pair of comments `// #region name` and `// #endregion name`
  (in ST `(* #region name *)`, `(* #endregion name *)`). The compilation check always builds the complete
  source or project, not the excerpt; all regions are checked and the same Takt source is built for them once.
  State the context of inline Takt examples: `verify=full` for a whole source, `verify=body` for the body of a method,
  `verify=members` for members of a type or `verify=timing` for time expressions in a `Takt` method
  with the variables `bool request, stop, enabled, waiting, input, lamp;` and `time startedAt;`.
  For an intentional error add `expect=TKNNNN`. Mark only a snippet that makes no sense to compile without more context
  with `verify=fragment`. Do not combine it with `source=` or `expect=`. Do not use MDX or Astro components in chapters.
- Use `:::caution[Title]` to point out a concrete trap that can change the behaviour of a program.
  Give the observable result and what to do instead; do not repeat the same text next to it.
- Add abbreviations and formats to `zacatek/zkratky.md`. The first sentence under the heading of an entry
  serves as a hint at every occurrence in ordinary text. Code, headings and existing links do not change.
  Sort the entries alphabetically in each category. In English an abbreviation is matched exactly as written (`RUN`, not “run”).
- Put a diagnostic right after its concrete cause: `… (error [TK2004](/diagnostika-taktu/#tk2004)).`,
  in Czech `… (chyba [TK2004](/cs/diagnostika-taktu/#tk2004)).` For a warning write `warning` and `varování`. Do not list bare codes, ranges of codes or lists without a cause.
  Each code has its own link; use a local anchor in the catalog. A message in a sample of compiler
  output, a heading of the catalog and metadata are not links in prose. The build checks the form,
  the severity and the target. Do not copy the English template and the severity
  from the sources to Markdown. `prepare.mjs` gets them from the C# descriptors
  and stops the build when a TK code is missing. Both the Czech and the English explanation are maintained by hand.
- Without a browser: read the files in `src/content/docs/` and the linked examples directly. The finished
  web offers `/generated/temata.json` with the relations and URLs of complete Markdown files in which
  the inserted examples are already expanded (on the hosting as plain text `.txt`). `/generated/diagnostiky.json` contains codes and templates.
- Check a change with `npm run build`, `npm run build:public` and, where available, `npm run check:examples`.
  Change the compiler, its grammar and Takt Workbench only within a separate task.
