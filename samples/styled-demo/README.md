# Styled demo

The files behind `.github/workflows/styled-demo.yml`: one fully styled video of the WPF sample app
(`Glasstake.Direct.SampleApp`), re-shot against its next release (`--v2`) with every edit and the styling kept.

| File | What it is |
|---|---|
| `shotlist.json` | Six steps: launch, type the customer, click Export…, pick PNG, Save, wait for "Saved …". |
| `edits.json` | Anchored edits (A2/A3): step captions (one with its own font, shadow backdrop and fades; one at a free position with its own box color), highlights (one dims the rest), an arrow and number badges that follow their step's element, and a 1.5x zoom on the Export button held for the export step. |
| `style.json` | The look (A1): uses the brand `glasstake-demo` and overrides one value (shadow 60). |
| `cursor.json` | The own cursor (A4): on, scale 1.8, smoothing 60, ripple in #F59E0B. |
| `brands/glasstake-demo.json` | The brand (A3), found through `GLASSTAKE_BRANDS`: a gradient look (16:9, padding, corners, shadow) and the overlay defaults (font, size, colors, box, accent color, dim, fades). |
| `glasstake.json` | The registry for `glasstake check --reshoot` and `glasstake approve`. |
| `check-styling.ps1` | The workflow's check that a version's styling came from the docs folder (reads `<label>/facts.json`). |
| `DemoReport/` | A small console tool (not in `Glasstake.sln`) that paints stills exactly as the export does, writes facts per version, `summary.md` and `contact-sheet.png`, and calls `get_style`/`get_cursor`/`list_zooms` over MCP stdio. |

The workflow copies the shot list files into a "docs repository" folder (`docs-repo/docs/videos/styled-demo` in its
scratch output), outside the shot list store, as a customer's docs repository would hold them; `GLASSTAKE_SHOTLISTS`
points at an empty folder. A take remembers the shot list folder it was filmed from (`shots.json`, `shotListFolder`),
so the look, cursor, brand overlays and zooms are read from there (FIX1). `check-styling.ps1` checks each version's
facts for it, and the workflow checks that the MCP answers name that folder and hold no computed values.

All of these files are what the MCP tools and Studio panels write (`add_caption`, `add_highlight`, `add_arrow`,
`add_badge`, `add_zoom` after review, `set_style`, `set_cursor`); here they are written by hand so CI needs no review
window.
