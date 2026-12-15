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
| `DemoReport/` | A small console tool (not in `Glasstake.sln`) that paints stills exactly as the export does, writes facts per version, `summary.md` and `contact-sheet.png`, and calls `get_style`/`get_cursor`/`list_zooms` over MCP stdio. |

The workflow copies the shot list files to `GLASSTAKE_SHOTLISTS/styled-demo` (scratch): the look, cursor and zooms of a
filmed video are looked up with its shot list by name, so the shot list folder must sit in the shot list store.

All of these files are what the MCP tools and Studio panels write (`add_caption`, `add_highlight`, `add_arrow`,
`add_badge`, `add_zoom` after review, `set_style`, `set_cursor`); here they are written by hand so CI needs no review
window.
