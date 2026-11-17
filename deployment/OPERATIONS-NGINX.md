# VPS Nginx deployment

Target: 45.81.5.48, Ubuntu 24.04. Deployment base: 70acf1e.
Original Caddy compose is preserved. Use only the Nginx compose for this instance.

## Access and safety

URL: https://45.81.5.48/setup (standard port 443). Bare HTTP IP and legacy HTTP port 8080 redirect to HTTPS (308), preserving every path/query, including root / -> https://45.81.5.48/. HTTPS root stays with the application for normal navigation. ALL application routes remain protected by Nginx Basic authentication. Username: hpm-setup; private password: .secrets/access.txt. After the gate, complete first App Owner/hospital setup with your own details. No application admin was pre-created.

Trusted Let's Encrypt IP SAN certificate; no self-signed fallback. Cookies follow the forwarded HTTPS scheme; Deployment__AllowHttp=false and HTTPS port 443 are explicit. Keep the setup gate until an authorized security decision removes it. Never send credentials/patient data over HTTP.

## Operations

Run from repository root:

    docker compose --env-file .env.production -f compose.nginx.yml ps -a
    docker compose --env-file .env.production -f compose.nginx.yml up -d --build
    docker compose --env-file .env.production -f compose.nginx.yml logs --tail 100 app
    docker exec primehpm-nginx nginx -t
    curl --config .secrets/curl.conf https://45.81.5.48/health

Do not print resolved compose config (it contains secrets). Use config --quiet to validate. Do not run down -v: sql_data and data_protection_keys are persistent. Preserve .env.production when redeploying; changing its password does not rotate existing SQL logins. Back up SQL Server with native BACKUP DATABASE to durable storage, plus the data-protection keys and separately encrypted secret files; test restores before clinical use. No backup schedule is installed.

Docker Engine and Compose are Ubuntu maintained apt packages; no OS upgrade was performed. Docker adds its own networking rules. Existing SSH and OpenClaw services were not reconfigured. Only Nginx publishes 80/443/8080 on public IPv4 (and legacy 8080 on loopback); SQL and application ports are not published. SQL uses Express (10GB database limit), a 2GB SQL memory target, and an internal-only backend network. App SQL login retains upstream db_owner for startup migrations; tighter runtime privileges require a separate migration identity design.

Production detailed errors stay disabled; schema startup failures now fail closed instead of being swallowed. Application HTTPS redirect is enabled; Nginx terminates TLS. Nginx overwrites forwarded headers and supports WebSocket upgrades.

## Tests

Focused portable tests: WorkflowAndModelTests, HospitalLicensingTests, PatientPortalTests. Legacy database tests are Windows named-pipe scripts, including destructive migration routines, and must not be run against this instance. SQL atomicity tests require an explicitly separate test database.

This deployment is not a security/compliance audit. Validate medical workflows, licensing, backups, retention and access controls before live use. SQL credentials are chmod 600; the Nginx password hash is readable by the container worker under a host directory chmod 700. Plaintext access instructions are chmod 600. Both secret locations are excluded from git and Docker build context.

## Initial HTTP verification — 2026-11-17 (superseded by HTTPS below)

- Docker 29.1.3 and Compose 2.40.3 installed successfully; Docker enabled at boot.
- App and Nginx running; db healthy; db-init exited 0.
- Authenticated /health HTTP 200: status Healthy, database true.
- /setup without credentials HTTP 401; with credentials HTTP 200; no admin created (AspNetUsers count 0).
- All 40 repository EF migrations applied; latest 20261110111917_RemovePlaintextOwnerPassword.
- nginx -t successful; Blazor negotiation HTTP 200 and WebSocket HTTP 101 through Nginx.
- Portable focused tests: 30 passed, 0 failed, 0 skipped. Build has existing warnings.
- SSH :22 and OpenClaw loopback :18789 still listening. SQL :1433 is not published.
- Both loopback and host public-IP requests verified FROM THIS VPS. Independent external reachability and a full browser workflow were not verified.

## Trusted IP HTTPS and renewal — 2026-11-17

Official references checked: https://letsencrypt.org/docs/profiles/ and https://eff-certbot.readthedocs.io/en/stable/using.html. The advertised shortlived profile supports IP identifiers and 160-hour validity. Official Certbot 5.10.0 Docker image was used, pinned by digest in deployment/renew-certificate.sh.

Certificate lineage: /etc/letsencrypt/live/hpm-ip. Account/private keys stay outside this repository. HTTP-01 webroot: /var/lib/hpm-acme; only /.well-known/acme-challenge/ bypasses the HTTP redirect. Port 80 must remain publicly reachable for renewal. Initial issuance succeeded, proving external ACME challenge access. Issuer Let's Encrypt YE2, IP SAN 45.81.5.48; initial expiry 2026-11-24 00:46:33 UTC.

Systemd hpm-certbot-renew.timer checks every six hours with up to 15 minutes randomized delay and Persistent=true. It runs /usr/local/sbin/hpm-certbot-renew, which calls certbot renew and validates/reloads Nginx after successful completion (also on no-op renewal). Certificate eligibility is managed by Certbot/ACME ARI. Unit/script sources live under deployment/. No Docker socket is mounted in the ACME container. No unrelated timers were changed. The account was registered without email; inspect service failures, as no email alert is configured.

    systemctl status hpm-certbot-renew.timer
    systemctl start hpm-certbot-renew.service
    journalctl -u hpm-certbot-renew.service
    /usr/local/sbin/hpm-certbot-renew --dry-run

Back up /etc/letsencrypt securely. Before replacing the pinned Certbot image, review maintained upstream release and test renewal. Pre-HTTPS deployment configs are in ignored .secrets/pre-https/; git also retains previous configs. Reverting to HTTP is not appropriate for confidential data.

TLS checks use system trust (never curl -k): authenticated setup/health HTTP200 and database=true, unauthenticated setup HTTP401; IP SAN verified; Blazor negotiation HTTP200 and trusted TLS WebSocket HTTP101. HTTP root/legacy8080 Location=https://45.81.5.48/; all paths and query strings preserved. App HTTPS root was not forcibly redirected by Nginx, preserving navigation. Full application browser/business workflow not tested. Application probes originate on this VPS; public HTTP ACME validation succeeded, but independent external HTTPS browser reachability has not been measured.

Renewal proof: certbot renew --dry-run succeeded against staging for hpm-ip, followed by successful nginx -t/reload. The actual systemd service was started once: Result=success, ExecMainStatus=0 (certificate not due; Nginx reload succeeds). Timer enabled/active. Exact HTTP root redirect: 308 Location: https://45.81.5.48/; ?x=1 preserved. Authenticated HTTPS root naturally returns app login redirect, without a Nginx /setup override.
