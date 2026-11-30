# FBR Digital Invoicing

Rebuilt on PRAL's **DI API v1.12** (30 Nov 2026). The module ported from Python used hosts, a payload and answers that
do not exist at FBR; its parity tests and golden fixtures went with it (git history has them).

## How it works

1. **Select Invoices** (`/fbr/select/`): approved sales invoices not in the FBR list. Ticked ones are added to the list.
   Nothing is sent.
2. **FBR Invoices** (`/fbr/invoices/`): the chosen invoices. Tick and Validate, Upload, or Remove. Ticked invoices go
   one after the other with a progress bar; stopping leaves the rest untouched.
3. **Uploaded = locked.** Save, Unapprove and Delete of the sales invoice are refused (`FbrLock` in Core, asked by
   Invoicing under the invoice's row lock).
4. **Cancelled on IRIS**: after cancelling on the IRIS portal the user types the FBR number and the reason; after 72 hours
   the Commissioner's approval reference too (STGO 01 of 2026). The invoice can then be unapproved, edited or deleted.
   The document and its history stay (the invoice link becomes null on delete). Approved again, it can be selected anew.

The DI API has no cancel or status call: **the recorded cancellation is the user's statement, not checked with FBR.**

| Status | Meaning | Sales invoice |
|---|---|---|
| ready / valid / invalid | in the list, not at FBR | free |
| uploading | the call is running | locked |
| unconfirmed ("Check on IRIS") | no readable answer: FBR may have it | locked until settled |
| uploaded | FBR gave a number | locked |
| cancelled | cancellation on IRIS recorded | free |

## Dates

FBR's invoice is made by the upload, not by the sales invoice: it is sent with the company's date of the upload
(`fbr_documents.fbr_date` keeps date and time; FBR's own time stamp is `fbr_dated`, printed under the invoice). The sales invoice
keeps its date in the books. The API takes a date only. Closings, the CSV, the tax period on the FBR print, debit notes' 180 days
and the dashboard's month go by `fbr_date`. A sales invoice of another month gives a warning: its tax then falls in different
months in the books and at FBR. Owner's decision, 30 Nov 2026; an ordinary invoice has no FBR date until it is uploaded.

**Issued offline** (rule 150XC) is an option for real outages: on the invoice, or for ticked ones, with the moment (company time, not
in the future, not before the sales invoice's date) and a reason. Such an invoice is sent with its offline date, prints "ISSUED IN
OFFLINE MODE" before and after the upload, and has its own list tab, closing column and CSV columns. The mark is fixed once FBR has the
invoice. DI API v1.12 has **no offline field**: FBR sees only the earlier invoice date against its own time stamp. Should PRAL publish
one, it goes into `FbrPayload`.

Without a connection an upload is tried once more; then the remaining ticked invoices are left as they were.

## Sending (`Services/FbrDocuments.cs`)

- Lock order: sales invoice, then document (Invoicing's order).
- Upload commits `uploading` **before** the call and holds no lock during it. The result is written whatever the browser does.
- Answers are read by content (`FbrVerdict`): a refusal is also HTTP 200, and an item refusal has header code "00".
- Never reached FBR (DNS, connect, TLS): back to ready. Timeout, broken connection, 5xx, unreadable answer: **unconfirmed**,
  never sent again until someone looked on IRIS. `uploading` for over 2 minutes (process died) can be settled the same way.
- Every call is one row in `fbr_invoice_records` (request, answer, HTTP status, SHA-256). Nothing deletes them.
- Sandbox uploads lock too, and can be reset.

## Payload (`Services/FbrPayload.cs`)

- Decimal. Each line's tax base is its net value plus its share of taxable charges (Invoicing's LineTaxBases rules), footed to
  the invoice's own base; tax is base × rate. A difference from the books over 1.00 is an error, a smaller one a warning.
- `salesTaxWithheldAtSource` is 0 unless set on the line: the app's withholding is income tax.
- Buyer details: `fbr_buyer_profiles`; item details: `fbr_product_profiles`; per-line overrides: `fbr_document_lines` (dropped
  when the line's product changes).
- Checks before sending mirror FBR's error codes (registration numbers, province, HS form, UOM, SRO, 3rd Schedule, withheld tax,
  self-invoicing, debit note reference / reason / 180 days).
- **Units**: the books and the company's own invoices use the product's unit (`inv_products.unit`, e.g. KG). FBR gets the
  product's HS code, that code's unit and the **converted** quantity (`FbrUnits.Factor`): KG / MT / Gram and Dozen / pieces
  by themselves, anything else from the conversion entered on the product ("1 KG = 0.125 Square Metre"). Without one the
  upload is refused; a quantity is never just relabelled. A conversion counts only for the two units it was entered for.
- `scenarioId` goes to the sandbox only; chosen from sale type and buyer unless set.

## HS codes

`/inventory/hs-codes/` (Inventory > HS Codes, next to Units, rights of `products`): code, description, FBR unit. A code used by
products cannot be deleted, only switched off. The product form picks the code, which fills the HS unit; another unit can be
given for one product. FBR > Items does the same for many products at once. The code is kept once, on the product
(`inv_products.hs_code`). Excel import and the batch editor set the code; its unit comes from the list.

## Pages and rights (section `fbr_dashboard`)

| Page | Right |
|---|---|
| Dashboard, all lists, detail, print, reports, CSV, log, lookups | view |
| Select | create |
| Validate, edit FBR details, mark issued offline, buyers, items, credit notes | edit |
| Upload, settle | approve |
| Remove, record cancellation, reset sandbox upload | delete |
| Settings, test connection, fetch lists | admin + `fbr_settings` |

Credit Notes lists approved sales returns of uploaded invoices; the API takes none, so their IRIS numbers are recorded.
Reports: day / week / month closings by date at FBR. Tokens are encrypted with the Data Protection keys; losing the keys
means entering them again. A pre-0019 plain token still works and is encrypted on the next save.

## Print

`IInvoicePrintBlock` adds the Digital Invoicing logo, QR code (version 2, 25×25, level M, `FbrQr.cs`) and FBR number under the
company's own invoice template, in bulk prints too (one query). `/fbr/invoices/{id}/print` is the full tax invoice from what
was sent. QR size is a setting: 1 inch (API specification) by default; rule 150R(13) says 7 mm.

## Schema

Migration `0021_fbr_upload_date`: `fbr_date`.
Migration `0020_hs_codes`: the list (seeded with the codes products use, units to be filled in) and the conversion columns.
Migration `0019_fbr_digital_invoicing`. Successful submissions of the old screen become `uploaded` documents, so they stay locked.

## Not verified / not done

- No call was made to the real gateway or sandbox: needs the company's token and a whitelisted IP.
- Debit note `reason` / `reasonRemarks` field names: error codes 0027/0028 ask for them, the specification's sample omits them.
- Whether FBR accepts reporting a supply under the upload's date when it was made in an earlier month (tax period).
- The automatic unit conversions and the unit names are this app's; FBR's list (Settings, fetch lists) is the authority.
- The buyer checks (`statl`, `Get_Reg_Type`): the specification says GET with a body; POST is tried when refused.
- SRO 1666(I)/2026 (FED fields): official text not obtained. Digital signature: no mechanism in the API, none implemented.

## Tests

`tests/Accountix.Fbr.Tests` (`ACCOUNTIX_TEST_DB=fbr`): payload, answers, workflow, rights, six-at-once races, speed.
`tests/Accountix.Invoicing.Tests/FbrLockTests.cs`: the lock through Invoicing, upload vs unapprove race, payload vs posted tax.
`tests/Accountix.E2E/Modules/FbrTests.cs`: the flow in the browser; `FakeFbrHandler` stands in for FBR in every browser test.
