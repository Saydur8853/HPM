# VPS Nginx deployment

Target: 45.81.5.48, Ubuntu 24.04. Deployment base: 70acf1e.
Original Caddy compose is preserved. Use only the Nginx compose for this instance.

## Access and safety

Interim URL: http://45.81.5.48:8080. ALL routes are protected by Nginx Basic authentication, including /setup, /health and Blazor. Username: hpm-setup. Root-only credentials: .secrets/access.txt. Never commit or share database secrets. Basic authentication on HTTP does NOT encrypt credentials or data. Do not enter patient data or real credentials over public HTTP. Prefer an SSH tunnel until TLS is configured:

    ssh -L 18080:127.0.0.1:8080 root@45.81.5.48

Then open http://localhost:18080/setup. After the Nginx prompt, complete the hospital and first App Owner setup with your own details. No application admin was pre-created. Keep the Nginx gate until setup is complete AND HTTPS is deployed; removing it is a separate security change. Configure a domain/certificate and disable Deployment__AllowHttp before production use. Cookies use ASP.NET's SameAsRequest default; TLS is essential.

## Operations

Run from repository root:

    docker compose --env-file .env.production -f compose.nginx.yml ps -a
    docker compose --env-file .env.production -f compose.nginx.yml up -d --build
    docker compose --env-file .env.production -f compose.nginx.yml logs --tail 100 app
    docker exec primehpm-nginx nginx -t
    curl --config .secrets/curl.conf http://127.0.0.1:8080/health

Do not print resolved compose config (it contains secrets). Use config --quiet to validate. Do not run down -v: sql_data and data_protection_keys are persistent. Preserve .env.production when redeploying; changing its password does not rotate existing SQL logins. Back up SQL Server with native BACKUP DATABASE to durable storage, plus the data-protection keys and separately encrypted secret files; test restores before clinical use. No backup schedule is installed.

Docker Engine and Compose are Ubuntu maintained apt packages; no OS upgrade was performed. Docker adds its own networking rules. Existing SSH and OpenClaw services were not reconfigured. Only Nginx publishes 8080 on the public IPv4 and loopback; SQL and application ports are not published. SQL uses Express (10GB database limit), a 2GB SQL memory target, and an internal-only backend network. App SQL login retains upstream db_owner for startup migrations; tighter runtime privileges require a separate migration identity design.

Production detailed errors stay disabled; schema startup failures now fail closed instead of being swallowed. HTTPS redirect is disabled ONLY with explicit Deployment:AllowHttp=true for this interim endpoint. Nginx overwrites forwarded headers and supports WebSocket upgrades.

## Tests

Focused portable tests: WorkflowAndModelTests, HospitalLicensingTests, PatientPortalTests. Legacy database tests are Windows named-pipe scripts, including destructive migration routines, and must not be run against this instance. SQL atomicity tests require an explicitly separate test database.

This deployment is not a security/compliance audit. Validate medical workflows, licensing, TLS, backups, retention and access controls before live use. SQL credentials are chmod 600; the Nginx password hash is readable by the container worker under a host directory chmod 700. Plaintext access instructions are chmod 600. Both secret locations are excluded from git and Docker build context.

## Verification — 2026-11-17

- Docker 29.1.3 and Compose 2.40.3 installed successfully; Docker enabled at boot.
- App and Nginx running; db healthy; db-init exited 0.
- Authenticated /health HTTP 200: status Healthy, database true.
- /setup without credentials HTTP 401; with credentials HTTP 200; no admin created (AspNetUsers count 0).
- All 40 repository EF migrations applied; latest 20261110111917_RemovePlaintextOwnerPassword.
- nginx -t successful; Blazor negotiation HTTP 200 and WebSocket HTTP 101 through Nginx.
- Portable focused tests: 30 passed, 0 failed, 0 skipped. Build has existing warnings.
- SSH :22 and OpenClaw loopback :18789 still listening. SQL :1433 is not published.
- Both loopback and host public-IP requests verified FROM THIS VPS. Independent external reachability and a full browser workflow were not verified.
