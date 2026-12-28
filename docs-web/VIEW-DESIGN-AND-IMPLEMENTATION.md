# Proposal: three views of a language construct

State: a basis for a later stage, not a change of the handbook or the compiler.

## What the reader should get

The known address of a chapter will have a switch **Text description | Syntax diagram | Implementation**. The introduction and the shortest example stay visible in all views. The switch chooses the depth of the view of the same topic, not another variant of the language.

| View | Contents |
| --- | --- |
| Text description | The meaning of the construct, rules, examples, diagnostics and consequences that matter to the author of a program. |
| Syntax diagram | The complete notation in the extent of the topic, including branches and connected rules. Only a necessary legend or a link to it completes the diagram, not a second explanation of the semantics. |
| Implementation | The conversion of one concrete example from the source through meaning and IR to xPRO, if there is something to explain at that level. The storage of state, the order of evaluation, the generated instructions and differences of target profiles belong here. |

## How to connect the handbook

- Keep the existing chapters in Markdown and their `slug` and anchors. `src/content.config.ts` extends the Starlight schema and `scripts/project.mjs` already reads the metadata for the web, the print and the machine index. Start with an optional item `views`, for example `views: { syntax: [syntax], implementation: [implementation-of-the-construct] }`. The values are anchors of existing sections; unmarked sections belong to the text description. With a missing or duplicate anchor the preparation of the build should report an error.
- Do not mix the contents with MDX components and do not generate three copies of a chapter. Add a small change of the tree of the rendered Markdown that assigns sections to views by explicitly marked headings, and one shared component for the controls. `astro.config.mjs` already connects changes of Markdown and its own component of the introduction. Verify the concrete extension point of Starlight on a prototype against the pinned version; do not change generated files in `node_modules`.
- `scripts/prepare.mjs` already generates SVG from `Takt.ebnf` and optionally `syntax/<slug>.ebnf`. Use the same SVG in the syntax view. If the syntax is in several parts of the page, mark them explicitly; do not guess them by the word “Syntax” in a heading.
- Write the first implementation section directly in the pilot chapter. Keep a longer general explanation in the part **Implementation** and link to it from the view, for example to [xPRO generation](src/content/docs/implementace/generovani-xpro.md). The existing frontmatter `implementation` stays a list of articles in this part, not copies of their contents. Deal with a division into separate source files only when the pilot shows a real problem with the length or with several places of use.
- The controls should work without a new dependency and without another HTTP request. The default HTML contains the whole chapter; without JavaScript it stays readable and links work. Only in the browser are inactive sections hidden. A direct link to a subheading opens its view; a link with a chosen view can use `?view=syntax#syntax`. Test the return with the Back button, the keyboard and a phone too. If a section is hidden, no dead item may remain for it in the local table of contents of Starlight.
- For printing show all views in a stable order without the controls. `scripts/book.mjs` reads the generated contents of `.sl-markdown-content` and rewrites anchors; the default static HTML must therefore not have any section taken out by the attribute `hidden`. Keep the complete machine Markdown and the links under both bases of the web (the local `/` and the public `/Takt/`).

## How to write the Implementation part

Each example should connect one concrete notation with the matching output. The explanation should not copy whole modules or list which tests were done when. Rules of the language stay in the description; technologically important details belong in the implementation.

| Layer | What to write about the construct | Where to start in the TaktCompiler repository |
| --- | --- | --- |
| Syntax and AST | Only if a difference between similar notations or contextual words matters. | `Takt.g4`, `src/Takt.Syntax/Parsing/AstBuilder.cs` and the related partial files. |
| Binding and types | How the compiler determines the type, writability, bindings and the needed state. | `src/Takt.Compiler/Binding/`, for example `SemanticAnalyzer.Reactive.cs`. |
| IR | Which steps come before others, what is computed once and which branches are skipped. | `src/Takt.Compiler/IR/`, for example `FunctionLowering.Reactive.cs`; the output of `takt dump-ir`. |
| xPRO | A short excerpt of real generated code and its relation to concrete lines in Takt. | `src/Takt.Backend.XPro/XProBackend.cs`, `XProEmitter*.cs`; the main output `.mos` and possibly `.layout.json`. |

For generated excerpts use small source files, ideally existing examples or excerpts with `region=`. For each output record the relative path of the source, the profile, the options and the revision of the compiler. `prepare.mjs` now uses a fixed revision of the handbook; that alone is not proof of the origin of an example output. The pilot can generate examples with a separate .NET CLI command and keep short excerpts as renewable artifacts; an ordinary build of the documentation should still work without .NET. Do not change the code just to make an excerpt selectable. If we shorten a listing, mark the omitted lines visibly. Make the whole `.mos` available as an addition, not as the default contents. When converting to web text respect Windows‑1250 in outputs for Mosaic.

## Pilot: Time signals and sequences

Start with a single construct: `(pulse(…) then delay(…)) triggered rising(request) until stop`, and compare `bool` and `signal` with it only where the stored and the read states differ. Keep the explanation already agreed and its headings. A proposed outline of the implementation view:

1. Binding: what the type of the value is and where the state of one declaration is created; why reading `Active` and `Completed` does not perform a step of the sequence.
2. IR: capturing the moment, updating the current phase, start and cancellation. Explain where the priority of `until` over a simultaneous trigger can be seen.
3. xPRO for F2: show a concrete read of the system time, one transition of a phase and the write of the output. Do not write out the whole process or repeated reads of the other states.

**Feasibility check.** On the existing example `examples/handbook/house-lighting/TimedSequence.takt` both commands passed from `TaktCompiler/` without Mosaic and without a PLC:

```sh
takt dump-ir examples/handbook/house-lighting/TimedSequence.takt --target F2
takt build examples/handbook/house-lighting/TimedSequence.takt --target F2 --name TimedSequence -o out
```

The output had 231 lines of IR and 460 lines of xPRO. In the xPRO there is a read of `%SL52`, the entry P0 and the static initialization in P58. This example uses an output of type `bool` and is longer on purpose; for the handbook itself a shorter example of its own is better, in which the difference of `signal` stands out too. Line numbers are not a stable interface for automatic excerpts.

## When to consider the pilot done

1. Three views, direct links, the table of contents, going back in the browser, the keyboard and a mode without JavaScript work on one chapter.
2. The local and the public build, the links from the machine index and the printed handbook pass. The original anchors are available and no view disappears in print.
3. The IR and xPRO excerpts can be renewed from the stated example by one reproducible procedure. Neither the compiler nor the PLC profile should change because of them.
4. Only after the pilot is assessed consider another, stateless topic (for example narrowing in a conversion). Only then decide which constructs need an implementation view of their own. For chapters without contents do not show the controls or go directly to a related topic; do not show an empty tab.
