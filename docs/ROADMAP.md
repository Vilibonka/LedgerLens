# Roadmap

| Milestones | Product outcome |
|---|---|
| M0–M1 | Documented and verifiable repository foundation. |
| M2–M4 | Organizational access, secure imports, and deterministic partial allocation. |
| M5 | Complete invoice-to-bank MVP with investigation and audit provenance. |
| M6 | Historical financial rule reconstruction, reproducible reconciliation, and counterfactual investigation. |
| M7 | Record-derived reporting and core journey coverage. |
| M8 | Reproducible benchmarks and bounded matching improvements. |
| M9 | Security hardening and scoped local verification for the synthetic-data portfolio application. |
| M10-A | Reproducible synthetic demo, presentation polish, local restore rehearsal and release preparation. |
| M10-B | Hosted CI verification and publication after separate owner authorization. |

Potential later work includes Excel imports, additional invoice profiles, multi-currency reconciliation, and offline analytics. Google OR-Tools and OpenTelemetry require demonstrated benefit. See [the plan](PLAN.md) for milestone acceptance and [progress](PROGRESS.md) for verified status.

## Future security assurance

The project owner deferred these activities on 2026-12-01. They require separate authorization and evidence. Track confirmed findings in the register and rerun verification for fixes. Closure requires zero unresolved confirmed critical or high findings in the profile under assessment. [Portfolio scope decision](PLAN.md#m9-portfolio-scope-decision) · [Finding register](SECURITY_FINDINGS.md)

| Deferred activity | Acceptance criteria |
|---|---|
| Authenticated active DAST | Record completed active execution against an authorized, disposable local instance with synthetic data. Preserve authentication and authorize each target path. Record protected endpoint and role coverage, authentication checks before and during execution, scanner version, policies, duration, exclusions, alerts, triage and retests in a sanitized report. |
| Project-owner manual penetration testing and security assessment | Have the owner exercise the Turkish checklist in the isolated synthetic environment. Record observed behavior, sanitized evidence and pass/fail for each step. Document coverage gaps, confirm findings and record remediation retests. [Turkish owner checklist](M9_OWNER_CHECKLIST.md) |
| Independent third-party security assessment | Obtain a report from an independent assessor covering the agreed deployment and application scope. Record methodology, roles and surfaces tested, limitations, findings and remediation verification. |
| Production reverse-proxy verification | On the intended ingress topology, verify the effective HTTPS scheme and allowed public host, trusted proxy boundaries, rejection of untrusted forwarded headers, the client IP used for login limits, and security headers and cookies at the external edge. |
| Distributed rate-limiting verification | Demonstrate the configured limit across multiple application instances using the intended client and account behavior. Verify the aggregate limit when requests reach different instances and record behavior during restarts and shared-store failures. |
| Production key-management verification | Verify production Data Protection key custody, encryption at rest and access permissions. Demonstrate planned rotation, readability across restarts and applicable replicas, and backup and restore. Record the expected and observed session behavior without retaining key material. |
