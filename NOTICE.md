# Jellycloud plugin for Jellyfin: license and notices

RECHTEINHABER-OFFEN (remove this line once the copyright line below names the rights holder; `package.py --origin` refuses
to build a public feed while it is here)

Copyright (C) 2026 the authors of the Jellycloud plugin. The name of the rights holder is not entered yet.

This program is free software: you can redistribute it and/or modify it under the terms of the GNU General Public License as
published by the Free Software Foundation, version 3 of the License only (SPDX: `GPL-3.0-only`).

This program is distributed in the hope that it will be useful, but WITHOUT ANY WARRANTY; without even the implied warranty of
MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE. See the GNU General Public License for more details.

The full, unmodified text of the license is in the file `LICENSE` (GNU General Public License, version 3, 29 June 2007,
as published at <https://www.gnu.org/licenses/gpl-3.0.txt>). It is also inside every binary archive of the plugin.

## Scope

The license covers everything in this folder (the plugin, its dashboard page, its checks and its packaging scripts). It does
not cover the Jellycloud player apps or the push relay: they are separate programs, are not part of this package and talk to
the plugin only over its HTTP interface.

## Source code

The source is public at <https://github.com/KaterBeratung/Jellycloud-Plugin>. For every published version the complete corresponding source is also
attached to its release (`https://github.com/KaterBeratung/Jellycloud-Plugin/releases/tag/v<version>`), next to the binary archive:

- `Jellycloud_<version>.zip`: the plugin (`Jellyfin.Plugin.Jellycloud.dll`, `LICENSE`, `NOTICE.md`)
- `Jellycloud-source_<version>.zip`: the source of exactly that version, with the build scripts and the locked dependency
  lists (`packages.lock.json`)

Both are listed in the same `SHA256SUMS`. To build: .NET SDK 10 and Python 3.9 or newer, then `python3 package.py` in the
unpacked source folder (see `README.md`, section "Lizenz und Quelltext").

## Third-party components

The binary archive contains no third-party code. The plugin is compiled against the packages below and uses them from the
Jellyfin server at run time; none of them is copied into the DLL or the archive. Versions and hashes: `packages.lock.json`.

| Component | Version | License | Notice from the package |
| --- | --- | --- | --- |
| Jellyfin.Controller, with Jellyfin.Common, .Model, .Data, .Database.Implementations, .Extensions, .Naming, .MediaEncoding.Keyframes | 12.4.0 | GPL-3.0-only | Jellyfin Contributors, <https://github.com/jellyfin/jellyfin> |
| Microsoft.Data.Sqlite.Core | 10.0.14 | MIT | © Microsoft Corporation. All rights reserved. |
| SQLitePCLRaw.core | 2.1.13 | Apache-2.0 | Copyright 2014-2024 SourceGear, LLC |
| Microsoft.AspNetCore.App (shared framework of the .NET 10 SDK, not a package) | 10.0 | MIT | part of .NET, <https://github.com/dotnet/dotnet> |

Resolved only as dependencies of the Jellyfin packages and not referenced by the plugin's code: Diacritics 4.1.8 (MIT),
ICU4N and ICU4N.Transliterator 60.1.0-alpha.356 (Apache-2.0), J2N 2.0.0 (Apache-2.0), Microsoft.EntityFrameworkCore,
.Abstractions, .Analyzers and .Relational 10.0.14 (MIT), NEbml 1.1.0.5 (MIT), Polly and Polly.Core 8.7.0 (BSD-3-Clause).

Used by the checks in `checks/` only, never distributed with the plugin: Microsoft.Data.Sqlite 10.0.14 (MIT) and
SQLitePCLRaw.bundle_e_sqlite3, .lib.e_sqlite3 and .provider.e_sqlite3 2.1.13 (Apache-2.0; they carry the SQLite library,
which is in the public domain).

The plugin talks to Seerr, Radarr, Sonarr and the Jellycloud push relay over their HTTP interfaces. It contains no code of
these projects.

The text of the GNU General Public License itself is Copyright (C) 2007 Free Software Foundation, Inc.; everyone is permitted
to copy and distribute verbatim copies of it, but changing it is not allowed.
