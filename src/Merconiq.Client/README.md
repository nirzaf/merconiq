# Merconiq.Client internal evaluation

Do not add this project to the default solution, packages, Docker build, or deployed
site yet. It evaluates a read-only NetWasm.UI catalogue for `/preview/items`.
The current production UI remains unchanged. This client expects a same-origin
cookie-authenticated `GET /preview/api/items` accepting page and pageSize and
returning only id, itemCode, description, totalCount, page and pageSize.
It neither sets credentials nor stores tokens.

Build from this directory with `dotnet publish -c Release` with the pinned
toolchain. The evaluation shell expects assets at the root of a disposable
local host. Do not mount it into the Merconiq release until base-path isolation,
server auth, all workflows and dependency notices are verified. No compiler or
browser artifacts are checked in. The NetWasm SDK/compiler is governed by the
[NetWasm Community License](https://github.com/zion-sati/NetWasm/blob/v0.17.0/LICENSES/LicenseRef-NetWasm-Community-1.0.txt);
the application source stays MIT. Some application scaffolding follows the
[MIT NetWasm.UI template](https://github.com/matengo/NetWasm.UI/tree/v0.21.0/templates/NetWasm.UI.Templates).
Retain upstream copyright and notices. This evaluation is not a release
or authorization to ship compiler tooling.
