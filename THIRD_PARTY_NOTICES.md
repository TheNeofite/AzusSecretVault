# Third-Party Sources

This file is generated from `module-sources.json` by `tools/generate-third-party-notices.ps1`.
Do not edit it manually; update the structured source record and regenerate it.

## Imported modules

### ReActionEX

* Module id: reaction-ex
* Original plugin: ReActionEx
* Original author: Taurenkey
* Repository: https://github.com/Taurenkey/ReActionEX
* Reviewed version: 1.0.1.2
* Reviewed commit: 63582cf780112539e03a893e4477950137407b10
* Adaptation notes: Full ReActionEX plugin port as a Vault module with an /azu reaction command instead of /reaction, a one-time import of ReActionEx.json, and suspension while the original plugin is loaded. All feature modules are ported (Action Stacks, auto face target, Decombos, auto cast cancel/dismount/target, focus/refocus target, camera-relative actions, frame alignment, spell auto-attacks, queue more/adjustments, macro queue, turbo hotbars, player names in commands, ground-target helpers, fractionality, unassignable actions) on a shared UseAction pipeline. ECommons and the Hypostasis framework are replaced by Vault services and ClientStructs.

### Bundle of Tweaks

* Module id: bundle-of-tweaks
* Original plugin: Automaton
* Original author: Jaksuhn
* Repository: https://github.com/Jaksuhn/ffxiv-bundleoftweaks
* Reviewed version: 0.0
* Reviewed commit: 2ab8e3d630acbef87fa91baeb7140c5f32176d09
* Adaptation notes: Vault Tweaks adaptation of seven Bundle of Tweaks options (Anti-AFK, Auto Merge, Faster NPC Repair All, Retrieve All Materia, Sniper no Sniping, Timezone Translator, Wondrous Tails Click To Open) with independent switches, a one-time best-effort import of the original ezAutomaton.yaml, an /azu bundle command, and suspension while the original Automaton plugin is loaded. The clib helper library and the upstream task framework are replaced by Vault services and small frame loops; the TimeZoneNames package is replaced by an offset-based local time zone label.

### Fate Tool Kit (Date With Destiny)

