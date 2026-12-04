# Sysacta

A native Windows control MCP server for AI agents.

Sysacta is a Windows 11 desktop utility that exposes structured system-management tools through the Model Context Protocol (MCP). It is designed for local and self-hosted personal AI agents without granting arbitrary shell or GUI access.

> **Status:** The foundation (Phase 0 and 1A: MCP server, per-client Bearer tokens and permissions, bounded audit log, WPF management console and tray icon), the standard audio tools (Phase 1B, with a device/alias page), and the experimental default audio device tool (`audio_set_default_device`, Phase 1B-EXP, disabled by default and **not yet verified on real hardware**) are implemented, as are the basic display tools (Phase 1C-1: list, state, brightness, contrast, mode listing) and the display mode, power and input tools (Phase 1C-2, all disabled by default). Display **reads** were verified on two external monitors; **changing brightness or contrast has not been verified on real hardware; mode, power and input changes were verified on one monitor only (DELL P2314H), where turning the monitor back on from Sysacta did not work**, and internal panels are untested (see [docs/phase-1c-1-progress.md](docs/phase-1c-1-progress.md) and [docs/phase-1c-2-progress.md](docs/phase-1c-2-progress.md)). Phase 1D media tools are implemented; **Windows read-only enumeration, state reads, and session-ID retention across a reconciled list change were verified, but no media controls were exercised**. Current-session matching is rejected as ambiguous when GSMTC exposes a different COM identity; application-specific control behavior and actual playback changes remain unverified (see [docs/phase-1d-progress.md](docs/phase-1d-progress.md)). Later tools (apps, networking, Bluetooth) are listed below with their verification status. State-changing audio tools have only partly been verified on real hardware (see [docs/manual-tests.md](docs/manual-tests.md)). There are no release builds yet; build from source. See [docs/phase-1b-progress.md](docs/phase-1b-progress.md) and [docs/phase-1b-exp-progress.md](docs/phase-1b-exp-progress.md) for verification results and known limitations.

## Currently available

