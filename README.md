# HexCasa

A **HexOS-inspired Command Deck Web UI** built in **Blazor (.NET 10)** that runs cleanly on top of your existing **CasaOS** setup — keeping CasaOS untouched underneath.

**Website & Live Interactive Demo:** [https://hexcasa.com](https://hexcasa.com)  
**Community:** 

- [r/HexCasa](https://www.reddit.com/r/HexCasa/)
- [![Buy Me a Coffee](https://img.shields.io/badge/Buy%20Me%20a%20Coffee-Support-FFDD00?style=flat&logo=buy-me-a-coffee&logoColor=black)](https://buymeacoffee.com/mattkaydev)

> **⚠️ Security Warning: Do Not Expose Publicly**
>
> Security vulnerabilities affecting **v0.15.1.2** (and earlier) are currently being patched. Until a fixed release is available, **do not expose HexCasa directly to the public Internet**—keep it restricted to your local network or behind a VPN.
>
> Once the patch is released(its currently in PR and being tested),
> please update immediately and review your HexCasa user list for any unknown accounts.

![HexCasa Walkthrough Demo](docs/screenshots/hexcasa-demo.gif)

---

## Screenshots

### Command Deck (Dashboard)
![HexCasa Command Deck](docs/screenshots/dashboard.png)

### Apps, App Center & Live Update Checks
![HexCasa Apps](docs/screenshots/apps.png)

### Real-Time Per-App Resource Usage (CPU, RAM & Storage)
![HexCasa App Usage](docs/screenshots/usage.png)

### Full File Manager & SMB Network Shares
![HexCasa File Manager](docs/screenshots/file-manager.png)

### Storage, Persistent `/mnt/` Mounts & Persistent HDD Power / SMART
![HexCasa Storage](docs/screenshots/storage.png)

### Host Terminal (SSH) & iPhone / Mobile Deck
| Host Terminal (SSH) | iPhone / Mobile Deck |
| :---: | :---: |
| ![HexCasa Terminal](docs/screenshots/terminal.png) | <img src="docs/screenshots/mobile.png" alt="HexCasa Mobile" width="280" /> |

---

## Features

- **HexOS Command Deck & Installable PWA:** Obsidian & purple dark theme (with Light Mode toggle), custom HexCasa logo, live CPU / Memory / Storage / Network circular gauges (clickable into Usage), customizable widget visibility & ordering, Hide TBD Features toggle, mobile-first iPhone Safari UX (no auto-zoom), and **full PWA ("Add to Home Screen")** support for a standalone full-screen app on iOS, Android, and desktop.
- **Real-Time Per-App Usage:** Live per-container **CPU %**, **RAM (MB/GB & % of host)**, and **Storage / AppData** breakdown via CasaOS's native container usage API with configurable refresh rates (`2s`–`30s` or paused).
- **Full File Manager & SMB Shares:** Browse `/DATA`, `/mnt`, and host directories with clickable breadcrumbs, search, sort, and List/Grid views; **drag-and-drop** multi-file uploads, **stream downloads, photo & video/audio playback**, **edit text/YAML/config files inline**, **zip & extract** archives, create files/folders, rename, copy/cut/paste across folders, bulk delete, and manage **CasaOS Samba (SMB) shares** in one place.
- **Apps & App Center:** Start, stop, restart, remove, and inspect live container logs; edit any app with **Visual Settings** (including **App Icon URL** with live preview, **Export Compose YAML**, and **Check port conflicts** toggle) or raw **Docker Compose YAML**; pin **Custom Web Links**; open a 1-click **Container Shell (`docker exec`)**; install 1-click or customized apps from CasaOS App Stores; track live **App Deployment Progress**; and run **running-only update checks** with 1-click **Update / Update All**.
- **Storage Pools (MergerFS & ZFS), Zero-Wipe Import & HDD Control:** Create non-destructive **MergerFS** pools or **ZFS** (Mirror / RAIDZ / Stripe) pools with scrub & export; **zero-wipe import** existing disks (`ext4`/`xfs`/`ntfs`/`btrfs`) and foreign ZFS pools from other machines; format single blank drives (`ext4`/`xfs`); mount SMB/CIFS & NFS into `/mnt/` with **persistent `/etc/fstab`**; and use the in-memory **SSH Drive Bridge** for **persistent `/etc/hdparm.conf` spindown & APM** and **non-waking SMART health**.
- **Smart Alerts, Webhooks & Diagnostic Logging:** Real-time notifications to **Discord**, **Pushover**, **ntfy**, or **Custom JSON Webhooks** for high CPU/RAM, low disk space, high drive temperatures, and unexpectedly stopped apps (with cooldowns, Quiet Hours, and delivery history), plus built-in **Diagnostic Logging** with configurable detail levels (`Default` / `Verbose` / `Errors Only`), customizable retention (default **3 days**), live auto-refreshing log viewer with configurable entry count, automatic credential redaction, and 1-click `.log` export for troubleshooting.
- **Remote Access & Multi-User RBAC:** Provider-agnostic Remote Access setup (**Tailscale**, **Cloudflare Tunnel**, **Nginx/Caddy Reverse Proxy**, or **WireGuard/Custom**) plus HexCasa-managed users with PBKDF2-SHA256 credentials and granular permissions (Admin, Apps, Storage, Shares, Terminal, Remote Access).
- **Built-In Host & Container Terminal (SSH):** Interactive Linux shell and 1-click container `docker exec` shell right from HexCasa with mobile quick-command chips.
- **Expert Mode, Self-Hiding & Versioning:** Jump straight into native CasaOS anytime, move CasaOS's Gateway port from Settings, hide the HexCasa container from HexCasa's own Apps list, and check for new HexCasa releases right from Settings.

---

## Installation Options

Both releases are built automatically from the same `main` branch (`ghcr.io/mattkaydev/hexcasa`).

### Option 1: Install as an App on Existing CasaOS (Default Port `5080`)

Best if you **already have CasaOS** running and want to try HexCasa alongside it first.

1. Open your CasaOS web UI → **App Store** → **Custom Install** → **Import**.
2. Paste or upload [`deploy/casaos-app/docker-compose.yml`](deploy/casaos-app/docker-compose.yml) (or download `hexcasa-app-docker-compose.yml` from the [GitHub Releases](https://github.com/MattKayDev/HexCasa/releases) page).
3. *(Optional)* Set `CASAOS_URL` to your CasaOS IP (default is `http://host.docker.internal:80`).
4. Click **Install** and open HexCasa at `http://<your-server-ip>:5080`.

#### Optional: Make HexCasa Your Primary UI on Port `80`
1. Open **HexCasa → Settings → CasaOS Gateway Port**.
2. Change CasaOS's port from `80` to **`90`** (preset button included) and confirm.
3. In **Apps** (or native CasaOS on `:90`), edit the `hexcasa` container's host port from `5080` to **`80`** and update `CASAOS_URL` to `http://<your-server-ip>:90`.
4. Enable **Settings → Hide HexCasa from Apps List** so HexCasa feels like a native OS frontend.

*(You can also add `https://github.com/MattKayDev/HexCasa/archive/refs/heads/main.zip` as a Custom App Store in CasaOS to install HexCasa from `deploy/appstore/`.)*

---

### Option 2: Install HexCasa OS (Full Stack One-Liner)

Installs **official CasaOS** on port **`90`** (backend / Expert Mode) and deploys **HexCasa** on port **`80`** as your primary frontend in one command:

```bash
curl -fsSL https://raw.githubusercontent.com/MattKayDev/HexCasa/main/deploy/os-installer/install.sh | sudo bash
```

#### Useful Installer Flags
```bash
# Custom ports + pre-install hdparm & smartmontools for HDD spindown & SMART health
curl -fsSL https://raw.githubusercontent.com/MattKayDev/HexCasa/main/deploy/os-installer/install.sh | sudo bash -s -- --port 80 --casaos-port 90 --with-hdparm
```

| Flag | Default | Description |
| :--- | :--- | :--- |
| `--port` | `80` | Port for HexCasa Web UI |
| `--casaos-port` | `90` | Port for CasaOS backend gateway |
| `--tag` | `latest` | Docker image tag (e.g. `v1.3.0`) |
| `--with-hdparm` | `false` | Installs `hdparm` & `smartmontools` for persistent HDD spindown & SMART |
| `--dry-run` | `false` | Preview configuration without modifying the host |

#### Uninstall HexCasa OS Frontend
```bash
curl -fsSL https://raw.githubusercontent.com/MattKayDev/HexCasa/main/deploy/os-installer/uninstall.sh | sudo bash -s -- --restore-casaos-port
```
Your CasaOS installation, Docker containers, and `/DATA` files remain untouched.

---

## HexCasa Mobile (PWA & Native App Prototype)

- **Instant Mobile App (PWA):** Open HexCasa in iPhone Safari (**Share → Add to Home Screen**) or Android Chrome (**Install App**) for a full-screen standalone Home Screen app with safe-area notch support — zero cables or app store required.
- **Native Companion App (Prototype):** An experimental `.NET 10 MAUI` app also lives under [`mobile/HexCasa.Mobile/`](mobile/HexCasa.Mobile/README.md) with multi-server profiles and automatic **Local LAN → Remote** fallback.

> [!NOTE]
> The mobile app is currently kept inside this repository for convenience while in early prototype development, and **will eventually move into its own dedicated repository** (`hexcasa-mobile`).
>
> GitHub Actions automatically builds the Android `.apk` artifact. iOS builds can be compiled and deployed locally via Xcode on macOS (see [`mobile/HexCasa.Mobile/README.md`](mobile/HexCasa.Mobile/README.md)).

---

## Security & Production Deployment Guidance

- **Keep `CASAOS_URL` Local or Use HTTPS:** In production, run HexCasa on the same host as CasaOS and set `CASAOS_URL` to a loopback/local bridge address (`http://127.0.0.1:80` or `http://host.docker.internal:80`)—or terminate TLS with an `https://` reverse proxy in front of CasaOS—so CasaOS credentials and JWTs never traverse your LAN in cleartext.
- **Serve HexCasa over HTTPS for Remote Access:** When accessing HexCasa remotely, always place it behind HTTPS (Tailscale Serve, Cloudflare Tunnel, Caddy, or Nginx with TLS) so `HttpOnly` session cookies are transmitted securely.
- **Explicitly Configure Trusted Reverse Proxies:** By default, HexCasa only trusts `X-Forwarded-For` / `X-Forwarded-Proto` headers from loopback (`127.0.0.1`, `::1`). If you run a reverse proxy on a separate container/host IP, set `HEXCASA_TRUSTED_PROXIES` (comma-separated IPs or CIDRs, e.g. `172.17.0.1,10.0.0.0/8`) so LAN-only (`CanAccessRemote = false`) policies remain accurate.
- **Security Environment Variables:**
  - `HEXCASA_ALLOW_CUSTOM_SERVER_URL` *(default: `false`)* — Keep `false` in production so the CasaOS target URL is locked to `CASAOS_URL`.
  - `HEXCASA_TRUSTED_PROXIES` *(default: empty / loopback only)* — Comma-separated proxy IPs/CIDRs trusted for `ForwardedHeaders`.
  - `HEXCASA_ALLOW_PRIVATE_WEBHOOKS` *(default: `false`)* — Set to `true` only if you intentionally point Smart Alerts (e.g. self-hosted `ntfy` or webhook) at a private LAN RFC1918 IP.

---

## Troubleshooting & Reporting Issues

If something isn't working as expected, please include your diagnostic logs when opening a [GitHub Issue](https://github.com/MattKayDev/HexCasa/issues/new/choose) so the problem can be identified quickly:

1. Open **HexCasa → Settings → Logs & Diagnostics** (accessible from the mobile section menu on phones or the top tabs on desktop).
2. Make sure **Diagnostic Logging** is enabled (you can set the detail level to **Default** for user actions + warnings/errors, or **Verbose** for full debug detail, choose how many days of logs to keep — **3 days** by default — and monitor entries live with configurable auto-refresh and entry count).
3. Reproduce the issue, then click **Download Logs (.log)** and attach the file to your GitHub Issue. Passwords and auth tokens are automatically redacted.

---

## Local Development

Requires the **.NET 10 SDK**:

```bash
dotnet run --urls http://0.0.0.0:5080
```

Configure the default CasaOS URL in `appsettings.json` (`CasaOs:DefaultServerUrl`) or via the `CASAOS_URL` environment variable.

---

## Support HexCasa

HexCasa is completely free and open-source (MIT). If it has saved you time or made your home server nicer to use, consider supporting development:

[![Buy Me a Coffee](https://img.shields.io/badge/Buy%20Me%20a%20Coffee-mattkaydev-FFDD00?style=for-the-badge&logo=buy-me-a-coffee&logoColor=black)](https://buymeacoffee.com/mattkaydev)

---

## Disclaimer

> [!WARNING]
> HexCasa is currently in **pre-1.0 development** and is provided **"as is"**, without warranty of any kind. While it is designed to run safely alongside CasaOS, advanced features such as SSH drive control, disk formatting, ZFS/MergerFS pool creation, and `/etc/fstab` edits can modify host system files or erase drives if misused. **Always back up important data before making storage or system changes.** The author is not responsible for any data loss, misconfiguration, or damage resulting from the use of this software.