* Module id: fate-toolkit
* Original plugin: Automaton
* Original author: Jaksuhn
* Repository: https://github.com/Jaksuhn/ffxiv-bundleoftweaks
* Reviewed version: 0.0
* Reviewed commit: 2ab8e3d630acbef87fa91baeb7140c5f32176d09
* Adaptation notes: Vault module port of CBT's Fate Tool Kit (Date With Destiny): FATE tracker window, filters, sort order, blacklist, grind-mode selection, the relic zone-item grind modes and BossMod obstacle-map generation. The automation can run on the module's own frame loop or on the bundled clib task engine (https://github.com/Jaksuhn/clib, commit ad7905a86042cf79583aba5123504ca9ffd24f0e), and optionally uses vnavmesh, BossMod and Lifestream IPC. The Yokai grind mode is not ported. /azu fate replaces /dwd and /vfate.

### XA Slave

* Module id: xa-slave
* Original plugin: XASlave
* Original author: xaio
* Repository: https://github.com/xa-io/XA-Slave
* Reviewed version: 0.0.0.78
* Reviewed commit: 91b537f75def5849e0d11b1bfc5b3ba3c7bdfc70
* Adaptation notes: Vault Tweaks adaptation of the locally enabled XA Slave helper features with independent switches, a one-time import of XASlave.json, an /azu xa command instead of /xa, and suspension while the original XA Slave plugin is loaded. Ported: popup cleaner, XA Peep (slim tracker without database history or targeter overlays), AutoRetainer ship bailout and startup recovery, skip cutscenes (hook set adapted from BoxuChan/Skippy without its telemetry, tester gating or party matching), and Doze & Sit Anywhere (adapted from SoyaX/DozeAnywhere). The XA FC chest extensions were added to the existing Pandora's Box FC chest tweak. Not ported: hotkey manager, expanded right-click search and title-as-name.

### VIWI

* Module id: viwi
* Original plugin: VIWI
* Original author: VeraNala
* Repository: https://github.com/VeraNala/VIWI
* Reviewed version: 0.0.0.62
* Reviewed commit: b03d6255a560885d98ae03ae1652dbc3f8281f91
* Adaptation notes: Vault Tweaks adaptation of VIWI's AutoLogin and Workshoppa with independent switches, a one-time import of VIWI.json, an /azu viwi command instead of /viwi, and suspension while the original VIWI plugin is loaded. AutoLogin omits client restart, region recovery and the quick-launch overlay; Workshoppa omits the Grindstone shop and the experimental leveling mode. ECommons is replaced by Vault services.

### Cammy Camera

* Module id: cammy-camera
* Original plugin: Cammy
* Original author: UnknownX7
* Repository: https://github.com/UnknownX7/Cammy
* Reviewed version: v2.1.1.2
* Reviewed commit: c9895b2ca7a4d285aa967be46a2963cbaddd7282
* Adaptation notes: Complete instance-owned port of Cammy v2.1.1.2 and the required Hypostasis subset (commit c230760c7bbc85a6e37b8477012dcd92ab700dc7), including Free Cam, camera hooks, presets and inline vault settings; the upstream QoL Bar IPC integration is intentionally omitted.

### BDTH Housing Tools

* Module id: bdth-housing
* Original plugin: BDTHPlugin
* Original author: LeonBlade
* Repository: https://github.com/LeonBlade/BDTHPlugin
* Reviewed version: 1.7.4.2
* Reviewed commit: 0723f057cba2b8be97ed8f8aa9e2a9d6beef676d
* Adaptation notes: Instance-owned port of Burning Down the House 1.7.4.2 (housing item position and rotation controls, gizmo, furnishing list, place-anywhere patches and debug window) with original-style floating controls, furnishing list and debug windows, inline vault settings and an /azu bdth command instead of a separate /bdth command.

### Custom Loading Screens

* Module id: custom-loading-screens
* Original plugin: CustomLoadingScreens
* Original author: Abyeon
* Repository: https://github.com/Abyeon/CustomLoadingScreens
* Reviewed version: 0.0.0.5
* Reviewed commit: a54e6bc5993f61ab9d13511709cf1e2bca9d4048
* Adaptation notes: Instance-owned port of Custom Loading Screens 0.0.0.5 with an isolated image list, inline vault settings, an /azu loadingscreens command instead of /customloadingscreens, VanillaPlus-style trigger-driven loading screen presentation with generation-checked asynchronous texture loading, and conflict suspension for the original plugin, Fancy Loading Screens and VanillaPlus' FancyLoadingScreens feature; FancyLoadingScreens handling adapted from VanillaPlus commit 21debe4769627827f7fd4a85a8f800a321af461b.

### Dropbox Trading

* Module id: dropbox-trade
* Original plugin: Dropbox
* Original author: kawaii
* Repository: https://github.com/kawaii/Dropbox
* Reviewed version: 1.0.0.6
* Reviewed commit: 012f11da49d3e5b1f31599111e84631819a52940
* Adaptation notes: Instance-owned port of Dropbox 1.0.0.6 (automatic trade accept, item trade queue with gil, player trade queue and the native item-offer hook) with isolated module settings, an inline vault UI, an /azu dropbox command instead of /dropbox, its own frame task queue and throttlers instead of ECommons, and suspension instead of a second automation while the original Dropbox plugin is loaded.

### Flash

* Module id: flash
* Original plugin: Flash
* Original author: MrReeh
* Repository: https://github.com/mr-reeh/flash
* Reviewed version: 0.4.0.0
* Reviewed commit: 9277a246a938e520d610d2a7fed41e813388ac1d
* Adaptation notes: Vault adaptation of Flash 0.4.0.0 (emote/action driven gear changes through Glamourer IPC, captured-state restore, per-slot selection and a debug log) with isolated module settings, an inline vault UI, an /azu flash command instead of /flash, and suspension while the original Flash plugin is loaded. The unused native inventory helper is omitted.

### VanillaPlus

* Module id: vanilla-plus
* Original plugin: VanillaPlus
* Original author: MidoriKami
* Repository: https://github.com/MidoriKami/VanillaPlus
* Reviewed version: 1.4.6.16
* Reviewed commit: 165c5830cf6b7105919a1ec0fb796583a59a3b42
* Adaptation notes: Vault Tweaks adaptation of the enabled VanillaPlus modifications (banner suppression, aetherytes on top, system configuration search bar, player map markers, chat window lock button) with independent per-option switches and settings, a one-time import of the original configuration, an /azu vanilla command instead of /vanilla, and suspension while the original VanillaPlus plugin is loaded. The stale DutyLootPreview entry of the installed version has no implementation upstream anymore and is not ported.

### Simple Tweaks

* Module id: simple-tweaks
* Original plugin: SimpleTweaksPlugin
* Original author: Caraxi
* Repository: https://github.com/Caraxi/SimpleTweaksPlugin
* Reviewed version: 1.15.0.9
* Reviewed commit: d6a27f1acf7eb0da4a89459fe23960a9ded769fb
* Adaptation notes: Vault Tweaks adaptation of the enabled Simple Tweaks options with independent per-option switches and settings, a one-time import of the original per-tweak configuration, an /azu simple command instead of /st, and suspension while the original Simple Tweaks plugin is loaded. The old Stop Crafting Button option is mapped to its upstream successor Improved Crafting Log.

### Pandora's Box

* Module id: pandoras-box
* Original plugin: PandorasBox
* Original author: Taurenkey, croizat, NightmareXIV
* Repository: https://github.com/PunishXIV/PandorasBox
* Reviewed version: 1.7.0.8
* Reviewed commit: a4d5970f145df49d5a0599e09ac28a0ef2137c56
* Adaptation notes: Vault Tweaks adaptation of the enabled Pandora's Box features with independent per-feature switches and settings, a one-time import of the original configuration, an /azu pandora command instead of /pandora, and suspension while the original Pandora's Box plugin is loaded. ECommons is replaced by instance-owned task queues, throttlers and native helpers.

## First-party components

* Module id: housing-alert
* Feature name: Housing Alert
* Original plugin: Azu's Secret Vault
* Original author: Neofite
* Repository: this source tree (public repository URL pending)
* Reviewed version: 1.0.0.0
* Reviewed commit: first-party-2026-12-17

* Module id: vault-diagnostics
* Feature name: Vault Diagnostics
* Original plugin: Azu's Secret Vault
* Original author: Neofite
* Repository: this source tree (public repository URL pending)
* Reviewed version: 1.0.0.0
* Reviewed commit: initial-workspace-snapshot-2026-12-16

* Module id: enhanced-context-menu
* Feature name: Enhanced Context Menu
* Original plugin: Enhanced Context Menu
* Original author: exatrines
* Repository: this source tree (public repository URL pending)
* Reviewed version: 1.1.2.0
* Reviewed commit: local-snapshot-2026-12-16

* Module id: high-fps-physics
* Feature name: High FPS Physics
* Original plugin: HighFpsPhysicsPlugin
* Original author: ItsLunaYup
* Repository: this source tree (public repository URL pending)
* Reviewed version: 10.0.0.0
* Reviewed commit: local-snapshot-2026-12-16

* Module id: ping-display
* Feature name: Ping Display
* Original plugin: PingPlugin
* Original author: karashiiro
* Repository: this source tree (public repository URL pending)
* Reviewed version: 2.11.1.0
* Reviewed commit: local-snapshot-2026-12-16

* Module id: no-clippy
* Feature name: NoClippy
* Original plugin: NoClippy
* Original author: UnknownX7
* Repository: this source tree (public repository URL pending)
* Reviewed version: 0.5.0.24
* Reviewed commit: local-snapshot-2026-12-16

* Module id: third-party-plugins
* Feature name: Third-Party Plugins
* Original plugin: Azu's Secret Vault
* Original author: Neofite
* Repository: this source tree (public repository URL pending)
* Reviewed version: 1.0.0.0
* Reviewed commit: first-party-2026-12-31

* Vault core and settings UI: Neofite.

The UI foundation in `Theme.cs`, `Widgets.cs` and parts of `VaultUi.cs` was
derived from the author's own `ActionEffectRangeReborn` project.

