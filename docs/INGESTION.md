# Secure financial data ingestion

## UBL-TR invoice XML

LedgerLens supports one invoice in the UBL Invoice 2.1 namespace with `UBLVersionID=2.1`, `CustomizationID=TR1.2`, `ProfileID=TEMELFATURA`, `InvoiceTypeCode=SATIS`, and `DocumentCurrencyCode=TRY`. In the GİB 1.2.1 distribution, the basic invoice uses the customization value `TR1.2`.

The parser reads the invoice number, nonempty UUID, issue date, unambiguous optional `PaymentMeans/PaymentDueDate`, one VKN or TCKN per party, `LegalMonetaryTotal/PayableAmount`, and each `InvoiceLine/ID` and `LineExtensionAmount`. Party keys retain the identifier scheme. Amount elements require `currencyID=TRY`. The payable amount must be positive, and line extension amounts may be zero. Taxes, charges, allowances, or rounding can change the payable amount independently of the lines. A discrepancy between the payable amount and the sum of the lines is permitted. Scope is limited to the documented fields. Signature, tax, and GİB compliance validation are outside this profile.

The verified GİB sources are [the e-Fatura technical page](https://ebelge.gib.gov.tr/efaturamevzuat.html), [the UBL-TR 1.2.1 distribution](https://ebelge.gib.gov.tr/dosyalar/kilavuzlar/UBL-TR1.2.1_Paketi.zip) and [its guides archive](https://ebelge.gib.gov.tr/dosyalar/kilavuzlar/UBLTR_1.2.1_Kilavuzlar.zip). The distribution contains `xsdrt/maindoc/UBL-Invoice-2.1.xsd` and `xml/TemelFaturaOrnegi.xml`. The guide is *UBL-TR Fatura - V 1.0*. Archive SHA-256 values verified on 2026-11-29 were `cb583941b8a8a239c59902c6bc455c0f75d48f2bb81d7d3fbe1ae827f981f7db` and `0f7c720da5d9f0e9d25ef929f03d1ecd04871bda924ecb1a6b71b5e8fba0710a` respectively.

XML resolves elements by namespace. The reader prohibits DTDs, disables external resolution, and does not apply schemas or stylesheets. XML limits cover bytes, expanded characters, 32 levels of nesting, 32 attributes per node, 60,000 reader nodes, and 2,000 line items. The API uses stable validation messages without echoing parser exceptions.

## Bank statement CSV v1

Files use UTF-8 with an optional BOM, semicolons, and standard CSV quoting. Header names and order are case-sensitive.

```text
AccountId;TransactionId;BookingDate;Amount;Currency;Reference;CounterpartyId;Description
```

The first six columns are required. `CounterpartyId` and `Description` can be omitted independently. Empty optional cells and an empty reference are valid. All rows must use the header's column count. Row numbers are logical CSV record numbers including the header. The parser caps each field at 4,096 characters and each file at 10,000 data rows. Every account must match a registered account key in the selected bank source and organization. The selected source applies to the whole file.

Booking dates are exactly `dd.MM.yyyy` or `yyyy-MM-dd`. Monetary values support signs and Turkish decimal commas. Examples include `1200`, `1200,5`, `1.200,50`, and `-0,01`. Dot grouping requires an explicit decimal comma to avoid ambiguity. For example, `1.200` is rejected. Positive amounts are incoming and negative amounts outgoing. Zero transactions are rejected. The source uses only TRY and preserves the original amount lexeme and text. The XML format uses invariant decimal syntax with a period decimal separator and no grouping.

Both formats reject missing amounts, monetary overflow, and any nonzero precision below a kuruş. CSV accepts up to two fractional digits. XML values may have trailing fractional zeros. Record APIs return monetary minor units as strings for exact browser rendering.

## Workflow and retention

A Finance Analyst uploads a raw request body with the chosen format, supported media type, and CSRF header. The server checks bytes and detects the supported structure by parsing. File names do not participate in storage, matching, or download paths. The limit is 5 MiB for both formats. The server returns accepted, rejected, duplicate, and conflict counts and per-record details.

Only confirmable uploads create a private preview. Previews are bound to the user and organization, expire after 24 hours, and allow at most ten active entries per user per organization. Upload parsing allows two concurrent uploads per user. Expired unconfirmed payloads are removed during periodic cleanup every 15 minutes and opportunistically when the same user creates a preview. A confirmed preview drops its payload and retains a small receipt for retries.

Confirmation takes an organization transaction lock, rechecks the user's role, locks the owned preview, and reparses and reassesses it. A conflict or invalid row prevents the entire commit. The same transaction writes normalized records, the original file, the receipt, and the audit event. Database constraints enforce organization, source, currency, and identity boundaries independently. Confirmed originals reside in an append-only database table. The source records point to the batch and to an XML path or CSV row. Originals are downloaded by generated batch identifier after organization and financial read-role checks. Download responses use attachment disposition. Local confirmed originals and receipts remain available until the synthetic database is retired.

A file hash identifies the exact uploaded bytes within organization and source. An identical file reuses its existing batch. A different file can contain identical records and creates its own evidence batch with only the new records, if any. Invoice identity uses organization UUID and the scoped source, issuer, and reference. Bank identity uses organization, registered account, and transaction ID. The comparator uses normalized supported fields. Monetary notation, XML prefix changes, or line ordering alone do not create a conflict. Different supported values under the same identity are conflicts. Equal dates, values, descriptions, and references are valid for distinct transaction identifiers.

M5 retains the first relevant rejected identity conflict per accepted financial record as scoped evidence. The record carries the upload digest, row, reported amount and observation time. The rejected payload is not an accepted source document and does not produce an import batch or balances. Conflicts within an upload without any accepted source identity remain in the import report. A new persisted conflict and its audit event advance the financial revision because automatic eligibility may change. See [investigation classification](INVESTIGATIONS.md#discrepancies-and-recurrence).

## Synthetic fixtures

Generate deterministic demo files with Python from the repository root.

```sh
python3 tools/generate_import_fixtures.py --seed 42 --output /tmp/ledgerlens-fixtures
```

Register source `demo-bank` and bank account key `synthetic-try` as an Administrator. Use a Finance Analyst session for upload and confirmation. See the [README](DEVELOPMENT.md#try-financial-ingestion) for provisioning and verification. The [independent expected results](../tests/fixtures/imports/expected.json) define the fixture import outcomes. Run `python3 tests/smoke/imports.py` against disposable local Compose to verify them through the actual application. Add `--browser` after installing the local Playwright Chromium shell.

## Synthetic marketplace CSV v1

Choose `marketplace-csv-v1` and send `text/csv`. The existing preview and confirmation workflow retains the original bytes, source hash, batch and row, as well as the original lexical values. The format uses UTF-8, semicolons, ISO dates and TRY amounts with a decimal comma. Marketplace, merchant and source record keys accept up to 48 ASCII letters, digits, underscores or hyphens. The normalized identity is organization, marketplace, merchant, type and ID. Conflicting known identities are rejected and audited. The usual 5 MiB and 10,000-row limits apply.

```text
Type;Marketplace;Merchant;Id;OrderId;SettlementId;EventDate;BookingDate;Currency;Amount;Gross;Commission;ProcessingFee;TransactionFee;Refund;OtherDeduction;RefundMode;BankSource;BankAccount;SourceReference
```

| Type | Required fields in addition to type, marketplace, merchant, ID, event date, TRY and source reference |
|---|---|
| Order | Settlement ID and positive gross in `Amount`. The event date is the sale date. |
| Settlement | Signed net in `Amount`, the six separately reported nonnegative components, and registered bank source and account keys. Booking date is optional and cannot precede settlement date. |
| Refund | Original order ID, positive amount and mode. `Settlement` requires the target settlement ID. `Cash` requires registered bank source and account keys. The event date is the refund date. |

Leave inapplicable fields empty. Orders may precede the settlement import. A refund requires its original order already present or in the same batch. Confirming a file rechecks identities and combined refund capacity atomically. These files model the LedgerLens synthetic contract. See the [calculation and reconciliation rules](TEMPORAL_FINANCIAL_RULES.md).
