# Security Policy

## Supported Versions

HexCasa is currently in pre-1.0 active development. Security fixes are released on the latest `0.x` version:

| Version | Supported |
| :--- | :--- |
| Latest (`>= v0.15.2`) | :white_check_mark: Supported |
| `<= v0.15.1.2` | :x: Please upgrade immediately |

## Reporting a Vulnerability

Please **do not** open a public GitHub issue for security vulnerabilities.

Instead, report vulnerabilities privately using **GitHub Private Vulnerability Reporting**:

1. Go to the [**Security** tab](https://github.com/MattKayDev/HexCasa/security) of this repository.
2. Click **Report a vulnerability** (or go directly to [New Vulnerability Report](https://github.com/MattKayDev/HexCasa/security/advisories/new)).
3. Include as much detail as possible:
   - Affected HexCasa version and deployment method (CasaOS app vs. OS installer)
   - Steps to reproduce or proof of concept
   - Potential impact and any suggested mitigation

### What to Expect
- **Acknowledgement:** Within 48 hours.
- **Fix & Disclosure:** We will work to validate and patch confirmed issues promptly, coordinate release timing with you, and publish a GitHub Security Advisory (crediting you if you'd like) once a patched release is available.

## Deployment Security Best Practices

- Keep HexCasa on your **local LAN** or behind a private VPN (**Tailscale** / **WireGuard**) whenever possible.
- If you expose HexCasa externally, always place it behind an **HTTPS reverse proxy** (Cloudflare Tunnel, Nginx, or Caddy) and configure `HexCasa:TrustedProxies` explicitly.
- Keep `CASAOS_URL` locked to your local CasaOS instance (`AllowCustomServerUrl: false`, the default).
- Regularly review **Settings → Users & Access** for unexpected accounts.
