# HexCasa

A **HexOS-inspired Command Deck Web UI** built in **Blazor (.NET 10)** that runs cleanly on top of your existing **CasaOS** setup — keeping CasaOS untouched underneath.

**Live Interactive Demo:** [https://mattkaydev.github.io/HexCasa/](https://mattkaydev.github.io/HexCasa/)

---

## Screenshots

### Command Deck (Dashboard)
![HexCasa Command Deck](docs/screenshots/dashboard.png)

### Apps & App Center
![HexCasa Apps](docs/screenshots/apps.png)

### Storage, `/mnt/` Mounted Shares & Drive Power Control
![HexCasa Storage](docs/screenshots/storage.png)

### Host Terminal (SSH) & Mobile View
| Host Terminal (SSH) | iPhone / Mobile Deck |
| :---: | :---: |
| ![HexCasa Terminal](docs/screenshots/terminal.png) | <img src="docs/screenshots/mobile.png" alt="HexCasa Mobile" width="280" /> |

---

## Features
- **HexOS Command Deck:** Obsidian & purple dark theme (with Light Mode toggle), live CPU / Memory / Storage / Network circular gauges, customizable widget visibility & ordering, and mobile-first iPhone navigation.
- **Apps & App Center:** View, start, stop, restart, remove, and inspect live container logs; edit any app with **Visual Settings** or raw **Docker Compose YAML**; install 1-click or customized apps from CasaOS App Stores (or deploy custom Compose stacks).
- **Storage, `/mnt/` Mounting & Drive Control:** Mount SMB/CIFS, NFS, or local partitions directly into `/mnt/` without a terminal, inspect capacity & health, and optionally connect via an in-memory **SSH Drive Bridge** for `hdparm` spindown timers, APM noise/power control, and wake diagnostics.
- **Folders & SMB Shares:** Browse host directories (`/DATA`, `/mnt`, `/`) and manage Samba shares.
- **Built-In Host Terminal (SSH):** Interactive Linux shell right from HexCasa with mobile quick-command chips.
- **Expert Mode & Self-Hiding:** Jump straight into native CasaOS anytime, move CasaOS's Gateway port from Settings, and hide the HexCasa container from HexCasa's own Apps list (while keeping it visible in CasaOS).
- **HexOS Modules (TBD):** Virtual Machines and Buddy Backup screens staged for future companion bridges.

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
# Custom ports + pre-install hdparm & smartmontools for HDD spindown control
curl -fsSL https://raw.githubusercontent.com/MattKayDev/HexCasa/main/deploy/os-installer/install.sh | sudo bash -s -- --port 80 --casaos-port 90 --with-hdparm
```

| Flag | Default | Description |
| :--- | :--- | :--- |
| `--port` | `80` | Port for HexCasa Web UI |
| `--casaos-port` | `90` | Port for CasaOS backend gateway |
| `--tag` | `latest` | Docker image tag (e.g. `v1.0.0`) |
| `--with-hdparm` | `false` | Installs `hdparm` & `smartmontools` for HDD spindown |
| `--dry-run` | `false` | Preview configuration without modifying the host |

#### Uninstall HexCasa OS Frontend
```bash
curl -fsSL https://raw.githubusercontent.com/MattKayDev/HexCasa/main/deploy/os-installer/uninstall.sh | sudo bash -s -- --restore-casaos-port
```
Your CasaOS installation, Docker containers, and `/DATA` files remain untouched.

---

## Local Development

Requires the **.NET 10 SDK**:

```bash
dotnet run --urls http://0.0.0.0:5080
```

Configure the default CasaOS URL in `appsettings.json` (`CasaOs:DefaultServerUrl`) or via the `CASAOS_URL` environment variable.
