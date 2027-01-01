<h1 align="center">🚀 Snet.Deploy</h1>

<p align="center">
  <img width="120" height="120" src="https://api.snet.cn/pic/nuget.png" alt="Snet Logo"/>
</p>

<p align="center"><b>Open source · Free · Deploy .NET services from Windows to Ubuntu</b></p>

<p align="center">
  <a href="https://github.com/shunnet/Deploy/releases/tag/v0.6.3"><img src="https://img.shields.io/badge/release-v0.6.3-238636" alt="Release v0.6.3"/></a>
  <img src="https://img.shields.io/badge/.NET-11.0-blue?logo=dotnet" alt=".NET 11"/>
  <img src="https://img.shields.io/badge/WPF-Windows%20x64%20%2F%20x86-success?logo=windows" alt="Windows x64 / x86"/>
  <img src="https://img.shields.io/badge/Ubuntu-x64%20%2F%20ARM64-orange?logo=ubuntu" alt="Ubuntu x64 / ARM64"/>
  <img src="https://img.shields.io/badge/license-MIT-green" alt="MIT"/>
  <img src="https://img.shields.io/github/stars/shunnet/Deploy?style=social" alt="GitHub stars"/>
</p>

<p align="center">
  <a href="https://www.bilibili.com/video/BV1392jzPEhb/"><b>🎬 Bilibili walkthrough · Why could a search for one host lead to eight updates?</b></a><br/>
  Test on one host, deploy in batches, diagnose a timeout and see what a rollback restores.<br/>
  <sub>Mandarin narration · Simplified Chinese subtitles</sub>
</p>

<p align="center">
  <a href="https://github.com/shunnet/Deploy/releases/latest"><b>📥 Latest release</b></a> ·
  <a href="https://snet.cn">🌐 Snet.cn</a> ·
  <a href="https://github.com/shunnet/Deploy">🐙 GitHub</a> ·
  <a href="RELEASING.md">📋 Release process</a> · <a href="LICENSE">⚖️ MIT</a>
</p>

<p align="center">📖 <a href="README.md">简体中文</a> | English</p>

## ✨ About Snet.Deploy

**Snet.Deploy** is a Windows desktop tool for teams that build .NET applications on Windows and run them as systemd services on Ubuntu. Start with a local project or a published ZIP. The default target is .NET 11.

### 💡 Why we built it

Imagine updating a monitoring service on ten Ubuntu hosts. Three also run a gateway. Each host has its own production settings. Halfway through the rollout, one service fails to start. Which hosts already have the update? Can you retry just the failed host without overwriting its settings?

Snet.Deploy separates **what to run** from **where to run it**. Define the monitoring service and gateway once, then assign both packages to the three hosts that need them. When only the monitoring service changes, update its shared package definition once. If one gateway needs a different port, [override the port on that server](images/wpf-server-override-en.png). Its other settings still follow the shared package.

> The play button on a server deploys **all packages assigned to it** in order. Check the selected project and the list of targets before starting a batch.

## 🚀 Common deployment problems and solutions

| What can go wrong | How Snet.Deploy helps |
| --- | --- |
| 📦 You copy the wrong build or repeat the same publish steps on every host. | Choose a trusted `.csproj` or ZIP. The tool builds local projects for the target architecture, transfers the package over SFTP and extracts it on Ubuntu. |
| 🔎 SSH works, but a missing runtime or conflicting service blocks deployment. | Connect and open [Preflight](images/wpf-preflight-en.png) to check every assigned package. Installing missing dependencies requires confirmation. |
| ⚙️ A copied service file points to the wrong directory or port. | Set the listening address, environment and restart policy per package. Preview the [systemd unit](images/wpf-unit-en.png) before deployment. The tool detects the remote dotnet path. |
| 🛡️ An update overwrites settings specific to a site. | The new release inherits files missing from the package. The server’s root `appsettings.Production.json` wins by default when both copies exist. |
| 🚦 A bad build reaches every host before anyone notices. | Set the [batch size](images/wpf-policy-en.png), stop later batches on failure and resume unfinished packages from the original plan after troubleshooting. Add an HTTP health check to verify the application responds. |
| ⏪ After an update, it is unclear which version is running or why startup failed. | Open [Versions](images/wpf-history-en.png) to see the current and previous releases. Inspect service logs and restore the previous release if available. Rollback switches the configuration and databases inside the release directory. External storage stays unchanged. |

## 🆕 What's new in v0.6.3

| Task | Where to start |
| --- | --- |
| 🖥️ Track deployments in the background | **×** hides the window in the [system tray](images/wpf-tray-en.png) by default. Right-click to check deployments and transfers, or choose which alerts to receive in [Tray settings](images/wpf-tray-settings-en.png). |
| ⌨️ Diagnose the active service | Press **Ctrl+K** in the [color terminal](images/wpf-terminal-color-en.png). [Quick commands](images/wpf-quick-commands-en.png) can fill in the current service name, directory and port. |
| 🌳 Organize servers by site or line | Open the [group tree](images/wpf-server-groups-en.png) beside server search. Right-click to manage projects and groups, press **F2** to rename them, or search by tag. |
| ⚡ Check or restart multiple services | Click the lightning bolt in **Batch actions** to open [Batch maintenance](images/wpf-maintenance-en.png). Select servers and tasks, review the service on each host before restarting, then check the [timestamped, color-coded results](images/wpf-maintenance-detail-en.png). |
| ⚙️ Customize a single server | In the server editor, click the gear beside an assigned package to [override its port, service name or directory](images/wpf-server-override-en.png). Other settings still follow the shared package. |
| 🗂️ Restore settings or locate a missing package | Use [Export](images/wpf-export-menu-en.png) to back up this PC or share a manifest. Missing projects and ZIPs keep their assignments. Click the [red warning icon](images/wpf-package-source-missing-en.png) to locate a file. |
| 🚦 Limit backup storage | Enable cleanup in [Rollout settings](images/wpf-policy-en.png) and choose how many backups to keep. Cleanup runs only after successful deployment and verification, preserving the releases needed for rollback. |

## 🖥️ Workspace

