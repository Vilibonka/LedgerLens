# Security policy

LedgerLens is a portfolio application for synthetic financial records. Scope security testing to authorized isolated local instances running synthetic data.

Report a suspected vulnerability privately to the repository maintainer. When GitHub private vulnerability reporting is available, use the repository's Security tab. Include the affected version, expected and observed behavior, impact, and sanitized verification evidence. Keep credentials and sensitive records out of reports.

The maintainer triages private reports by affected version, trust boundary, demonstrated impact and exposure. Use the [finding register](docs/SECURITY_FINDINGS.md) format for a sanitized record. The [assessment](docs/SECURITY_ASSESSMENT.md) records executed checks and the [threat model](docs/THREAT_MODEL.md) identifies asset and trust boundaries. Material residual risks require an explicit owner decision.

## Deployment settings

- Use direct Kestrel TLS for the public origin. A reverse proxy may re-encrypt traffic to Kestrel and preserve the allowed public host. Set `AllowedHosts` to the exact deployment hosts. The application has no configured forwarded-header trust list. Keep the ASP.NET Core forwarded-headers opt-in disabled. If the proxy terminates TLS, verify the origin scheme, known proxies and the client IP used for login limits before supporting that topology. The loopback Compose setting `LedgerLens__AllowInsecureLoopbackCookies` is reserved for local runs. Health probes can use a private HTTP listener.
- HTTPS deployment uses Secure, host-prefixed session and antiforgery cookies. Existing deployment sessions require a new sign-in when moving to those cookie names. The disposable loopback HTTP profile keeps its original cookie names.
- Keep the runtime identity separate from the migration identity. Scope database and health access to infrastructure consumers. The runtime role cannot rewrite sources, published history or audit rows. The migration identity and database owners retain administrative authority.
- Mount a private persistent directory as `LedgerLens__DataProtection__KeyDirectory` and a read-only RSA PKCS#12 certificate as `LedgerLens__DataProtection__CertificatePath`. For a password-protected certificate, mount a separate private text secret and set `LedgerLens__DataProtection__CertificatePasswordFile`. The key directory must be owner-only on Unix. Restrict its ACL on Windows. Keep certificate material and key-ring backups under separate access controls.
- The certificate protects keys generated with that configuration. Existing plaintext key files retain their prior form. Establish a new protected ring and plan a session reset when migrating from local plaintext storage. Keep the current certificate available for persisted keys and plan an explicit key-ring rotation and recovery rehearsal before a real deployment.
- Local Compose retains the same app key volume. A pre-existing volume keeps its permissions. Check the directory owner and mode before reusing a local volume, and keep that volume private. Network TLS termination, certificate rotation, multi-instance key sharing and managed key backup remain deployment checks.