| Tool | Description | Default |
| --- | --- | --- |
| `audio_get_state` | Master volume (0–100), mute state and identity of an audio endpoint (default device or id/alias) | Enabled |
| `audio_set_volume` | Sets the absolute master volume (0–100) and verifies it by reading it back | Enabled |
| `audio_list_devices` | Output and input endpoints with state, default roles, aliases, volume and mute | Enabled |
| `audio_set_mute` | Mutes or unmutes an endpoint and verifies it | Enabled |
| `audio_list_sessions` | Per-app playback sessions of an output device | Enabled |
| `audio_set_app_volume` | Sets the volume of one app session (by `session_id`) and verifies it | Enabled |
| `audio_set_app_mute` | Mutes or unmutes one app session and verifies it | Enabled |
| `audio_set_default_device` | **Experimental** (undocumented Windows COM API, unverified on real hardware): sets the default audio device by direction and role (`console` / `multimedia` / `communications` / `all`) | Disabled (Experimental) |
| `display_list_devices` | Active displays with id, kind, connection, current desktop mode and aliases | Enabled |
| `display_get_state` | Current mode, brightness and contrast (0–100) of a display, with per-feature support status | Enabled |
| `display_set_brightness` | Sets hardware brightness (DDC/CI, or Windows control for internal panels) and verifies it; `device: "all"` reports each display | Enabled |
| `display_set_contrast` | Sets hardware contrast over DDC/CI and verifies it | Enabled |
| `display_list_modes` | Resolution / refresh rate combinations Windows enumerates (nothing is applied) | Enabled |
| `display_set_mode` | Applies a listed mode to one non-primary display after Windows' test; not saved; restorable locally from the tray menu or the Devices page | Disabled |
| `display_set_power` | Turns one external monitor on or into its power-saving off state over DDC/CI (MCCS 0xD6, values 0x01/0x04 only) | Disabled |
| `display_set_input` | Switches one external monitor to an input it declares with a standard MCCS 2.x meaning (0x60) | Disabled |
| `media_list_sessions` | Lists system media sessions, safe app labels and supported operations | Enabled |
| `media_get_state` | Reads state, metadata and timeline for one media session | Enabled |
| `media_play` / `media_pause` / `media_stop` | Request an explicit playback state | Enabled |
| `media_next_track` / `media_previous_track` | Request one track skip | Enabled |
| `media_seek` | Request an absolute position within the reported seek range | Enabled |
| `power_get_state` | AC power, battery (presence, charging, percent, estimated time), battery saver, active plan and sleep/hibernate/Modern Standby support; unknown values are null | Enabled |
| `power_list_plans` | Power plans (id, OS name, active) | Enabled |
| `power_set_plan` | Makes an existing plan active and verifies it (kept by Windows after restart) | Disabled |
| `power_lock` | Locks the Windows session (accepted only; the lock state cannot be read) | Enabled |
| `power_sleep` | Requests normal sleep (never hibernation or forced) | Disabled |
| `power_shutdown` / `power_restart` | Request a normal, non-forced shutdown / restart; apps with unsaved work or the user can stop it | Disabled |
| `system_get_status` | CPU usage (all processor groups, ~1 s window), physical memory, uptime, per-GPU utilization (busiest engine and per engine) and GPU memory in use | Enabled |
| `system_get_hardware` | Windows edition/version/build, processors and core topology, installed and OS-usable RAM, GPUs (name, PCI ids, 64-bit memory sizes), PC manufacturer/model; no serials or names | Enabled |
| `system_get_temperatures` | GPU driver temperature and ACPI thermal zones; CPU, GPU hotspot/memory and drive temperatures are reported as not collected | Enabled |
| `system_get_storage` | Logical volume capacity of local fixed drives (total, free, available to the user, used) | Enabled |
| `notification_send` | Shows a plain-text Windows notification from Sysacta (title and body; rate limited) | Enabled |
| `app_list_available` | Apps the local user registered and allowed, with an opaque `app_id` and the state of the approved file | Enabled |
| `app_list_running` | Running processes of the allowed apps with `pid`, exact `start_time` and `app_match` (`managed` = launched by Sysacta, `estimated` = only observed) | Enabled |
| `app_launch` | Launches an allowed app by `app_id` with its approved executable and fixed arguments (no-op when already running); unavailable while Sysacta runs elevated | Enabled |
| `app_close` | Asks an app Sysacta launched (one process, one window) to close normally (WM_CLOSE); never forces | Disabled |
| `process_list_running` | Processes of the current user and session: `pid`, exact `start_time`, name, matching `app_id`, whether it may be terminated | Enabled |
| `process_terminate` | **Force-terminates** one process Sysacta launched, by `pid` + exact `start_time` (unsaved data is lost) | Disabled |
| `network_get_status` | Adapters that are up, every adapter holding an IPv4/IPv6 default route, and Windows' own connectivity level (no probe is sent) | Enabled |
| `network_list_adapters` | Adapters with stable id, kind, administrative / operational / media state, link speed, IPv4/IPv6 addresses and aliases | Enabled |
| `network_get_traffic` | Per-adapter traffic over a ~1 s window from the 64-bit OS counters (totals, deltas, bit/s); never summed | Enabled |
| `network_set_adapter_enabled` | **Dangerous**: enables or disables one physical wired/Wi-Fi adapter. **Not available in this version** (hidden and refused) until its completion is verified on real hardware | Disabled |
| `bluetooth_list_devices` | Paired Bluetooth devices with stable id, transport (Classic / LE), presence, Windows' connected flag, aliases, and the adapter's radio state | Enabled |
| `bluetooth_get_state` | The same observation for one paired device (id or alias) | Enabled |
| `bluetooth_connect` / `bluetooth_disconnect` | **Not available in this version** (hidden and refused): no official Windows API with a verifiable completion contract | Disabled |

