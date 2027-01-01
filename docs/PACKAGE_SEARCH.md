# Package discovery

Veyra uses NuGet as its package ecosystem. Veyra 1.2 adds the first layer of package
discovery without introducing a first-party Veyra registry: package metadata and search come
from the public NuGet search service, and installation continues to use Veyra's existing
restore and lock-file pipeline.

## Searching

```bash
veyra search Raylib
veyra search json --take 3
```

`veyra search <query> [--take <n>]` queries the NuGet search service
(`https://azuresearch-usnc.nuget.org/query` by default), prints matching package IDs, latest
stable versions and descriptions, and exits 0. `--take` limits the number of results (default
10, valid range 1–50).

Example output for a query on the public service:

```text
NuGet packages matching 'Raylib' (3):

Raylib-cs 8.1.0
  C# bindings for raylib
  https://www.nuget.org/packages/Raylib-cs/8.1.0

Add a package with: veyra add <Package>[@<version>]
```

Errors:

- `VEY5435` — missing search query; usage is printed on stderr.
- `VEY5436` — invalid `--take` value.
- Network or service failures print `VEY5437` and exit 1; existing package commands and
  builds do not depend on the search service.

## Installing and restoring

Search returns NuGet package IDs. Add a package with:

```bash
veyra add Raylib-cs@8.1.0
veyra restore
veyra update Raylib-cs
veyra remove Raylib-cs
```

Resolution, transitive dependencies, target-framework asset selection, native asset selection,
`veyra.lock.json`, `obj/project.assets.json`, `packages/<id>/<version>/` and the NuGet global
package cache fallback work as in Veyra 1.1. Sources come from `[packages]` in `veyra.toml`
(local directories or NuGet v3 flat-container endpoints, default
`https://api.nuget.org/v3-flatcontainer/`).

## Browser compatibility

When targeting `browser-wasm`, restored native assets are validated during publish. Native
libraries for browser-wasm, native-only desktop assets and native header imports report
`VEY5444` (see [WEBASSEMBLY.md](WEBASSEMBLY.md)). Managed .NET assemblies work normally.

## What Veyra 1.2 does not provide

- No Veyra-hosted package registry, package publishing, accounts, ownership or namespaces.
- No separate Veyra package format; packages are NuGet packages (`.nupkg`).
- No dependency-confusion protection beyond the configured `[packages]` sources, lock file and
  SHA-256 checksums of downloaded packages.
- A future registry needs verified ownership, immutable versions, signed provenance, security
  advisories and moderation. The website Packages page documents this boundary and does not
  show fake package counts or fake search results.
