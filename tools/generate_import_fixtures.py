"""Generate deterministic synthetic LedgerLens M3 evidence files."""

import argparse
import csv
import io
from pathlib import Path
import random
import uuid


HEADER = ["AccountId", "TransactionId", "BookingDate", "Amount", "Currency", "Reference", "CounterpartyId", "Description"]
ACCOUNT = "synthetic-try"
SOURCE = "demo-bank"


def invoice(number, identity, minor):
    payable = f"{minor // 100}.{minor % 100:02d}"
    line = minor - 100
    extension = f"{line // 100}.{line % 100:02d}"
    return f"""<?xml version="1.0" encoding="UTF-8"?>
<Invoice xmlns="urn:oasis:names:specification:ubl:schema:xsd:Invoice-2"
  xmlns:cbc="urn:oasis:names:specification:ubl:schema:xsd:CommonBasicComponents-2"
  xmlns:cac="urn:oasis:names:specification:ubl:schema:xsd:CommonAggregateComponents-2">
  <cbc:UBLVersionID>2.1</cbc:UBLVersionID>
  <cbc:CustomizationID>TR1.2</cbc:CustomizationID>
  <cbc:ProfileID>TEMELFATURA</cbc:ProfileID>
  <cbc:ID>{number}</cbc:ID>
  <cbc:UUID>{identity}</cbc:UUID>
  <cbc:IssueDate>2026-11-01</cbc:IssueDate>
  <cbc:InvoiceTypeCode>SATIS</cbc:InvoiceTypeCode>
  <cbc:DocumentCurrencyCode>TRY</cbc:DocumentCurrencyCode>
  <cac:AccountingSupplierParty><cac:Party><cac:PartyIdentification><cbc:ID schemeID="VKN">0000000000</cbc:ID></cac:PartyIdentification></cac:Party></cac:AccountingSupplierParty>
  <cac:AccountingCustomerParty><cac:Party><cac:PartyIdentification><cbc:ID schemeID="VKN">0000000001</cbc:ID></cac:PartyIdentification></cac:Party></cac:AccountingCustomerParty>
  <cac:PaymentMeans><cbc:PaymentDueDate>2026-11-29</cbc:PaymentDueDate></cac:PaymentMeans>
  <cac:LegalMonetaryTotal><cbc:PayableAmount currencyID="TRY">{payable}</cbc:PayableAmount></cac:LegalMonetaryTotal>
  <cac:InvoiceLine><cbc:ID>1</cbc:ID><cbc:LineExtensionAmount currencyID="TRY">{extension}</cbc:LineExtensionAmount></cac:InvoiceLine>
</Invoice>
"""


def turkish_amount(minor):
    whole, fraction = divmod(abs(minor), 100)
    return f"{'-' if minor < 0 else ''}{whole:,}".replace(",", ".") + f",{fraction:02d}"


def bank_csv(rows, *, bom=False):
    output = io.StringIO(newline="")
    writer = csv.writer(output, delimiter=";", lineterminator="\n")
    writer.writerow(HEADER)
    writer.writerows(rows)
    return (("\ufeff" if bom else "") + output.getvalue()).encode("utf-8")


def generate(seed):
    generator = random.Random(seed)
    identifiers = {}
    files = {}
    for index, (scenario, total) in enumerate([
        ("normal", 125_000), ("partial", 50_000), ("multiple", 100_000), ("underpaid", 80_000),
        ("overpaid", 60_000), ("missing", 35_000),
    ], start=1):
        number = f"SYN2026{generator.randrange(10**7):07d}{index:02d}"
        identity = uuid.uuid5(uuid.NAMESPACE_URL, f"ledgerlens.synthetic/{seed}/{scenario}")
        identifiers[scenario] = number
        files[f"invoice-{scenario}.xml"] = invoice(number, identity, total).encode("utf-8")
        if scenario == "normal":
            files["invoice-conflict.xml"] = invoice(number, identity, total + 100).encode("utf-8")
    files["invoice-duplicate-file.xml"] = files["invoice-normal.xml"]
    files["invoice-duplicate-record.xml"] = files["invoice-normal.xml"] + b"\n"
    files["invoice-unsupported.xml"] = files["invoice-normal.xml"].replace(b">TRY<", b">USD<")

    prefix = f"SYN-{generator.randrange(10**8):08d}"
    rows = []
    for index, (scenario, amount, reference) in enumerate([
        ("normal", 125_000, "normal"), ("partial", 20_000, "partial"),
        ("first installment", 40_000, "multiple"), ("second installment", 60_000, "multiple"),
        ("equal amount; unrelated", 125_000, None), ("underpaid", 70_000, "underpaid"),
        ("overpaid", 65_000, "overpaid"), ("unmatched", 3_333, None), ("outgoing", -123, None),
    ], start=1):
        date = "04.11.2026" if index % 2 else "2026-11-04"
        rows.append([ACCOUNT, f"{prefix}-{index}", date, turkish_amount(amount), "TRY",
                     identifiers.get(reference, ""), "synthetic-counterparty", scenario])
    files["bank-main.csv"] = bank_csv(rows, bom=True)
    files["bank-duplicate-file.csv"] = files["bank-main.csv"]
    equivalent = rows[0].copy()
    equivalent[2] = "2026-11-04"
    files["bank-duplicate-record.csv"] = bank_csv([equivalent])
    conflict = rows[0].copy()
    conflict[3] = turkish_amount(125_001)
    files["bank-conflict.csv"] = bank_csv([conflict])
    files["bank-invalid.csv"] = bank_csv([
        [ACCOUNT, prefix + "-invalid-1", "31.02.2026", "0,01", "TRY", "", "", ""],
        [ACCOUNT, prefix + "-invalid-2", "2026-11-04", "1.234", "TRY", "", "", ""],
        [ACCOUNT, prefix + "-invalid-3", "2026-11-04", "0,01", "USD", "", "", ""],
        [ACCOUNT, prefix + "-invalid-4", "2026-11-04", "", "TRY", "", "", ""],
    ])
    files["bank-boundary.csv"] = bank_csv([
        [ACCOUNT, prefix + "-max", "04.11.2026", turkish_amount(2**63 - 1), "TRY", "", "", ""],
        [ACCOUNT, prefix + "-min", "2026-11-04", turkish_amount(-(2**63)), "TRY", "", "", ""],
    ])
    files["bank-overflow.csv"] = bank_csv([
        [ACCOUNT, prefix + "-overflow", "2026-11-04", turkish_amount(2**63), "TRY", "", "", ""],
    ])
    return files


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--seed", type=int, default=42)
    parser.add_argument("--output", type=Path, required=True)
    arguments = parser.parse_args()
    arguments.output.mkdir(parents=True, exist_ok=True)
    files = generate(arguments.seed)
    if any((arguments.output / name).exists() for name in files):
        parser.error("Choose an output directory without existing fixture files.")
    for name, payload in files.items():
        with (arguments.output / name).open("xb") as target:
            target.write(payload)
    print(f"Wrote {len(files)} fixtures. Bank source: {SOURCE}, account identifier: {ACCOUNT}.")


if __name__ == "__main__":
    main()
