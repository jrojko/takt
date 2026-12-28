# Format of web overviews `*.webview.json`

An older way of connecting a page written by hand: the compiler packs states into words, assigns command codes and writes a description for the page. New projects should use the [common export](export-catalog.md), which confirms commands. The reasons are in [D-041](design-decisions.md#d-041-web-overviews-webviews), a whole example in [06-web-view](../../examples/06-web-view/README.md).

A project lists the description in `"webViews": ["web/ground-floor.webview.json"]`.

| Key | Meaning |
| --- | --- |
| `name` | name of the published structure and of the file `<name>.web.json` |
| `command` | name of the command channel of type `UINT` |
| `groups[].name`, `.kind` | name of a group and its kind |
| `groups[].commandBase` | base of the command codes, required for `lights` and `commands` |
| `groups[].commandMember` | for `commands` the integer member the command is written to |
| `items[].symbol` | `IO.<alias>`, a global, or a path from the program with constant indexes |
| `items[].state`, `.field` | for `commands` the symbol of the state and the name of its field |
| `ui` | any data for the page, the compiler only copies them |

| Kind | Field | Commands |
| --- | --- | --- |
| `bits` | `UDINT`, bit n is the n-th item; after every 32 items another field with the suffix 2, 3 … | – |
| `lights` | the same as `bits` | on `base + n × 16 + 1`, off `+ 2`, n from 1 |
| `commands` | an optional state field | `base + n × 16 + 0…15`, the last part is written to the member |
| `field` | the value of a scalar without a change | – |

A command is performed before `Takt()` and the channel is cleared; states are packed after `Takt()` and ST programs. `<name>.web.json` contains fields, bits, codes and `revision` (D-039). It has no addresses, the page finds them in `.pub`.

TK5012 reports errors of the description, TK0100 errors of the JSON itself.

**Limits:** two quick commands can overwrite each other, because the channel has neither a sequence number nor a confirmation. The group `commands` targets only Takt instances, not members of globals or ST blocks.
