# Merconiq

**Build anything. Manage everything. Powered by .NET.**

Merconiq is an MIT-licensed, self-hosted .NET project building an alternative to Frappe and ERPNext.
It uses .NET 11, C# 15, Blazor, MudBlazor, EF Core and PostgreSQL.

[Documentation site](https://nirzaf.github.io/merconiq/) · [Quickstart](docs/QUICKSTART.md) · [Releases](https://github.com/nirzaf/merconiq/releases) · [Changelog](CHANGELOG.md)

## Two products, one codebase

| Product | Direction | Available today |
| --- | --- | --- |
| **[Merconiq Framework](docs/FRAMEWORK.md)** | A metadata-driven, low-code alternative to Frappe. | Shared services, authorization and an in-process extension seam. A general-purpose builder and public SDK are not yet available. |
| **[Merconiq ERP](docs/ERP.md)** | A .NET-native alternative targeting ERPNext plus HR, CRM, Helpdesk and Webshop. | Inventory and procurement workflows, plus selected finance, sales and other capabilities. Full parity is not claimed. |

## What you can do today

- Manage items, suppliers and locations; receive, sell and transfer stock; and work with purchase orders. See the [user guide](docs/USER_GUIDE.md).
- Import supported company, location and item data with dry-run validation. See [master-data onboarding](docs/MASTER_DATA_ONBOARDING.md).
- Use implemented posting flows for stock and finance. See [finance posting](docs/FINANCE_POSTING.md) for supported operations and boundaries.
- Integrate through the versioned HTTP API, with authentication and tenant/company scope. See the [API reference](docs/API.md).
- Run demand forecasting on your own deployment. The managed implementation is the default; ML.NET SSA is an explicit option. See [forecasting](docs/FORECASTING.md).

Some capabilities have verified backend behavior but not a complete operator workflow. Check the [parity dashboard](docs/PARITY_DASHBOARD.md) before relying on a module.

## Getting started

For local evaluation, use Git and Docker Compose with Linux containers:

```bash
git clone https://github.com/nirzaf/merconiq.git
cd merconiq
cp .env.example .env
```

Follow the **[Docker Quickstart](docs/QUICKSTART.md)** to configure secrets,
apply migrations, explicitly create the first administrator, and start the stack.
The app is available at [localhost:8080](http://localhost:8080) in the development setup.

- [Run natively with the pinned .NET SDK](docs/DEVELOPERS.md#run-with-a-local-net-sdk).
- [Deploy a production stack](docs/DEPLOYMENT.md) using the separate production Compose configuration.
- [Verify a release image by digest](docs/IMAGE_PROVENANCE.md) before using it.

## Architecture

The application runs as one ASP.NET Core host with a typed domain and one PostgreSQL migration stream.

```text
Blazor / versioned HTTP API
            ↓
Authorized .NET application and domain services
            ↓
EF Core / PostgreSQL
```

The framework roadmap adds metadata for documents, forms, workflows and reports.
Finance and stock posting stay behind authorized, strongly typed services.
See [Architecture](docs/ARCHITECTURE.md) for dependency rules and extension boundaries.

## Milestones and roadmap

| Milestone | Where it stands |
| --- | --- |
| 1. Pin and map upstream scope | [Source versions pinned](docs/ERPNEXT_PARITY_BASELINE.md); the feature inventory is still growing. |
| 2. Verify core controls | Ledger reconciliation and cash-line evidence verified; [classified reporting remains partial](docs/PARITY_DASHBOARD.md). |
| 3. Qualify ERP modules | [Inventory and procurement implemented](docs/ERP.md); end-to-end ERP coverage is still expanding. |
| 4. Build reusable framework features | [In-process extension seam verified](docs/PARITY_DASHBOARD.md); configurable forms, reports and the public SDK remain targets. |
| 5. Verify companion apps and regional rules | [HR, CRM, Helpdesk, Webshop and country-specific requirements](docs/ROADMAP.md) still need broader implementation and proof. |

The [full roadmap](docs/ROADMAP.md) explains the work behind each milestone.
The [parity dashboard](docs/PARITY_DASHBOARD.md) distinguishes verified, implemented,
partial and planned features. Milestones are not release dates or a parity percentage.

## Guides

| What you need | Start here |
| --- | --- |
| Operate the application | [User guide](docs/USER_GUIDE.md) · [Master data](docs/MASTER_DATA_ONBOARDING.md) |
| Integrate with the API | [API reference](docs/API.md) · [Authorization matrix](docs/AUTHORIZATION_MATRIX.md) |
| Build and contribute | [Developer onboarding](docs/DEVELOPERS.md) · [Contribution guide](CONTRIBUTING.md) |
| Deploy and recover | [Deployment](docs/DEPLOYMENT.md) · [Backup and restore](docs/BACKUP_RESTORE.md) |
| Check builds or report a vulnerability | [CI/CD and releases](docs/CI_CD.md) · [Security policy](SECURITY.md) |

## Releases

Validated `master` pushes can produce a commit-specific prerelease and a
Linux AMD64/ARM64 container image. A prerelease is not a production deployment.
See [CI/CD and releases](docs/CI_CD.md) for verification, version tags and release history.

## Sponsors

<a href="https://quadrate.lk/"><img src="https://quadrate.lk/logo.svg" width="72" height="72" alt="Quadrate Tech Solutions"></a>

**Gold Sponsor:** [Quadrate Tech Solutions](https://quadrate.lk/) · [quadrate.lk](https://quadrate.lk/)

## Contributing and license

Start with the [contribution guide](CONTRIBUTING.md) and [Code of Conduct](CODE_OF_CONDUCT.md).
Merconiq-authored material is [MIT-licensed](LICENSE). Third-party software and
assets retain their [own notices and licenses](docs/THIRD_PARTY_NOTICES.md).
