"""Generate deterministic synthetic LedgerLens evidence files."""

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


def generate_reconciliation(seed):
    generator = random.Random(seed)
    invoices = [
        ("full", 100_000), ("partial", 80_000), ("shared-first", 30_000), ("shared-second", 30_000),
        ("conflict", 20_000), ("equal-left", 12_000), ("equal-right", 12_000),
        ("excess", 10_000), ("repeat", 40_000), ("future", 15_000),
    ]
    numbers, files = {}, {}
    for index, (name, payable) in enumerate(invoices, start=1):
        number = numbers["shared-first"] if name == "shared-second" else f"REC2026{generator.randrange(10**7):07d}{index:02d}"
        numbers[name] = number
        identity = uuid.uuid5(uuid.NAMESPACE_URL, f"ledgerlens.synthetic/reconciliation/{seed}/{name}")
        xml = invoice(number, identity, payable)
        if name == "shared-second":
            xml = xml.replace("0000000000</cbc:ID>", "0000000002</cbc:ID>", 1)
        files[f"reconciliation-{name}.xml"] = xml.encode("utf-8")

    payer = "VKN:0000000001"
    rows = [
        ("full-600", "2026-11-04", 60_000, "full", payer),
        ("full-400", "2026-11-05", 40_000, "full", payer),
        ("paid-extra", "2026-11-06", 5_000, "full", payer),
        ("partial-500", "2026-11-04", 50_000, "partial", payer),
        ("shared", "2026-11-04", 30_000, "shared-first", payer),
        ("conflict", "2026-11-04", 20_000, "conflict", "VKN:0000000018"),
        ("equal-left", "2026-11-04", 12_000, "equal-left", payer),
        ("equal-right", "2026-11-04", 12_000, "equal-right", payer),
        ("equal-unrelated", "2026-11-04", 12_000, None, payer),
        ("excess", "2026-11-04", 12_000, "excess", payer),
        ("repeat-a", "2026-11-04", 20_000, "repeat", payer),
        ("repeat-b", "2026-11-04", 20_000, "repeat", payer),
        ("before-issue", "2026-10-31", 15_000, "future", payer),
        ("outgoing", "2026-11-04", -4_000, "partial", payer),
        ("unknown", "2026-11-04", 1_000, "unknown", payer),
        ("after-cutoff", "2026-12-01", 30_000, "partial", payer),
    ]
    files["reconciliation-bank.csv"] = bank_csv(
        [[ACCOUNT, key, date, turkish_amount(value), "TRY", numbers.get(ref, "unknown" if ref else ""), party, "Synthetic payment"]
         for key, date, value, ref, party in rows], bom=True)
    return files


def generate_investigation(seed):
    references = {
        "automatic": "INV2026000000001", "partial": "INV2026000000002",
        "split-first": "INV2026000000003", "split-second": "INV2026000000003",
        "installments": "INV2026000000004",
    }
    files = {}
    for name, amount in [
        ("automatic", 10_000), ("partial", 8_000), ("split-first", 6_000), ("split-second", 4_000), ("installments", 7_000),
    ]:
        identity = uuid.uuid5(uuid.NAMESPACE_URL, f"ledgerlens.synthetic/investigation/{seed}/{name}")
        xml = invoice(references[name], identity, amount)
        if name == "split-second":
            xml = xml.replace("0000000000</cbc:ID>", "0000000002</cbc:ID>", 1)
        files[f"investigation-{name}.xml"] = xml.encode()

    rows = [
        ("automatic", 10_000, "automatic"), ("partial", 5_000, "partial"), ("combined", 10_000, "split-first"),
        ("installment-alpha", 3_000, None), ("installment-beta", 4_000, None),
    ]
    files["investigation-bank.csv"] = bank_csv([
        [ACCOUNT, key, "2026-11-04", turkish_amount(amount), "TRY", references.get(reference, ""),
         "VKN:0000000001", "Synthetic MVP payment"]
        for key, amount, reference in rows
    ], bom=True)
    return files


def generate_advanced(seed):
    files = {}
    for index, amount in enumerate((4_000, 6_000, 4_500, 5_500), start=1):
        reference = f"ADV2026{index:09d}"
        identity = uuid.uuid5(uuid.NAMESPACE_URL, f"ledgerlens.synthetic/advanced/{seed}/{index}")
        files[f"advanced-{index}.xml"] = invoice(reference, identity, amount).encode()
    files["advanced-bank.csv"] = bank_csv([
        [ACCOUNT, "combined-evidence", "2026-11-04", "100,00", "TRY", "", "VKN:0000000001", "Synthetic combined payment"],
    ])
    return files


