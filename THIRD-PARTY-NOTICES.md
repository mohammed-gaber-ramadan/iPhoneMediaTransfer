# Dependencies and licensing

Project source: MIT license, see LICENSE.

- .NET / WPF runtime: Microsoft / .NET Foundation and contributors; distributed
  under their applicable open-source licenses. Self-contained publication includes
  runtime components. Retain the published runtime's applicable notices.
- Microsoft.Data.Sqlite: Microsoft / .NET Foundation; MIT licensed. The package
  transitively supplies SQLitePCLRaw and SQLite. Preserve package license notices
  in a distributable release and audit the restored dependency graph.
- SQLitePCLRaw: Eric Sink and contributors; Apache-2.0 license.
- SQLite engine: public domain, subject to the project's published terms.
- Windows SDK/WPD components: part of Windows and its developer SDK, not project
  source or redistributed Apple software.
- Apple Devices / Apple mobile-device drivers: separately installed Apple
  software; not included or redistributed by this project.
- Inno Setup: build-time packaging tool under its published license; the installer
  script does not bundle the compiler.

This is a dependency inventory, not a replacement for the upstream license texts.
No binary redistribution was performed in this delivery. Collect the exact
restored/published dependency notices and an SBOM before a production release.
