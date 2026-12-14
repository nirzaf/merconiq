# Merconiq

**Build anything. Manage everything. Powered by .NET.**

Merconiq is an MIT-licensed, self-hosted .NET project building an alternative to Frappe and ERPNext. It uses .NET 11, C# 15, Blazor, MudBlazor and PostgreSQL.

- **[Merconiq Framework](docs/FRAMEWORK.md):** Aiming for a metadata-driven, low-code application framework. The current host has reusable services; it does not yet ship a general-purpose framework SDK.
- **[Merconiq ERP](docs/ERP.md):** Inventory and procurement workflows are available. Finance and other modules are at different stages; full ERPNext parity is a goal, not a claim.

[Documentation site](https://nirzaf.github.io/merconiq/) · [Releases](https://github.com/nirzaf/merconiq/releases) · [Changelog](CHANGELOG.md)

## Getting started

Follow the **[Docker Quickstart](docs/QUICKSTART.md)** to run Merconiq locally and create the first administrator. Use [developer onboarding](docs/DEVELOPERS.md#run-with-a-local-net-sdk) for a native .NET setup.

| I want to… | Go to |
| --- | --- |
| Use the app or import records | [User guide](docs/USER_GUIDE.md) · [Master data](docs/MASTER_DATA_ONBOARDING.md) |
| Integrate or understand the code | [API reference](docs/API.md) · [Architecture](docs/ARCHITECTURE.md) |
| Self-host, build or release | [Deployment](docs/DEPLOYMENT.md) · [CI/CD and releases](docs/CI_CD.md) |
| Contribute | [Contribution guide](CONTRIBUTING.md) · [Security policy](SECURITY.md) |

## Milestones and roadmap

| Milestone | Where it stands |
| --- | --- |
| 1. Pin and map upstream scope | [Source versions pinned](docs/ERPNEXT_PARITY_BASELINE.md); the feature inventory is still growing. |
| 2. Verify core controls | Ledger reconciliation and cash-line evidence verified; [classified reporting remains partial](docs/PARITY_DASHBOARD.md). |
| 3. Qualify ERP modules | [Inventory and procurement implemented](docs/ERP.md); end-to-end ERP coverage is still expanding. |
| 4. Build reusable framework features | [In-process extension seam verified](docs/PARITY_DASHBOARD.md); configurable forms, reports and the public SDK remain targets. |
| 5. Verify companion apps and regional rules | [HR, CRM, Helpdesk, Webshop and country-specific requirements](docs/ROADMAP.md) still need broader implementation and proof. |

See the [full roadmap](docs/ROADMAP.md) and [parity dashboard](docs/PARITY_DASHBOARD.md) for evidence and scope. Milestones are not release dates or a parity percentage.

## Sponsors

<a href="https://quadrate.lk/"><img src="https://quadrate.lk/logo.svg" width="72" height="72" alt="Quadrate Tech Solutions"></a>

**Gold Sponsor:** [Quadrate Tech Solutions](https://quadrate.lk/) · [quadrate.lk](https://quadrate.lk/)

## License

[MIT](LICENSE) for Merconiq-authored material. Third-party software and assets retain their [own notices and licenses](docs/THIRD_PARTY_NOTICES.md).