def generate_marketplace(seed):
    market, merchant = "synthetic-market", f"seller-{seed}"
    headers = ("Type;Marketplace;Merchant;Id;OrderId;SettlementId;EventDate;BookingDate;Currency;"
               "Amount;Gross;Commission;ProcessingFee;TransactionFee;Refund;OtherDeduction;RefundMode;"
               "BankSource;BankAccount;SourceReference").split(";")

    def row(kind, group, event, amount, **fields):
        entry = dict(Type=kind, Marketplace=market, Merchant=merchant, Id=group, EventDate=event,
                     Currency="TRY", Amount=turkish_amount(amount), SourceReference=f"synthetic-{kind.lower()}-{group}")
        entry.update(fields)
        return [entry.get(column, "") for column in headers]

    def settlement(group, day, net, gross, commission, processing, refund=0):
        return row("Settlement", group, day, net, BookingDate=day, Gross=turkish_amount(gross),
                   Commission=turkish_amount(commission), ProcessingFee=turkish_amount(processing),
                   TransactionFee="0,00", Refund=turkish_amount(refund), OtherDeduction="0,00",
                   BankSource=SOURCE, BankAccount=ACCOUNT)

    def csv_content(rows):
        target = io.StringIO(newline="")
        writer = csv.writer(target, delimiter=";", lineterminator="\n")
        writer.writerow(headers)
        writer.writerows(rows)
        return target.getvalue().encode("utf-8")

    records = [
        row("Order", "original-a", "2026-11-14", 600_000, SettlementId="historical"),
        row("Order", "original-b", "2026-11-14", 400_000, SettlementId="historical"),
        settlement("historical", "2026-11-16", 810_000, 1_000_000, 160_000, 10_000),
        row("Order", "boundary-order", "2026-11-15", 1_000_000, SettlementId="boundary"),
        settlement("boundary", "2026-11-16", 840_000, 1_000_000, 150_000, 10_000),
        row("Order", "partial-order", "2026-11-08", 1_000_000, SettlementId="partial"),
        row("Refund", "partial-refund", "2026-11-09", 200_000, OrderId="partial-order", SettlementId="partial", RefundMode="Settlement"),
        settlement("partial", "2026-11-10", 696_000, 1_000_000, 96_000, 8_000, 200_000),
        row("Order", "full-order", "2026-11-08", 130_000, SettlementId="full"),
        row("Refund", "full-refund", "2026-11-09", 130_000, OrderId="full-order", SettlementId="full", RefundMode="Settlement"),
        settlement("full", "2026-11-10", 0, 130_000, 0, 0, 130_000),
        row("Refund", "later-refund", "2026-11-21", 20_000, OrderId="partial-order", SettlementId="later-adjustment", RefundMode="Settlement"),
        settlement("later-adjustment", "2026-11-22", -20_000, 0, 0, 0, 20_000),
        row("Refund", "cash-refund", "2026-11-18", 15_000, OrderId="original-a", RefundMode="Cash", BankSource=SOURCE, BankAccount=ACCOUNT),
    ]
    bank = [
        [ACCOUNT, "market-deposit", "2026-11-16", "8.100,00", "TRY", f"MKT/{market}/{merchant}/historical", merchant, "Synthetic deposit"],
        [ACCOUNT, "cash-debit", "2026-11-19", "-150,00", "TRY", f"REF/{market}/{merchant}/cash-refund", merchant, "Synthetic cash refund"],
        [ACCOUNT, "conflicting-boundary", "2026-11-16", "8.400,00", "TRY", f"MKT/{market}/{merchant}/boundary", "other-merchant",
         "Contradictory synthetic evidence"],
    ]
    return {
        "marketplace.csv": csv_content(records),
        "marketplace-duplicate-refund.csv": csv_content([records[6]]),
        "marketplace-late-order.csv": csv_content([row("Order", "late-order", "2026-11-06", 50_000, SettlementId="missing")]),
        "marketplace-bank.csv": bank_csv(bank, bom=True),
    }


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--suite", choices=["ingestion", "reconciliation", "investigation", "marketplace", "advanced"], default="ingestion")
    parser.add_argument("--seed", type=int, default=42)
    parser.add_argument("--output", type=Path, required=True)
    arguments = parser.parse_args()
    arguments.output.mkdir(parents=True, exist_ok=True)
    generator = {"ingestion": generate, "reconciliation": generate_reconciliation, "investigation": generate_investigation,
                 "marketplace": generate_marketplace, "advanced": generate_advanced}[arguments.suite]
    files = generator(arguments.seed)
    if any((arguments.output / name).exists() for name in files):
        parser.error("Choose an output directory without existing fixture files.")
    for name, payload in files.items():
        with (arguments.output / name).open("xb") as target:
            target.write(payload)
    print(f"Wrote {len(files)} fixtures. Bank source: {SOURCE}, account identifier: {ACCOUNT}.")


if __name__ == "__main__":
    main()
