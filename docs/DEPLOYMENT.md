---
title: Deployment
description: Self-host Merconiq with controlled migrations, explicit bootstrap and safe recovery.
---
# Deployment

Merconiq is self-hosted. The repository includes a local development
setup and a separate production Compose definition. This page points
to the controlled production workflow, not the local development override.

<div class="callout" data-kind="warning">
  <p><strong>Warning:</strong> Do not run the local development override or its published database ports against a production stack.</p>
</div>

## Prepare

- Choose a reviewed release or commit. If using a published container, confirm
  the [image provenance and digest](IMAGE_PROVENANCE.md).
- Configure the required database password, JWT signing secret and
  one-shot administrator bootstrap settings from the committed environment example.
- Protect the PostgreSQL and Data Protection volumes. Rehearse the
  [backup and restore procedure](BACKUP_RESTORE.md) before upgrading.
- Do not expose the database port or use the development override in production.

## Validate, migrate and start

From a reviewed checkout, create the private environment file and set
`DB_PASSWORD`, `JWT_SECRET`, `BOOTSTRAP_ADMIN_TENANT`, `BOOTSTRAP_ADMIN_EMAIL`
and `BOOTSTRAP_ADMIN_PASSWORD` before the first deployment:

```bash
cp .env.example .env
# Configure required secrets and one-shot bootstrap values before continuing.
./scripts/validate-compose.sh production
docker compose -f docker-compose.yml --profile migrations run --rm migrator
docker compose -f docker-compose.yml --profile bootstrap run --rm bootstrap-admin
docker compose -f docker-compose.yml up -d --wait
```

The bootstrap is explicit and tenant-bound. Standard production startup
does not create users or sample data and does not run EF migrations.
Keep the `pgdata` and `dataprotection` volumes across restarts to preserve the
database, sessions and protected values. Never commit credentials or keys.

For an already bootstrapped deployment, `./scripts/deploy.sh --migrate`
uses only the production Compose file, applies committed migrations via the
SDK migrator, and starts the app. Add `--build` only when you intend a local
no-cache build. The script does not bootstrap the administrator. See
[CI/CD and releases](CI_CD.md) before relying on a published image.

## Verify afterward

Check application readiness and the expected running revision, confirm the
database schema and volumes, and verify sign-in and a role-scoped operation
with approved test data. Keep release and rollback evidence. A source commit,
published image or successful build is not confirmation of a live deployment.
