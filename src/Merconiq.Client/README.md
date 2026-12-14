# Merconiq.Client internal evaluation

Do not add this project to the default solution, packages, Docker build, or deployed
site yet. It evaluates a read-only NetWasm.UI catalogue for `/preview/items`.
The current production UI remains unchanged. This client expects a same-origin
cookie-authenticated `GET /preview/api/items` accepting page and pageSize and
returning only id, itemCode, description, totalCount, page and pageSize.
It neither sets credentials nor stores tokens.

Build from this directory with `dotnet publish -c Release` with the pinned
toolchain, publishing outside the Web project's content and static-file roots.
In an isolated Development instance with a synthetic database and a loopback
listener, opt in with `Preview__ItemCatalogue__Enabled=true` and set
`Preview__ItemCatalogue__PublishedAssetsDirectory` to the absolute path to
the browser publish directory. Both the shell at `/preview/items` and its
`/preview/assets/` files require an existing Merconiq Identity session and
current View capability. Sign in normally before visiting the shell. Other
assets and server routes remain unchanged. Without opt-in, the routes are
absent; in Production they cannot be enabled through these settings.
Do not add this client to Merconiq releases or use real customer records.
No compiler or browser artifacts are checked in. The NetWasm SDK/compiler is governed by the
[NetWasm Community License](https://github.com/zion-sati/NetWasm/blob/v0.17.0/LICENSES/LicenseRef-NetWasm-Community-1.0.txt);
the application source stays MIT. Some application scaffolding follows the
[MIT NetWasm.UI template](https://github.com/matengo/NetWasm.UI/tree/v0.21.0/templates/NetWasm.UI.Templates).
Retain upstream copyright and notices. This evaluation is not a release
or authorization to ship compiler tooling.