![Windows WPF light theme with simulated data](images/wpf-en.png)

[🌙 Chinese dark theme](images/wpf.png) · [🔎 Multi-package preflight](images/wpf-preflight-mixed-en.png) · [🌐 Open in browser](images/wpf-package-visit-en.png) · [⚙️ Startup settings](images/wpf-editor-en.png) · [💽 Disks](images/wpf-files-en.png) · [⏯️ Resume transfers](images/wpf-files-paused-en.png) · [🔌 Network settings](images/wpf-network-en.png)

> Screenshots show v0.6.3 in offline preview with simulated servers, disks and resource readings. [View the changelog](CHANGELOG.md)

## 📦 Installation and requirements

### 📥 Choose a Windows package

[📥 v0.6.3 release notes](https://github.com/shunnet/Deploy/releases/tag/v0.6.3) · [🔎 SHA256SUMS](https://github.com/shunnet/Deploy/releases/download/v0.6.3/SHA256SUMS) · [🗂️ All releases](https://github.com/shunnet/Deploy/releases)

Choose the architecture of the Windows PC running Snet.Deploy. The app detects the Ubuntu architecture separately. On 64-bit Windows, choose **x64 self-contained** if you are unsure which runtime is installed.

| v0.6.3 package | Runtime requirements | Windows x64 | Windows x86 |
| --- | --- | --- | --- |
| 📦 Self-contained | Includes the desktop runtime | [Download x64](https://github.com/shunnet/Deploy/releases/download/v0.6.3/Snet.Deploy-v0.6.3-win-x64-self-contained.zip) | [Download x86](https://github.com/shunnet/Deploy/releases/download/v0.6.3/Snet.Deploy-v0.6.3-win-x86-self-contained.zip) |
| 🧩 Framework-dependent | Requires the matching .NET 11 Desktop Runtime | [Download x64](https://github.com/shunnet/Deploy/releases/download/v0.6.3/Snet.Deploy-v0.6.3-win-x64.zip) | [Download x86](https://github.com/shunnet/Deploy/releases/download/v0.6.3/Snet.Deploy-v0.6.3-win-x86.zip) |

Check the ZIP against `SHA256SUMS` from the same release. Extract the entire ZIP and run `Snet.Deploy.exe`. Publishing a local project still requires a compatible .NET SDK.

> 💡 **Upgrading** — Wait for deployments and transfers to finish. Right-click the tray icon and choose **Exit**, or close the old app if it has no tray icon. Back up the original `config` folder and copy it next to the new `Snet.Deploy.exe` before launching under the same Windows account.

On Windows, use the globe and palette in the WpfMUI title bar to switch languages and themes. Editors and import checks use workspace windows. Confirmation prompts use Snet MessageBox. Press Escape to cancel. File pickers use the operating system UI.

[👋 First launch](images/wpf-empty-en.png) · [🖥️ Server editor](images/wpf-server-en.png) · [📦 Publish settings](images/wpf-address-en.png) · [🚦 Batch rollout](images/wpf-policy-en.png) · [🔍 Import checks](images/wpf-import-en.png) · [💬 Confirmation](images/wpf-confirm-en.png)

Both preferences persist in normal mode. Remote output and system exceptions retain their original language. Run `.\Snet.Deploy.exe --preview` from the extracted folder to use simulated targets without loading your server list or connecting over SSH. Type `demo` in Terminal to see color output. You can also run the preview from source.

```bash
dotnet run --project Snet.Deploy -- --preview
```

## 🛠️ First deployment

Use **+** next to server search to open the server editor directly. Select existing packages or use **+** inside the editor to create a package. Saving a new package selects it and keeps your SSH draft. Cancelling the server editor leaves saved packages in the catalog.

1. 📦 Use **+** in Packages and pick a trusted `.csproj` or a ZIP. Local builds execute `dotnet publish` for the selected framework and linux-x64 or linux-arm64. A ZIP must contain the entry DLL and matching `.runtimeconfig.json` at its root.
2. ⚙️ In **Publish**, set the package name, listen IP, port, dedicated directory (e.g. `/opt/snet/monitor`) and service name without the suffix. Under **Runtime settings**, enter an optional [health URL](images/wpf-health-en.png) such as `http://127.0.0.1:7000/health`. Leave it blank to check systemd only. Set startup and restart policies in **Service & env**.
3. 🖥️ Select **+** next to server search and assign one or more packages. Set a project, server name, SSH endpoint and non-root account. Choose a password or private key. Windows DPAPI protects saved passwords and passphrases for the current account. Only the private key path is stored. Clearing and saving removes current credentials. The previous backup may retain encrypted data.
4. 🔐 Test SSH using the cable icon. You can edit the host, port, account or private key without clearing passwords first. On first use or after a host or port change, check the account, address and SHA256 fingerprint before confirming sign-in with the credentials in the form. If a known endpoint's fingerprint changes, verify it with the administrator before resetting trust from the menu.
5. 🔎 Opening **Preflight** or switching servers on that tab automatically checks all assigned packages. Each package shows its source, runtime and server checks or error details. Use the copy button in the header to copy the full report. Select the row's play icon to deploy. Start with a test host.
6. 🚀 Review the selected project and target list before bulk deployment. Search only helps locate rows. The default batch size is two and a failed batch stops later batches. You can stop work and later select the original plan to resume unfinished packages.

### 📌 Selection, assignments and the active service

| Indicator | Meaning |
| --- | --- |
| Vertical bar | The selected row in each list. Clicking a row action selects that row first. |
| 🟢 Green check | The package is assigned to the selected server. The server’s play button deploys all assigned packages in order. |
| **Active** | The service used for file comparison, diagnostics, service controls, logs, recovery checks and rollback. Click an assigned package name to change the active service without reordering deployments. |

Click **…** at the end of a package row to open its [actions menu](images/wpf-package-menu-en.png). You can edit or delete the package. Only packages assigned to the selected server show **Open in browser**. In the [two-package example](images/wpf-package-row-visit-en.png), opening Gateway’s menu selects its row while Monitor remains active.

Before saving a server, test the connection from the **Server and SSH** header. Clear the package search and use the arrows to reorder checked packages. The tool checks and builds all packages for a host before deploying them one at a time. A failure stops the remaining packages on that host and leaves successful services in place.

Shared edits apply on the next deployment. Unlink a package before deleting it. Legacy server configurations migrate to individual packages with a backup on the first write.

Connection tests and diagnostics preserve failed deployments for retry. Deploying takes priority over preflight and live viewers. If another operation cannot be interrupted, the batch does not start. The log identifies the busy host.

### 🔍 Compare files and choose an upload mode

1. Connect to the server, click an assigned package name and check the **Active** marker. Open **Preflight** and click the file comparison button next to Copy in the **Preflight results** header. Automatic preflight covers every assigned package. **File comparison covers only the active package.** Windows asks before building a project and reads an existing ZIP directly. The comparison reads the server's `current` directory without deploying or restarting the service.
2. Review unchanged, added, changed and preserved files, the estimated upload size and potential savings. The comparison uses case-sensitive relative paths and checks SHA-256 for files of equal size at the same path. It preserves the live `appsettings.Production.json` when configured and keeps files absent from the package. It flags potential old dependencies for review. Use **Hide unchanged files** to focus on changes and preserved data. The tool compares files again before an incremental upload, so the preview is an estimate.
3. Open **Rollout settings** and click the two arrows in the **Batch rollout** header to cycle through modes. Save the setting for new deployment plans.

| Upload mode | When to use it and what happens |
| --- | --- |
| **Automatic** (default) | Uses an incremental upload when the estimate shows savings and the resulting archive is smaller. Initial deployments, no savings or incompatible legacy directory markers can lead to a full ZIP upload. |
| **Full upload** | Uploads the complete ZIP without comparing files. Useful when the server's old inventory cannot be read. Service and directory ownership checks still apply. |
| **Incremental upload** | Sends new and changed files with a reconstruction manifest. Ubuntu verifies reused files and rebuilds a complete ZIP. If verification or reconstruction fails, deployment stops before switching services. Compare again or choose Full. |

Comparison manifests are limited to 100,000 entries and 32 MiB. Incremental uploads save network traffic. Allow space in `/tmp` for both the incremental archive and the reconstructed ZIP. All three modes use the same rules for preserving live files, switching services, verification and rollback.

### 📋 Check and resume an interrupted deployment

1. **Check Ubuntu first.** After a power loss, forced exit or SSH interruption, reconnect to the original server. Connecting checks for interrupted operations automatically. You can also select the affected package and click the recovery icon in the **Versions** header to review `current`, `previous`, service status and backups. Inspection alone leaves the server unchanged.
2. **Review and explicitly confirm any pending recovery.** Recovery attempts to restore the release links, service configuration and running state from before the interruption. The service may restart. If the service is busy, check again later. Keep the files intact and review the server manually if records are missing or the release or backup differs. Older deployments without recovery records cannot be restored this way. Use rollback to switch to the previous release deliberately.
3. **Resume the original plan.** In the original project scope, open the task center using the clipboard and clock icon in **Batch actions**, or click **Retry failures** beside it to see only unfinished plans. Choose a plan, review the servers, packages and stages, then confirm. Single-server and batch plans resume only unfinished packages, using the original order and upload mode. If SSH dropped before confirmation, the tool checks the server's deployment receipt first. It skips confirmed successes and packages assigned later.

- If a newer plan covers an unfinished package on the same server, the older plan becomes read-only. Keep the original project or ZIP available. Resume checks the host key, effective settings, architecture, remote release records and any recorded SHA-256 digest of the package contents. If the contents changed, verify the source and start a new plan to avoid mixing builds.
- The task center reads the latest 100 plans from `config/deployments`. Windows DPAPI protects progress and digests for the current user. These records exclude package ZIPs, SSH passwords and private keys. Startup and reconnection never resume deployments automatically. If a newer record is unreadable, earlier plans are read-only. The server also stops the deployment before switching if another deployment or rollback finished during the transfer.

### ⚙️ Customize a package for one server

Gateway can listen on the default port `7010` on one host and `9999` on another. In **Add server** or **Edit server**, select Gateway and click the [gear on its row](images/wpf-server-custom-en.png). Check only [Listen port](images/wpf-server-override-en.png) and enter `9999`. Apply the change with the checkmark, then save the server. Changes reach Ubuntu **on the next deployment**. Canceling the server editor discards the draft.

- Unchecked fields follow the shared package. Customize the listen IP, port, folder, service name, arguments, health URL, environment variables, auto-start and restart on failure. Uncheck a field to inherit it again or use the top-right restore button to reset all fields. Unassigning a package and saving removes its overrides for this server.
- IP and port affect only the first listener. Set both if the package has no listener. An inherited health URL using the original first port follows a port change. Separate health ports and explicit health URLs stay unchanged.
- The environment field replaces the entire variable list. Check a field and leave it blank to clear inherited variables, arguments or the health URL. Exports include environment variables and arguments in plain text. Keep secrets out and use a build that supports overrides when editing or importing these files.
- **Changing the service name or folder leaves the old service and data in place.** Check the target folder, existing service and port usage before deploying.

### 🌐 Open a package in the browser

Select a server, click **…** at the end of a package row and hover over **Open in browser** to check the URL. Click it to open the app in your default browser. For server `192.0.2.7` and listener `http://0.0.0.0:8868`, the URL is `http://192.0.2.7:8868/`. If several listeners are configured, the first supplies the scheme and port.

You can open each assigned package independently without connecting to SSH or changing the active service. An invalid host or port disables the menu item. If the server is marked **Offline**, reconnect to enable it. Access still depends on the application's network binding and permissions.

### 🩺 Diagnose the active service

Verify SSH, select the active package, then open **…** on the **server row** and choose **Diagnose current service**. The maintenance window runs a read-only check using this server's effective package settings. It reports SSH, systemd, the listening port, .NET runtime, free space on the deployment volume, directory permissions and optional NVIDIA GPU status. Diagnostics do not install dependencies or restart services. Stop the check, copy details or export a redacted Excel summary or ZIP with details. Review server names and addresses before sharing.

- **Ubuntu** uses the configured loopback health URL first. When blank, diagnostics try the loopback root only if the first listener uses `0.0.0.0`, `127.0.0.1` or `localhost`. This leaves deployment health settings unchanged.
- **Windows** checks that the service's main process owns the first listening port, then requests the same root URL as **Open in browser** from this PC. The request uses no browser cookies or system proxy and follows no redirects. A missing listener or unverified port owner skips the request.
- Each HTTP check expects 2xx. If Ubuntu receives 200 at `/health` and Windows receives 403 at `/`, the client received an explicit denial. Check the different paths, source address, Host header and sign-in requirements. If there is no response, check the binding, network, firewall and TLS.

### 🐧 Ubuntu requirements

- SSH, SFTP, Bash, Python 3, systemd, flock, standard Linux utilities and a matching .NET runtime. Web applications need the ASP.NET Core runtime. HTTP checks use the Python standard library. Connection tests, preflight and deployment detect architecture and dotnet. Automatic preflight reports missing dependencies. Connection tests and deployment request confirmation before installing them. Python, flock and curl use APT. Missing .NET triggers the official script from https://dot.net/v1/dotnet-install.sh with the package channel, by default `sudo ./dotnet-install.sh --version latest --install-dir /usr/share/dotnet --channel 11.0`. Import checks never install packages.
- Follow `[ Install ]` entries in the [activity log](images/wpf-runtime-install-en.png) for each server’s dependency installation, SDK download, extraction and verification. While the installer is quiet, the log repeats the current step and total elapsed time every 10 seconds until the command exits.
- Optional user services run under systemctl --user with a writable directory under the deploy account. Startup depends on the user session and linger settings. The tool does not change linger.
- System services require permission to install units and manage services. The sudo password is sent via SSH standard input. If blank, the client uses the SSH login password, never a private key passphrase. Passwordless authorization remains supported. Preflight checks restart permission. Other operations remain subject to server policy. No sudoers changes are made.
- Deployment requires gzip and Linux atomic directory exchange. Keep `backups` and `releases` on the same filesystem. The tool uploads to `/tmp`, reconstructs the complete ZIP for incremental uploads, extracts and validates it before stopping the service, waits for shutdown, copies local files, switches directories atomically and checks the service. Downtime depends on disk speed and the amount of data to copy.
- Only the pre-deployment `current` directory contributes local files. Package entries win at matching case-sensitive relative paths, with the production setting exception below. Missing regular files, hidden files and empty directories carry over, including old DLLs. Root `.snet-version` and `.snet-files.json` are regenerated. Other historical directories are never merged automatically. File and directory type conflicts, symlinks, mounts, special files and unmanaged target directories stop deployment.
- Clones use copy-on-write when available, with independent file copies as a fallback. Allow enough space for the new package and retained data. The service uses `current`, and `previous` points to the last distinct version. Superseded trees with local changes or missing inventories remain under `backups/<deployment ID>` or in their original GUID directories. Review backup disk usage regularly. Keep large or critical datasets in separate storage with independent backups.
- **Automatic backup cleanup** is off by default in Rollout settings. Enable it to keep the latest **3** backups per service or choose **1–100**. Settings persist across restarts and apply to subsequent single deployments, batches and retries. Reducing the limit takes effect only after the next successful deployment and verification of that service.
- The tool records new backups in `backups/.snet-backups.json` even while cleanup is off. It uses registration order to determine which backups to keep. Failed deployments, automatic recovery and manual rollback never prune backups. A failed build retained after successful recovery counts toward the limit on the next successful deployment. The limit excludes `current`, `previous`, the systemd rollback snapshot and unregistered legacy folders. If ownership cannot be verified, cleanup skips those folders, so the total on disk can be higher.
- Service management checks unit ownership, account, directory and systemd scope. Migrate existing units before switching scope. HTTP health checks require a direct 2xx response from the service main process on a loopback endpoint. Proxies, redirects and unrelated listeners fail the check.
- Without an HTTP check, deployment confirms only that the systemd process remains stable. A successful loopback check does not verify LAN access. If localhost returns 200 but a LAN request returns 403, review the application's client address, host and authorization policies.
- Failed copies, switches, startup or health checks trigger automatic recovery of the original directory, links, service configuration and running state. Verify the remote state and backups after power loss, forced termination or incomplete recovery. **Versions** shows the current and previous releases. A manual rollback switches the entire release directory, **including any local configuration and databases inside it**. Back them up first. External storage stays unchanged. **Restore program and unit** also restores the matching unit, health URL and startup setting.

## 🔧 Startup and versions

The editor detects the entry DLL and .NET version from the project or ZIP. Use manual settings for ambiguous sources. Paste NAME=value or Environment="NAME=value" lines in the environment field. [Advanced systemd editor](images/wpf-unit-en.png) supports whole-unit copy and paste for supported directives. User, deployment paths, dotnet and target follow server settings.

Restart on failure is enabled by default. Also restart on success selects always. Turn both off to disable restarts. **Prefer live production config** keeps the server’s root `appsettings.Production.json` when the ZIP also contains it. Disable this option to use the package copy on conflicts. Files missing from the ZIP always carry over.

The editor builds ExecStart from the detected dotnet executable, entry DLL and arguments. Shell syntax and quoting are unsupported. New packages have editable NO_PROXY and ASPNETCORE_URLS defaults. Use + to fill missing examples on existing servers. Separate multiple URLs with semicolons. Set ASPNETCORE_URLS to e.g. `http://127.0.0.1:7000` or leave blank for application defaults. The configured URL does not guarantee that the application listens there. Health checks use a separate loopback URL. Arguments and NAME=value environment lines are saved, exported and written to the unit. Never include secrets. Restart defaults to on-failure with a five-second delay.

The version field overrides the application version in the entry `.deps.json`. Repeated deployments of `1.0.0` use `releases/1.0.0` and preserve the previous distinct version. Unidentified packages still get a unique GUID. Legacy GUID directories upgrade directly to a named directory on the next deployment with a known version.

## 📊 Monitoring and configuration

The list renders 20 targets per page. Status changes update individual rows, log messages are batched and large transfers report progress and average speed.

**Connection loss and recovery** — Each server verified in this session has its own SSH heartbeat. Monitoring continues when you change servers, switch pages or pause resource charts. When Windows reports a confirmed local link failure, the app marks the servers using that adapter offline. Heartbeats run about once a second. A delayed echo on the persistent channel triggers a warning after 3 seconds. The app waits up to 10 seconds for the same reply before retrying the heartbeat once, with a separate 8-second handshake budget. Individual pages report read failures while the heartbeat and local link monitor determine whether the server is offline.

Package upload progress reflects bytes acknowledged by the server. If the heartbeat retry fails while that same server is still acknowledging SFTP writes, the app logs a warning and continues the upload. It checks SSH again when deployment ends or five seconds pass without a new acknowledgement. Authentication and host key failures still stop the operation.

The list and active tab reflect the outage, stale readings disappear and the terminal closes. Use the plug button to reconnect, then resume paused file transfers manually from their checkpoints. The app never replays deployments, installations or terminal commands automatically. Check the remote state before retrying an interrupted operation.

[Server details](images/wpf-snapshot-en.png), Resources, Preflight, [Versions](images/wpf-history-en.png), Terminal, Disks and Settings require a verified SSH connection. Versions loads the current and previous releases automatically on connection, tab entry or a change of server or package. A successful test collects one in-memory hardware and resource snapshot. System and resource readings appear below SSH. Use Refresh to the left of Edit in the header to update them. The plug on Preflight continues with checks after authentication. When [disconnected](images/wpf-disconnected-en.png), use the plug button to test SSH. A saved fingerprint alone does not start monitoring. After a successful test, preflight or deployment in this session, the active view authenticates a dedicated SSH connection, samples approximately every two seconds and retains 90 points. Charts scale to the available sample history and panel size. CPU, RAM, root disk, GPU and VRAM are displayed. Charts are shown for each NVIDIA device. GPU data requires `nvidia-smi`. If a query times out, known GPUs remain visible with gaps until readings resume. Pause to keep the last frame on screen and resume when ready. Switching servers or tabs cancels the previous sampler.

Filter the activity log by server or pause updates while reading. Preflight, build, upload and service messages identify one app at a time, for example `Server [Monitor 01] - App [Monitor] - Uploading 60% · 4.0 MiB/s`. Uploads reach 100% after confirmation. Messages continue to arrive in the background. Resume shows up to 24,000 recent characters. Copy and export use the visible text. Review logs before sharing.

### 💾 Save and restore the workspace

The [Export menu](images/wpf-export-menu-en.png) in the upper right offers two formats.

| Option | Contents and purpose |
| --- | --- |
| 🔐 Full backup `.snetbackup` | Windows DPAPI encrypts the entire file for the current account. Includes saved server credentials, trusted fingerprints, package assignments and overrides, groups, rollout settings, quick commands, maintenance plans, theme, language and folder preferences. Includes key paths only. Keep private key files separate. |
| 📄 Server and package list `.json` | Share packages, servers, groups, tags and assignments across devices. Import runs checks and excludes local credentials and trusted host records. |

On the original PC, sign in with the same Windows account. Click **Import**, choose a trusted `.snetbackup`, review its contents and confirm. The app saves replaced files in `config/before-restore-…` and leaves other files untouched. Reopen the app after it closes. Restoring a backup makes no remote connections and runs no commands. Logs, deployment plans, maintenance history, pending transfers, network receipts, package binaries and remote data are excluded.

The app remembers window size and maximization, project scope, server, active service per server, manually selected tab, log filter, server view and collapsed groups. Workspace preferences and rollout settings are stored in `config/workbench.json`. The command panel remembers pinning, width, filters and collapsed groups. Each server has its own disk sidebar preference. SSH still requires verification. Searches, unsent terminal input and elevated operation switches are temporary.

The JSON option exports packages, assignments and all projects without passwords, private key paths or trusted fingerprints. Protect the remaining addresses, usernames and paths. The app asks for confirmation before exporting environment variables and startup arguments as plain text. Keep secrets out of those fields. Confirm the source before import. Checks include conflicts, local paths and SSH reachability. Known endpoints with matching accounts can reuse local credentials for remote checks. New endpoints only return a fingerprint. Each server and unassigned package is reviewed separately. Conflicts and malformed rows show a reason while other valid rows remain available. Offline targets can be selected manually. Review paths, edit and save imported targets, then verify SSH trust before deploying.

**Missing project or ZIP after moving to another PC**

- When only the local file is missing, the import review shows the original path and selects the entry by default. Select offline or unverified servers manually. Confirmation keeps all packages, their order and settings for the selected servers. Missing package definitions or invalid references block the affected server.
- The app checks sources in the background at startup and after import, then checks for changes about every five seconds. Restore the file at its original path or hover over the **red warning icon** for details and click it to locate a replacement. Only the shared path changes after validation. Cancelling or choosing an invalid file leaves the original configuration intact.
- Single deployments, batches and retries check every local source for a server before installing dependencies or uploading. An invalid source blocks that server's deployment. Previously deployed services remain available for management.

Use a writable application folder. The `config` directory beside the executable contains `servers.json` (servers, packages and links), `servers.json.bak` (previous save), theme and language settings. When upgrading to another folder, copy your current `config` before launching. If both files are absent, the app validates and copies the legacy user configuration without deleting it. Credentials remain bound to the Windows account. Keep this directory private. If another window saves first, reopen the workspace before retrying to avoid overwriting newer data.

> ⚠️ When running from source, back up the output folder’s `config` before cleanup. Use `dotnet clean Snet.Deploy.slnx` and avoid recursively removing `bin` or `obj`.

Row menus provide service control, startup policy, status and journal views. Stop all live status and journal viewers from the log header or use a row’s stop icon for that viewer. This leaves the service running.

## 🌐 Network adapters and static IPs

Select a server and open [Settings](images/wpf-network-en.png). If disconnected, use the plug icon to verify SSH. The app loads the adapter list and selects the interface carrying the SSH connection. Reopen the tab, switch servers or click Refresh to reload it.

- The adapter list shows type, link state and available link speed. The details pane shows the MAC address, IPv4 mode, gateway, DNS and both active and saved IP addresses. The number after the slash is the network prefix length.
- Click **+** beside **IP addresses**, enter a static IPv4 address and prefix, then click **✓** to review. Multiple addresses can share an adapter. Use the pencil to edit and the bin to remove an address. The SSH address is protected. IPv6 addresses, cloud-managed addresses and virtual or unrecognized interfaces are read-only.
- Reading live data requires Python 3 and iproute2. Persistent changes require sudo, Netplan, `python3-yaml` and a systemd timer. Adding or replacing an address also requires an active link and `iputils-arping` for conflict detection. If the app cannot safely determine which configuration to edit, it shows the reason and keeps the live data visible.
- **Network changes may interrupt SSH.** Verify the server and adapter and keep console access available. The app backs up Netplan files under `/var/lib/snet-deploy-network/`, tests the change, then verifies the address and configuration over a new SSH connection. Failed verification or no confirmation within 120 seconds triggers a recovery attempt. Temporary addresses created outside Netplan may need separate recovery.
- The local `config/network/` folder stores the last verification record and stays out of server exports. After the next reboot, reconnect and open Settings to compare addresses. The tool does not reboot the server.

## 🖥️ System tray

By default, the **×** button hides the window in the Windows notification area. Deployments, transfers and active SSH sessions keep running. Click the tray icon to restore the window. To quit, right-click and choose **Exit**. If tasks are running, the app asks for confirmation and waits for cancellation and checkpoint writes.

| Right-click menu | What you can do |
| --- | --- |
| Servers and packages | Browse projects and groups, open resources, the terminal or disks, view service status and logs, visit a web app or edit settings. Review the target before confirming a deployment or service change. |
| Deployments and file transfers | Check the host, package or file, current stage and progress. Speed and time remaining appear when available. Pause, resume or stop eligible transfers. |
| Batch maintenance and activity log | Return to the main window to review the scope, run tasks or read the log. |
| Notifications and tray settings | Toggle all notifications or individual events. Configure close and minimize behavior, hidden startup, single-instance mode, status badges and launch at Windows sign-in. |

The badge prioritizes alerts (red), deployments (blue), transfers (yellow), connected servers (green) and idle (gray). Hover for totals across projects. Hidden startup, minimize to tray and launch at sign-in are off by default. Workspace backups include tray preferences. Importing a backup never registers a Windows startup entry. Launching the same copy again normally restores the existing window.

## ⌨️ SSH terminal

The [terminal](images/wpf-terminal-en.png) opens a separate shell on the verified server.

The terminal renders [colors and styles](images/wpf-terminal-color-en.png) from ANSI SGR sequences sent by the remote shell. It supports 16 colors, 256 colors, RGB foregrounds and backgrounds, bold, underline and reverse video. Try `ls --color=always`. Copying produces plain text. Unstyled output follows the theme. Excessive style changes fall back to plain text to bound memory use.

| Action | How it works |
| --- | --- |
| Send | Enter one line, such as `pwd`, and press Enter or click Send. The limit is 4,096 characters. |
| Authenticate with sudo | Check that the server and command match a request you initiated. Use the masked [sudo password field](images/wpf-terminal-sudo-en.png) and press Enter once. Wait for a new prompt before retrying. |
| Recall a command | Use ↑ and ↓ to browse this session's history. Press Enter to run the command. |
| Switch packages | On the same server, the shell keeps its working directory, running command and draft. Switching packages never runs `cd`. |
| Interrupt | Click Stop or press Ctrl+C. When text is selected, Ctrl+C copies it. |
| Review output | Scroll, copy or clear the display. The buffer retains about 32,768 characters. |
| Reconnect | Open a new shell. Reconnecting, switching servers or leaving the tab clears local history without replaying commands. |

The terminal recognizes common English and Chinese `[sudo]` and `[sudo: authenticate]` prompts. These prompts come from the remote host. Never enter a password in the ordinary command field. Saved credentials are never auto-filled and password replies stay out of local command history. Other interactive authentication prompts and full-screen applications are unsupported.

### ⚡ Quick commands

In **Terminal**, press **Ctrl+K** or click the lightning bolt next to Reconnect to open [Quick commands](images/wpf-quick-commands-en.png). Resize or pin the panel, search the library, mark favorites and view recent commands. Click once to fill the input. Double-click runs only unchanged, built-in read-only queries directly. Service changes require a review. Quick commands preserve typed input, pending installers and password prompts.

Click **+** to open the [Quick command editor](images/wpf-quick-editor-en.png), enter a one-line template and check the expanded command in **Current server preview**. Right-click to copy, edit, regroup or delete a command. Drag to reorder. Editing a built-in creates a copy. The panel menu restores built-ins and imports or exports JSON separately. [Review templates](images/wpf-quick-import-en.png) before importing. Imported commands require confirmation and start with batch execution disabled. The library in `config/commands.json` is plain text. Keep passwords, tokens and private keys out of templates.

For example, `systemctl --no-pager status -- {{ServiceUnit}}` uses the effective unit for the selected server and package. Leave variables outside quotes. The app quotes each value and blocks missing values. Available variables include `{{ServerName}}`, `{{ServerIP}}`, `{{SSHPort}}`, `{{User}}`, `{{Project}}`, `{{PackageName}}`, `{{ServiceName}}`, `{{ServiceUnit}}`, `{{DeployPath}}`, `{{CurrentPath}}`, `{{Entry}}`, `{{ListenIP}}`, `{{ListenPort}}`, `{{Version}}` and `{{DotnetPath}}`. The app reads `{{Version}}` from the current release on the server.

## 🌳 Server groups and batch maintenance

1. Use the icon beside the server search box to switch between the [list and group tree](images/wpf-server-groups-en.png). In the server editor, select an existing project and group path or type new values. Group paths can be nested, such as `Line/Capture`. Separate tags with commas. Filter by `#GPU`, `#primary` or keywords. Hardware tags use available readings. Groups and manual tags travel with the server manifest. View preferences stay in `config/server-view.json`.

   Right-click a project or group, or hover over its heading and click **…**. With the heading focused, press **F2** to [rename it in place](images/wpf-tree-rename-en.png), **Enter** to save, or **Esc** to cancel. Renaming preserves subgroups, servers and package assignments.

   - The [project menu](images/wpf-tree-project-menu-en.png) lets you create groups, add servers, copy the project name and open batch maintenance. After you confirm deletion, servers and groups move to a separate **Unassigned** project. A numeric suffix prevents name collisions.
   - The [group menu](images/wpf-tree-group-menu-en.png) lets you add subgroups and servers or move an entire group by entering its full path within the project. You can also drag individual servers within a project. Deleting a group and its descendants moves their servers to the parent.
   - Choose **Name group** in the [Ungrouped menu](images/wpf-tree-ungrouped-menu-en.png) to put **all ungrouped servers in this project** into a new group. Other projects stay unchanged.
   - Batch maintenance from a tree heading lists all servers under it, including subgroups and servers hidden by search. None are selected by default. Adding a server from the tree fills in its project and group.
2. Click the lightning bolt beside the task center in **Batch actions** to open [Batch maintenance](images/wpf-maintenance-en.png). No servers start checked. Select projects, groups or individual servers. Search preserves existing selections. Combine system, .NET, GPU, disk, resource, version, service status, diagnostic and log checks. Version checks can cover all assigned packages and compare release numbers and entry DLL SHA256 digests. Other files may still differ.
3. Run service changes and batch commands separately. Choose the package for service tasks and [review the targets and expanded actions](images/wpf-maintenance-confirm-en.png) with each server’s overrides. Offline, busy, unverified or unassigned targets are skipped. Defaults are one server per batch, a 10-second delay between changes and a 60-second timeout per task. Start and restart verify the process and any configured loopback health endpoint. Canceling cannot undo dispatched actions. Check unknown outcomes manually. Retry excludes them.
4. **Results** shows the current batch log in completion order. Green marks success, red marks failure, and amber marks skipped, canceled or unknown outcomes. Select a row to see [completion time, duration and redacted output](images/wpf-maintenance-detail-en.png). New results leave this view in place. Click the console icon in the Results header to return to the batch log.
5. Save named plans and collect up to seven days of logs. Each journal query returns at most 500 recent entries, subject to output limits and account permissions. Export an Excel summary or a ZIP with per-server details. Review logs before sharing even after known credentials and common sensitive fields are filtered. Plans and preferences use `config/maintenance.json`. Click the history icon in Results to view the [last 100 summaries](images/wpf-maintenance-history-en.png). The history file `config/maintenance/history.json` omits command bodies and remote output.

## 💽 Disks, partitions and file transfers

If SSH connects but disk queries or large directory listings time out, check that the entire network path supports jumbo frames. When Windows reports a path MTU above 1500, the app uses a single-use loopback connection to limit send and receive sizes for that SSH or SFTP session. Host key checks stay in place and network adapter settings stay unchanged. Downloads over high-latency links may be slower.

Disk inventory reconnects once after a transient communication failure. [Stale results](images/wpf-disk-stale-en.png) remain visible for reference, with navigation and mounting disabled until a successful refresh. Monitoring and directory reads also retry once on timeout. The app never automatically replays deployments, installations, mounts or terminal input after a timeout.

Open [Disks](images/wpf-files-en.png) between Terminal and Settings. Use the plug button to connect if prompted. The first visit opens the active package's existing Ubuntu folder or the login user's home directory. Returning to the tab refreshes the last folder browsed on that server.

### Browse disks and mount points

![Disk tree, files and device details](images/wpf-disk-detail-en.png)

- Select a mount point to browse its files. Right-click a disk or partition to inspect it. The ⓘ button toggles the details panel. The sidebar also provides the directory tree, favorites and history.
- The inventory loads when the tab opens and refreshes every minute while visible. Device I/O rates update every two seconds while details are open. Leaving the tab stops sampling. Use Refresh for a new snapshot. Folder navigation remains available if inventory fails.
- The app uses `lsblk`. Temperature, RPM, power-on hours and SMART health depend on hardware, `smartctl` and read permissions. Unavailable readings show a dash or Unknown. Inventory does not install software or request sudo. Warnings cover HDD temperature at 55 °C, other devices at 70 °C, failed SMART checks and less than 10% available space.
- [Temporary mounting](images/wpf-disk-unmounted-en.png) supports existing ext4 and XFS partitions on idle, verifiable data drives. Select the partition, optionally enable **Allow writes**, then use the mount icon. The default is read only. Confirm the host, UUID, access mode and path before sudo mounts the partition at `/mnt/snet-<UUID>`. This requires Python 3. It never formats the disk or changes permissions or fstab. The mount expires on reboot and disables device files, setuid and direct execution. Read-only mounts skip journal replay. Only use trusted, cleanly unmounted drives.
- Uploads check remaining bytes per destination file system, including nested mounts and verified partial transfers. Known read-only or insufficient space blocks the upload. If capacity is unavailable, uploads remain possible with a warning. Changing disks, browsing folders or inspecting details leaves active transfers bound to their original destinations.

### 📁 Upload files and folders

- **Click a package** to locate its existing folder. If it is missing, the current path and selection stay unchanged. Looking up an unlinked package does not bind it to the server.
- **Click a previously uploaded item** to open its last successful destination. Folder uploads open the remote top-level folder. Items without a successful upload or with a missing destination leave the browser unchanged. Re-adding the same local path restores this link. The last 500 mappings are isolated by server, port, account and host fingerprint. Local paths are stored only as SHA256 digests.

1. Use the file or folder buttons to select multiple items, or drag a mix of files and folders onto the queue. Uploads preserve the top-level folder, subfolders, hidden files and empty folders. Uploading `assets` to `/opt/snet/models` produces `/opt/snet/models/assets`.
2. Enter an existing absolute path or navigate with the tree, favorites and recent locations. Click a folder to target it, double-click to open it, or press Esc to clear the selection. Over the address bar, directory tree or file list, use mouse side button 1 to go back and button 2 to go forward. Each server keeps its own navigation history for the session. Ctrl+F filters the current folder and F5 refreshes it. The list hides names beginning with a dot.
3. Check the target in the footer and click the cloud upload icon. Enable the shield for optional SHA256 read-back verification. Existing folders are merged. For file conflicts choose Skip (default), Keep both or Overwrite. Apply to all lasts only for this batch.
4. Hover over the progress ring of an active or paused transfer to see the percentage. Pause from the row or footer and wait for the log to confirm that progress was saved. Reconnect to the same server and open Disks. Click the green play icon in a row to resume one item, or use the footer to resume the batch. The context menu also offers **Resume transfer**. Browsing elsewhere does not change the original destination.

### ⏯️ Recover interrupted transfers

This covers file and folder uploads and single-file downloads. Before writing data, the app saves an encrypted plan in `config/files/transfers`. The receiver writes a hidden `.snet-*.part` file in the destination folder. After restarting, use the same Windows account and config folder, server, port, SSH account and verified host fingerprint. Restored tasks wait for you to choose Resume.

- Resume checks the actual length of the partial file, compares SHA256 hashes of the prefix and transfers only the remaining bytes. A folder upload skips completed files after verifying their contents. SFTP-only hosts and servers without Python 3 require an SFTP read-back for verification.
- Resumed transfers always compare SHA256 hashes of both complete files before the final rename, even with the shield off. A mismatch stops the operation and preserves the files for inspection. Completed tasks are removed from the recovery journal.
- Pause preserves progress. Cancel may remove an unfinished partial file while keeping previously committed files and directories. Removing a paused task or clearing the queue discards its local record and leaves any partial files on the receiver for manual cleanup. Items added to the queue but never submitted are session-only. Server exports exclude transfer records.

Right-click a queued item to open its location, copy its path, move it to the top, upload immediately or remove it. Right-click a remote entry to download a single file, inspect properties, copy its path, bookmark a folder, create a subfolder, rename or delete. File operations use the login account by default and reject link traversal and protected locations. If SFTP denies folder creation in the active deployment directory or its parent, the app can ask for one-time sudo approval at root-managed deployment locations under `/opt`, `/srv` or `/var/www`. Only the requested new folder is created for the login account. Existing permissions stay unchanged. Assisted creation and deletion require Python 3 on Ubuntu. Deleting a non-empty folder requires a second confirmation. Favorites, recent paths and upload locations are stored in `config/files` by server, account and verified fingerprint and are excluded from server exports. Offline preview uses simulated folders and never transfers data.

### 🛠️ Install software on Ubuntu

[📦 Install menu](images/wpf-files-install-menu-en.png) · [⌨️ Review the command in Terminal](images/wpf-files-install-en.png) · [🛡️ Permission prompt](images/wpf-files-install-retry-en.png)

Right-click an installer in the Ubuntu folder or use the row menu and choose **Install…**. Review the source, path and privileges in Terminal. Hover over the installer panel to read the full command. Only Enter or Send runs it. Reconnecting never replays the command. Offline preview does not run installers.

If a trusted installer requires root, choose **Install with sudo…** or turn on **Admin (sudo)** in Terminal. For recognized permission errors, select Retry to prepare the sudo command. Review it before pressing Enter. Use the masked password field only for sudo requests you initiated.

| File | Action |
| --- | --- |
| `.run`, `.bundle`, installer `.bin` | Add owner execute permission and run in the file's folder. Optional sudo. |
| Installer `.sh`, `.bash` | Run with Bash, optionally with sudo. Scripts and `.bin` files require a name token such as install, installer, setup or linux. |
| `.deb`, `.snap` | Use sudo apt or sudo snap. Snap requires trusted assertions. |
| `.flatpak`, `.flatpakref` | Use the server's Flatpak installation in user mode. |
| `.AppImage` | Copy into `~/.local/bin` without launching it or replacing existing files. |

File names cannot establish trust or guarantee support for a headless server. The command checks file type, size and modification time. Refresh and reselect a changed file. Check the terminal output for the actual result.

### 📦 Extract on Ubuntu

Right-click an archive in the lower Ubuntu file list and select **Extract to new folder…**. Accept the suggested name or change it. For example, `backup.tar.gz` expands into a sibling folder named `backup`. The server extracts the contents and the file list refreshes automatically. The original archive and any existing items are preserved.

- Python 3 handles ZIP, TAR, TAR.GZ, TAR.BZ2, TAR.XZ, TAR.LZMA and their single-file compression formats, including the TGZ, TBZ, TBZ2 and TXZ extensions.
- RAR, RAR5, 7z, ZST, TAR.ZST and TZST require libarchive. If prompted, install `libarchive-tools` on Ubuntu and retry.
- The SSH account must have write access to the current folder. Encrypted or split archives, links and special files are unsupported. Each operation allows up to 100,000 entries and 200 times the archive size, with the limit clamped to 8–256 GiB and 64 MiB reserved for free disk space.

<a id="build"></a>

## 🧪 Build and verify

Run these commands from the repository root on Windows with the .NET 11 SDK installed. The final command produces a self-contained x64 folder. Use the [packaging script](tests/Package.ps1) for a versioned ZIP.

```bash
dotnet restore Snet.Deploy.slnx
dotnet build Snet.Deploy.slnx -c Release --no-restore -warnaserror
dotnet run --project tests -c Release --no-build
dotnet publish Snet.Deploy -c Release -r win-x64 --self-contained true -o releases/v0.6.3/win-x64
```

On Ubuntu, run `bash tests/monitor.sh` for resource sampling and `python3 -B tests/file_extract_test.py` for archive extraction. With PyYAML installed, `python3 -B tests/netplan_test.py` checks address changes and recovery using simulated interfaces. The isolated `bash tests/rollout.sh` test substitutes sudo, systemctl and dotnet. Validate real service management on an authorized staging server before production.

Built with WPF, WpfMUI, MaterialDesignInXAML, WPF-UI, Snet.Core and SSH.NET. Uses InjectionWpf, BindNotify and PropertyControl. [Directory.Build.props](Directory.Build.props) controls the product version.
