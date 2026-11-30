# Approved implementation plan

M0 and M1 are authorized. Each later milestone starts with separate approval. Finish the documented acceptance checks before marking a milestone complete.

| Milestone | Deliverable and acceptance |
|---|---|
| **M0** | Persist the approved requirements, architecture, financial rules, threat model, roadmap, and source-based competitive research. Capture financial matching safeguards and the extended M9 evidence scope. |
| **M1** | Initialize Git locally and add the MIT license, backend and frontend foundation, PostgreSQL, health endpoints, OpenAPI, Compose, CI, xUnit, and initial audit and secret scanning. A clean dependency restore, build, test, lint, type check, Compose config, container startup, live and ready probes, actual PostgreSQL connectivity, and initial scans must pass. |
| **M2** | Add organizations, accounts, role policies, financial source models, and first migration. Prove role enforcement, membership changes, and cross-organization read and write isolation against PostgreSQL. |
| **M3** | Add UBL-TR XML and bank CSV preview and approval, history, and seeded fixtures. Verify import limits, Turkish formats, source identity conflicts, repeat imports, and transaction rollback. |
| **M4** | Implement bounded exact-reference and partial allocation. Use golden cases to validate full and partial payments, issuer and account scope, conflicting evidence, determinism, and concurrent financial writes. |
| **M5** | First end-to-end MVP. Add evidence-aware candidates, discrepancy cases, and reviewed allocation and decisions. Playwright covers analyst import, reviewer decision, and auditor provenance. Ambiguous cases stay in review. |
| **M6** | Primary product differentiators. Add marketplace settlement, order and refund records, effective-dated rules, historical reconstruction, replay, and counterfactual investigation. Verify boundaries, overlap, missing rules, refunds, component rounding, and reproducibility after publication changes. |
| **M7** | Add dashboards, reports, and protected CSV export. Assert reported totals, denominators, aging, and derived import statistics against the independently defined golden dataset. |
| **M8** | Evaluate bounded subset-sum and compare to the earlier strategy. Benchmark 1,000, 10,000, and, where hardware permits, 100,000 records. Report precision, recall, false positives, unresolved rate, execution time, memory, and import throughput. Add OR-Tools if measured benefit justifies it. |
| **M9** | Harden the synthetic-data portfolio application. Record secure code review, SAST with LedgerLens rules, SCA, secret scanning, SBOMs, security CI checks, authenticated passive ZAP, and agent-assisted functional security verification. Track findings, verify fixes with security regressions, and map selected ASVS controls to evidence. The supported default PostgreSQL Alpine configuration must pass the critical and high severity gate and have no unresolved confirmed critical or high findings. |
| **M10-A** | Polish the existing UI, verify a clean Alpine installation and a repeatable synthetic demo, rehearse disposable backup and restore, and prepare screenshots, portfolio and release documentation. Local scope only. |
| **M10-B** | Obtain separate publication authorization. Verify hosted GitHub Actions on the intended release revision before publishing a version or release. |

The owner authorized M10-A on 2026-12-01. The release draft remains unversioned until the publication decision.

## M9 portfolio scope decision

On 2026-12-01, the project owner approved M9 as security hardening and scoped verification for the isolated, synthetic-data portfolio application using the default PostgreSQL Alpine configuration. The approval accepts no unresolved confirmed critical or high findings. Legacy Bookworm advisory triage stays open.

Authenticated active DAST, project-owner manual penetration testing and security assessment, independent third-party assessment, production reverse-proxy verification, distributed rate-limiting verification, and production key-management verification are deferred to a separate milestone. M9 closure records local evidence only. Production readiness and independent security assurance remain unverified. [Future security assurance acceptance criteria](ROADMAP.md#future-security-assurance)

## Verification and financial safeguards

Use stable source ordering and bounded candidate sets. Initial matching uses exact validated references. M5 adds normalized references and 30-day context for suggestions. Illustrative scores are 100 for exact reference, 80 for normalized reference, and 60 for corroborated amount/date/counterparty evidence. Any unresolved evidence or source conflict requires review independently of the score.

M4 golden examples include TRY 1,000 cleared by 600 plus 400 and TRY 800 with a 500 receipt and a 300 remainder. Include same-reference/different-issuer and distinct-transaction duplicate-payment cases. Keep the independently specified expectations separate from generator logic.

For baseline checks, run the [README verification commands](DEVELOPMENT.md#verification). M5 adds Playwright. M8 adds a repeatable benchmark command. M9 runs against an authorized, isolated local environment with synthetic records. Repository documents and CI artifacts carry remediation and verification evidence.
