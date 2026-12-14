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
- Use the [production runbook](https://github.com/nirzaf/merconiq#deployment)
  to validate Compose, apply migrations, explicitly bootstrap the administrator
  and start the web service. Do not publish the database port or use the
  development override in production.

## Verify afterward

Check application readiness and the expected running revision, confirm the
database schema and volumes, and verify sign-in and a role-scoped operation
with approved test data. Keep release and rollback evidence. A source commit,
published image or successful build is not confirmation of a live deployment.
