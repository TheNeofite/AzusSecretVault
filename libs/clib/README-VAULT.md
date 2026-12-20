# clib (bundled library)

This folder contains the `clib` helper library used only by the Fate Tool Kit module.

* Upstream: https://github.com/Jaksuhn/clib
* Author: croizat (package id `croizat.clib`)
* Reviewed commit: `ad7905a86042cf79583aba5123504ca9ffd24f0e` (2026-12-15)
* Local adaptation:
  * the project is built as a plain library (`Use_DalamudPackager=false`),
  * the upstream `FFXIVClientStructs` project reference and the SDK version check were removed;
    the Dalamud .NET SDK provides the matching client structs,
  * the upstream package dependencies (`AllaganLib.GameSheets`, `LuminaSupplemental.Excel`) are kept,
  * only `CLibModule.Automation` is initialized by the vault.

The source files are unchanged copies of the upstream files. See the module source record for the
Fate Tool Kit module for the attribution of the surrounding port.
