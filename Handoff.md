# HANDOFF – Azu's Secret Vault

- **Ziel:** Eigenständiges Dalamud-Modular-Plugin (API 15, `net10.0`, v`1.0.24.0`, `/azu <modul>`) fertigstellen und restliche In-Game-Pfade verifizieren.
- **Stand:** 19 Module + Debug-Tools-Karte implementiert, 85/85 Tests grün, Debug/Release 0 Warnungen/0 Fehler (17.12.2026). Release-Zip `AzusSecretVault-1.0.24.0.zip` (`4F9C0086E0475518CC7BACFCFEB5F02D24BEE1E191E834D0EB1B6A020C7A2A57`). Cammy & ReActionEX im Spiel bestätigt; `bin`/`obj` bereinigt.
- **Regeln:** Push/Release/`publish.ps1` nur nach Zustimmung; immer erst nach `devPlugins` bauen & testen; auf GitHub nur plugin-notwendige Dateien (keine Skripte/Handoffs/Dumps).
- **Relevante Dateien (Kern & aktuelle Checks):**
  - `src/Plugin.cs`, `src/Core/ModuleManager.cs`, `src/Core/ModuleCatalog.cs`, `src/Commands/VaultCommandRouter.cs`
  - `src/UI/VaultUi.cs`, `src/DebugTools/DebugToolsCard.cs`
  - `src/Modules/ViwiModule.cs` & `src/Modules/CammyModule.cs` (Konflikt-/Import-Pfade)
- **Offener Fehler / Blocker:** keiner. Offen im Spiel:
  - VIWI Auto-Login (Disconnect-Test + Welten-Auswahl) & Werkstatt-Crafting-Queue (mit aktivem Projekt).
  - Unklar: Punkt 19 (Cleanup-Fehler-Sperre nach Reload bestätigen).
- **Build-/Prüfbefehl:** `.\build.ps1` (Test/Build/Install nach `devPlugins`); Paket-Gate: `tools/verify-package.ps1`; Publish (nur nach Zustimmung): `AzusPlugins\publish.ps1`.
- **Nächster Schritt:** VIWI Auto-Login (nach Disconnect) und Werkstatt-Crafting-Queue in-game testen; Cleanup-Sperre (Punkt 19) gegenchecken.