"Enabled" applies to new installations. Experimental tools and newly added tools on upgrade start disabled and are not granted to existing clients. Tools marked **Not available in this version** can be neither enabled nor granted, and any older saved permission for them is cleared on upgrade. A device id always wins over an alias; aliases can no longer contain `{` or `}` (existing ones stop resolving and are flagged on the Devices page for renaming). Only one Sysacta process can use the data folder at a time (also across Windows sessions and elevated/non-elevated launches); close a running instance, including an older version, before starting another or updating. Device aliases are managed on the **デバイス** (Devices) page of the console. Display support depends on the monitor, cable, dock and the monitor's DDC/CI setting; mirrored displays cannot be adjusted over DDC/CI. `display_get_state` with `include_switching: true` reports the power state and the `input_id` values (the capabilities query can take several seconds). A monitor that is switched off or to an input without a signal may stop answering, so Sysacta cannot always switch it back: make sure the monitor's power button and menu are within reach before enabling these tools.

Power transitions report `verification: "accepted"`: Windows accepted the request, which does not prove that the PC locked, slept or stopped. While a transition runs every other state change is refused with `BUSY`. After an accepted sleep, state changes resume when Windows reports the resume; after an accepted shutdown or restart that did not happen, the local user resumes them from the **概要** (Overview) page. No power operation has been verified on real hardware yet ([progress](docs/phase-1e-progress.md)).

System monitoring is read-only and uses documented Windows APIs only (PDH, DXGI, WDDM adapter performance data, Win32, fixed WMI queries); no driver is installed or loaded. Values that cannot be read are `null` with a reason and are never estimated: CPU temperatures need a kernel driver and are not available ([progress](docs/phase-1f-progress.md)).

Notifications use the Windows desktop notification API without extra dependencies. At startup Sysacta creates a per-user Start menu shortcut (`Sysacta.lnk`), which Windows requires to attribute notifications to the app; an existing shortcut of that name that does not point to this copy (another application, or another Sysacta copy that still exists) is left alone and the tool is then unavailable; to switch copies, delete the shortcut and restart. The shortcut is checked again before every send. `verification: "accepted"` means Windows accepted the request, not that it was displayed or seen. The text can appear in the notification center and on the lock screen, so do not send secrets. Sends are limited to 5 per 60 seconds, at least 2 seconds apart, across all clients. Registration and display were verified once with the portable build on one PC; MCP-originated sends, disabled notifications and the installer layout are unverified ([progress](docs/phase-1g-progress.md)). A portable copy that is deleted leaves the shortcut behind.

Apps are managed on the **アプリ** (Apps) page: Start menu discovery (shortcuts are only read), manual registration of an `.exe` with fixed arguments (one per line), allowing, re-approval and deletion. Nothing found or registered is allowed until the local user turns it on, and MCP can neither register nor allow anything nor pass a path, argument, URL or environment. Only plain `.exe` files on a local fixed drive qualify; shells, script hosts, interpreters, installers/updaters, administration tools, programs in the Windows folder, packaged (Store) apps, Sysacta itself and paths through junctions or symbolic links are refused. The approved file is pinned by volume, file id, size and SHA-256 and re-verified before every launch while the file and its folders are locked against replacement; an updated or replaced file must be re-approved (which turns the permission off again). Closing and termination are limited to processes Sysacta itself launched with `app_launch` from the approved file, since Sysacta last started and under the current approval, of the current user and session at normal integrity; apps you started yourself are listed as `estimated` and never closed or terminated (Windows offers no documented way to prove which file a running process was loaded from). Sysacta, its parent, protected, critical and elevated processes are never terminated. Registering an app is a trust decision: Sysacta cannot limit what the app itself does. Launch, normal close and termination were checked once with one harmless real app on one PC; see [progress](docs/phase-2a-progress.md) for what is unverified.

