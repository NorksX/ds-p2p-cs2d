# Thesis draft (English, 40 pages: 3 front matter + 37 numbered)

- `thesis-draft.docx`: the draft, laid out like the FCSE LaTeX template. It needs the **CMU Serif** and **CMU Typewriter Text** fonts installed, or Word substitutes another font and the layout shifts.
- `thesis-draft.pdf`: the same document exported by Word, for previewing.
- `diagrams/`: every figure as an editable `.drawio` file plus the exported `.png`.

Placeholders are highlighted in yellow or drawn as grey dashed boxes:
- names and the date on the title page;
- unmeasured results, such as `[XX ms]` and `[N]`;
- screenshots, each drawn as a box at the size it would have in print.

## Rebuild
```
python tools/gen_diagrams.py diagrams                 # regenerate .drawio files
powershell -File tools/export_diagrams.ps1            # .drawio -> .png (draw.io desktop)
NODE_PATH=<folder with node_modules/docx> node tools/build_docx.js
powershell -File tools/finalize.ps1                   # Word: fill in TOC, save, export PDF
```
- The text is in `tools/content.js` (markup is described at the top of that file).
- The layout is in `tools/build_docx.js`.
- Figure, table and listing numbers, as well as references, are assigned automatically.
