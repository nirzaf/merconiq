---
title: Quickstart
description: Start a local Merconiq development stack with Docker Compose.
---
# Quickstart

Start a local development instance of Merconiq with Docker Compose. You need Git, a running Docker engine with Linux containers, Docker Compose v2, and `jq` for the repository’s Compose validator.

## 1. Get the source

```bash
git clone https://github.com/nirzaf/merconiq.git
cd merconiq
cp .env.example .env
```

<div class="callout" data-kind="tip">
  <p><strong>Tip:</strong> Keep the development override for local evaluation. The deployment guide describes the separate production configuration and recovery requirements.</p>
</div>

## 2. Configure local secrets

Set `DB_PASSWORD` and `JWT_SECRET` in `.env`. Use a unique signing secret of at least 32 bytes. For the first sign-in, set `BOOTSTRAP_ADMIN_EMAIL` and `BOOTSTRAP_ADMIN_PASSWORD` and keep `BOOTSTRAP_ADMIN_TENANT` set to your intended tenant (the example uses `default`). The app does not create administrator accounts on web startup. Never commit `.env`.

## 3. Validate and start

```bash
./scripts/validate-compose.sh development
docker compose -f docker-compose.yml -f docker-compose.dev.yml --profile migrations run --rm migrator
docker compose -f docker-compose.yml -f docker-compose.dev.yml --profile bootstrap run --rm bootstrap-admin
docker compose -f docker-compose.yml -f docker-compose.dev.yml up -d --wait
```

- **Application:** [localhost:8080](http://localhost:8080).
- **API explorer:** [localhost:8080/swagger](http://localhost:8080/swagger), enabled in Development.

If startup fails, check the Compose status and web/database logs. Fix the reported configuration or readiness issue before retrying. This setup publishes local development ports and is not a production recipe.

## 4. Pick your next step

- Read the [user guide](USER_GUIDE.md) to start working with the application.
- Read the [API reference](API.md) before building integrations.
- For a native build, use the SDK pin in [global.json](https://github.com/nirzaf/merconiq/blob/master/global.json) and follow [local development setup](https://github.com/nirzaf/merconiq#manual-setup).
- For release images, start with [GitHub Releases](https://github.com/nirzaf/merconiq/releases) and [verify the image digest](IMAGE_PROVENANCE.md).