Networking uses IP Helper tables and Windows' own connectivity result; Sysacta sends no traffic to any host. Adapters are identified by `net-` + their interface GUID; aliases are managed on the **デバイス** page. `network_set_adapter_enabled` is implemented but not offered in this version: Windows documents no completion contract for the underlying method, so the tool stays hidden and every call is refused until that is verified on real hardware. When offered, it appears only while Sysacta runs as administrator (started by the local user) and refuses anything that might carry traffic: an adapter that is up or connected, has an IP address or a route, is stacked with another interface, or is a loopback, VPN/tunnel (e.g. Tailscale), Hyper-V/WSL or other virtual adapter. Because the path of a remote MCP connection cannot be known (a loopback proxy such as Tailscale Serve hides it), the decision never relies on the caller's address. Recover a disabled adapter locally from Windows Settings > Network & internet > Advanced network settings. Reads and changes have not been verified on real hardware yet ([progress](docs/phase-2b-progress.md)).

Bluetooth lists only devices already paired with the PC, from Windows' own paired-device records (official paired-state selectors): Sysacta does not explicitly request scanning, opening a device, connecting, service discovery, pairing or a radio change; what Windows does internally to answer that enumeration has not been verified on hardware. `presence` is Windows' cached observation, not a check that the device is reachable or powered on. Devices are identified by `bt-` + a keyed hash (the key is private to the installation, so the id does not reveal the device's address) of the transport and Windows' endpoint id, so a dual-mode device can appear once per transport, and unpairing and pairing again (or resetting Sysacta's data) may give a new id (re-bind the alias on the **デバイス** page). `connection_state` is Windows' "connected to the system" flag, not the state of a particular profile (audio, input, network). Addresses, profiles and battery levels are not returned. Connecting and disconnecting are not offered: the only official candidates are an audio-driver property whose success only means "an attempt was made", and GATT sessions whose release does not guarantee a disconnect; use Windows Settings > Bluetooth & devices. Reads have not been verified on real hardware yet ([progress](docs/phase-2c-progress.md)).

## Design principles

- Windows-native, using C# and .NET 10 LTS.
- Modern WPF management console and system tray operation.
- Streamable HTTP transport with per-client Bearer tokens.
- Fine-grained tool permissions; potentially disruptive operations disabled by default.
- Local audit logs, explicit result verification where possible, and no telemetry.
- No arbitrary command execution, file access or GUI automation.
- Localhost by default; optional remote access through a trusted HTTPS reverse proxy.

## Build and run

Requirements: Windows 11 x64 and the .NET SDK version in [global.json](global.json), exactly (no roll-forward). Install that version from [.NET downloads](https://dotnet.microsoft.com/download/dotnet/10.0) or with the official `dotnet-install` script; it installs next to any SDK you already have.

```powershell
dotnet build Sysacta.sln -c Release
dotnet test Sysacta.sln -c Release
src\Sysacta.App\bin\Release\net10.0-windows10.0.19041.0\Sysacta.exe
```

### Pinned dependencies

NuGet versions are declared in `Directory.Packages.props` and the resolved graph (with content hashes) in each project's `packages.lock.json`. A normal restore works on Windows and WSL/Linux; CI runs `scripts/ci/restore-locked.ps1`, which fails if a lock file is missing, differs or does not match what was restored. Packages come from nuget.org only ([NuGet.Config](NuGet.Config)). The smoke test's MCP client has its own `scripts/ci/package-lock.json`, installed with `npm ci --ignore-scripts`; Node.js and npm versions are the `engines` of `scripts/ci/package.json`.

To change a dependency or a tool version on purpose:

1. NuGet: edit `Directory.Packages.props` or the project references (SDK: `global.json`), then regenerate the lock files **on WSL/Linux**. On Windows the desktop framework prunes some packages from the graph, and lock files regenerated there no longer restore in locked mode on Linux (CI would not notice).

   ```bash
   dotnet restore Sysacta.sln --force-evaluate
   ```

2. npm: edit `scripts/ci/package.json` (for Node.js, set `engines.node` and the npm version bundled with it), then regenerate the lock file with that npm.

   ```bash
   npm install --prefix scripts/ci --package-lock-only --ignore-scripts --engine-strict --registry=https://registry.npmjs.org/
   ```

3. Review the lock file diff (never edit lock files by hand), then run the locked restore, the tests and both vulnerability checks.

   ```bash
   dotnet restore Sysacta.sln --locked-mode
   ```

   ```bash
   dotnet list Sysacta.sln package --vulnerable --include-transitive
   ```

   ```bash
   npm audit --prefix scripts/ci
   ```

On first start Sysacta opens the management console, starts the MCP server on `http://127.0.0.1:8765/mcp` and keeps running in the notification area when the window is closed (use the tray menu → 終了 to exit). Data (settings, token hashes, audit log) is stored in `%LOCALAPPDATA%\Sysacta`.

## Connecting an MCP client

1. Open the console → **クライアント** (Clients), enter a name and click **発行** (Issue). The token is shown only once.
2. Click **接続設定をコピー** (Copy connection settings) and add it to your client. The format differs between clients; a typical one is:

```json
{
  "mcpServers": {
    "sysacta": {
      "url": "http://127.0.0.1:8765/mcp",
      "headers": { "Authorization": "Bearer YOUR_TOKEN" }
    }
  }
}
```

3. Allow or deny individual tools per client on the same page; enable or disable tools globally on **ツール** (Tools). Changes apply to the next request.

Every request needs a valid token, including from localhost.

### Remote access (Tailscale Serve)

Keep the default localhost binding and let an HTTPS reverse proxy forward to the `/mcp` endpoint. With Tailscale Serve, include `/mcp` in the target, because Serve strips the mount path before forwarding:

```bash
tailscale serve --bg --set-path /sysacta http://127.0.0.1:8765/mcp
```

Then, in the console under **接続** (Connection), add the proxy's host name (for example `my-pc.tailnet-name.ts.net`) to the allowed host names and set the external URL (`https://my-pc.tailnet-name.ts.net/sysacta`) so that "copy connection settings" uses it. Clients use that external URL.

Troubleshooting: rejected requests are recorded in the audit log with their method and path — `HostNotAllowed` / `OriginNotAllowed` (403) or an authentication failure code (401). If nothing appears in the audit log, the request did not reach Sysacta; check the proxy and that the client process actually has the token (for example, Codex reads `bearer_token_env_var` in its background app-server, which must be restarted after the variable is set). Behind a proxy every request appears to come from `127.0.0.1`, so the audit log cannot tell remote clients apart by address, and the per-address limits (requests and recorded rejections) are shared. Rejections beyond the recording limits, and requests refused with 429, are only counted: they appear as aggregated records (`×count`) once a minute. Open TCP connections are limited per non-loopback peer address (16 of 64) before any HTTP is read; loopback peers, including a local proxy, are not limited individually and share the overall limit. Idle connections (kept-alive ones, and new ones that send nothing) are closed after 30 s, and connections that start but do not finish their headers after 10 s; excess connections are closed without an HTTP response or audit record.

## Architecture and specification

See the [implementation specification (日本語)](docs/spec.md) for the agreed requirements, proposed MCP tools, architecture, security model and acceptance criteria.

For contributors (and coding agents): [AGENTS.md](AGENTS.md) (rules), [docs/tools.md](docs/tools.md) (adding a tool), [docs/security.md](docs/security.md) (security boundaries), [docs/manual-tests.md](docs/manual-tests.md) (hardware test status).

## Roadmap

- [x] Phase 0 — MCP server, authentication, authorization, settings UI and audit logs (see [progress](docs/phase-0-progress.md) for items verified only by automated tests)
- [ ] Phase 1 — Audio (standard tools done; default-device change pending), display (done except changes on the primary display; writes not yet verified on hardware), media (implementation under verification), power (implemented; not verified on hardware), system monitoring and notifications
- [ ] Phase 2 — Apps and processes (implemented; not verified with real apps), networking (implemented; not verified on hardware) and Bluetooth (paired-device reads implemented, not verified on hardware; connect/disconnect not offered)
- [ ] Phase 3 — Testing, security review and Windows distribution

## Distribution

Self-contained Windows x64 ZIP and installer packages are planned for GitHub Releases (Phase 3). No builds are available yet. Unsigned binaries may be blocked by SmartScreen or Smart App Control.

## License

Not yet selected.
