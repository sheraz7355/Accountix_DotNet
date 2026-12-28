# How the interface is put together

Load order in every page head: `app.css` (the old base), `ui.css` (tokens, base components, light/dark/print),
`ux.css` (phone parts and motion), the page's own `<style>`, then **`sheet.css` last** (the layout every page shares).
Scripts: `js/ux.js` on every page, `js/grid.js` for line grids. The heads are `_AppShell.cshtml` and the two
`_V2Head.cshtml` (Platform, SuperAdmin).

## The look
Ink on white, ruled like a ledger, one quiet green. It should read as the company's own stationery, not as a set of cards.

- **Colour is a token.** Buttons are ink. `--v2-accent` (`#1F6556`) marks where you are and what has focus. Green, red and
  amber text is for money and status only. Modules do not have colours of their own.
- **One filled button** for what the page is for (`.btn-primary`); the rest are outlined. Delete inside a row is plain red text.
- **One family (Inter), radii of 5–6px, no shadows.** Figures are tabular and right-aligned.
- **Icons** come from `Icons.Svg("name")`, not emoji or entities.
- **Motion answers an action.** Nothing moves by itself, and nothing moves under reduced motion.
- **No `alert`, and `confirm()` only as `return confirm(...)`** in a click or submit handler: `ux.js` shows it in the page.
  For anything asynchronous call `axAsk(text, button)`, which resolves to true or false.

## Page kinds
| Kind | Markup | Rules |
|---|---|---|
| Document (invoice, order, return, voucher) | `.pg-h` (back link, steps), one `.sheet`, `.doc-bar` | the name and the amount head the paper (`grid.js` moves them there); party left, `.cells` right as "label: box"; an invoice has Items and Delivery tabs; open rows, notes left, plain totals right under one rule; the buttons are one bar that stays at the foot |
| Record form (product, party, asset, settings) | `form.card.form-sheet` > `.fs` sections | section name and help on the left, fields in `.fg` (12 columns: `.w3 .w4 .w8 .w12`, half by default) on the right, buttons in the bar below |
| List | one frame | filters in one row with the "New" button, then the table; `tr[data-href]` opens the row |
| Dashboard | ruled strip of figures, then `.dash-2` of `.cc` boxes | `.cc-list` for a table inside a box, `.hb` for bars of one measure |
| Report | filter row, then the statement page | account codes give way to the figures on a phone |

The hub (`/dashboard/`) is one large button per module with its count to approve, then the year's sales and purchases, the jobs you can start, and what waits for approval. Deeper pages are left to the finder and each module's menu.

## Charts
`_MonthColumns.cshtml` with a `MonthColumns` model draws columns by month: one axis, two series at most, a card on hover and
focus, and the figures as a table under it. Series colours are `--cc-0` and `--cc-1` (checked for colour-blind readers in light
and dark; check again before changing them). Text is never in a series colour.

## Paper: printing, PDF and Excel
**One document** (invoice, order, credit or debit note, voucher, stock voucher) is a `PrintDoc` (`Core/Shared/PrintDoc.cs`), filled
once by the module that owns it. `PaperHtml` + `paper.css` draw the page, `IDocumentExport` (Finance) the PDF and the workbook, so
the three cannot disagree. A new document needs a method returning a `PrintDoc` and two routes:
- `/{id}/print` → `View("PrintPreview", PrintPreview.Of(doc, exportUrl, backUrl))`
- `/{id}/export?fmt=pdf|excel` → `IDocumentExport.Export`; any other format is a 404.

Totals always add up to the document's total: an amount without a line of its own is named, never dropped (`PaperTotals.Of`).
Letterhead, design and accent come from Settings → Invoice Templates (`Letterheads`), whose preview is the printed page itself.
A template with its own HTML keeps it on the page; its PDF and Excel use the standard layout.

**One report** is a `ReportTable`, exported by `IReportExport`. Its Print button (`data-print`) opens the PDF link beside it with
`inline=1`, so paper has every column, page numbers and the totals once. The PDF is upright when the columns fit, else on its side;
the table always runs margin to margin. Paper is ink on white and light greys; red only for a loss.
Tests: `Accountix.E2E/Modules/PrintTests.cs` (every document and report, every format), `PrintDocTests`, `DocumentExportTests`.

## What `grid.js` does for line grids
It works on `#itemsBody` (invoices, orders, returns), `#entriesBody` (vouchers) and `#items-body` (stock vouchers).

- Blank ruled rows under the last line, on wider screens: press one and it becomes a line. They are not in the form and are never saved.
- Rows copied from Excel or Sheets paste in as lines on `#itemsBody`: code, description, quantity, rate.
- The document's total is repeated large at the head of the paper.
- On stock vouchers Enter goes to the next box, and from the last box to a new line.

## What `ux.js` does without the page asking
| Part | From | Opt out |
|---|---|---|
| Phone bar, section tabs, plus button | `<template id="ux-phone">` in the shell; jobs and thumb links in `Shortcuts.cs` | a page with its own pinned bar (`.pg-a .ab`, `.vactions`) hides them |
| Finder (Ctrl/Cmd+K) | `GET /ui/finder`: the person's own menu and create rights | - |
| Aligned figures and dates in tables | the column's own content | - |
| Tables as lists, 640px and below | the table's own headings; needs one heading row and no inputs | `data-no-list` on the table or around it |
| Save bar that stays in reach on long phone forms | the form's only submit button's box | more than one submit button |
| Busy mark on the pressed button, line across the top | real navigations; not downloads (`format=`, `export`, ...) | - |

A new job for the plus button and the finder is one line in `Shortcuts.cs`, with the menu page it belongs to and its section right.
Tests: `Accountix.E2E/Shell/UxTests.cs`, `Accountix.E2E/Modules/InvoicingTests.cs` (grids), `Accountix.Tests/FinderTests.cs`.
