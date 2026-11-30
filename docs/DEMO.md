# Synthetic portfolio demonstration

Run the demo from the repository root using a local Docker Engine and Compose, Node.js 24.22.3, npm, Python 3 and OpenSSL. Chromium needs its usual host libraries. If Playwright reports missing libraries on a supported machine, use its `install-deps chromium` command or a host with those dependencies preinstalled. The demo installs the Chromium headless shell.

```sh
bash tools/portfolio-demo.sh setup
bash tools/portfolio-demo.sh run --inspect
```

Setup creates a uniquely named Compose project, independent Alpine and Data Protection volumes, Docker-assigned loopback ports and fresh database passwords under the ignored, owner-only `artifacts/portfolio-demo/` directory. Keep this directory with the disposable stack. A later `start` reopens the same stack, and `stop` retains its data. Use `start --build` to rebuild after source changes or after a build error. Each `run` adds fresh synthetic organizations and identities. Some rootless Docker installations need a build-only DNS workaround. [Rootless build networking](DEVELOPMENT.md#rootless-docker-build-networking)

Playwright uses random passwords and enrolls each test identity through the normal TOTP flow. Credentials and recovery codes stay in process memory. `run --inspect` prompts privately for an additional Auditor password and prints that user's synthetic email and loopback URL. Sign in and enroll your authenticator, then open **Dashboard**, **Reports**, **Discrepancies**, **Reconciliation**, **Financial rules** and **Audit activity** in Atlas Finance. Run without `--inspect` for unattended verification. The script restarts the isolated app between journeys to give each test its own login rate-limit window.

| Journey | What to follow |
|---|---|
| Authentication | Password challenge, TOTP enrollment, recovery code redemption and reuse rejection. |
| Import | Finance Analyst previews and confirms synthetic UBL-TR invoices and bank CSV, then inspects normalized records and source provenance. |
| Reconciliation | Exact references apply 600 and 400 TRY to one invoice. A separate 500 TRY payment leaves 300 TRY outstanding. Replay checks the saved result. |
| Investigation | Sources, candidates and reviewer rationale explain ambiguous payments. A Reviewer approves split and installment allocations and records a reversal. The Auditor reads the trail. |
| Grouped matching | Two distinct 100 TRY combinations appear. A Reviewer records independent evidence and approves the 40/60 TRY split. |
| Marketplace | An Administrator publishes dated rule versions. Inspect the saved rule calculation, verify replay and evaluate a hypothetical commission. The journey checks unchanged balances and audit history. |
| Dashboard and reporting | Atlas Finance has three booking months, partial and full matches, several invoice aging buckets and a signed payout gap. Compare the organization views and export an audited CSV as an Auditor. A Finance Analyst cannot export or read the other organization. |

Set `LEDGERLENS_REVIEW_DIRECTORY` to an absolute path under ignored `artifacts/` to save screenshots from the journeys. The capture helper masks synthetic login emails. The curated images below come from authenticated product views.

The fixture dates are fixed for reproducibility. If the recent-month chart window has moved, set Booking date **Through** to **30 Nov 2026** to view the same three-month series.

## Application screenshots

| View | Capture |
|---|---|
| Financial overview | [Light theme](screenshots/dashboard.png) · [Dark theme](screenshots/dashboard-dark.png) · [Mobile](screenshots/dashboard-mobile.png) |
| Reconciliation workspace | [Run and payment decisions](screenshots/reconciliation.png) · [Grouped matching](screenshots/grouped-matching.png) |
| Evidence-based investigation | [Discrepancy and original sources](screenshots/investigation.png) |
| Marketplace settlement | [Historical calculation](screenshots/historical-calculation.png) · [Counterfactual result](screenshots/counterfactual.png) · [Rule versions](screenshots/financial-rules.png) |
| Financial reporting | [Invoice balances and audited export](screenshots/reports.png) |
