# HexCasa Mobile (iOS & Android)

Native **.NET 10 MAUI** companion app for **HexCasa** with **Smart Local LAN → Remote Auto-Fallback**.

## Features
- **Multi-Server Profiles:** Save one or more HexCasa servers with both a **Local LAN URL** (e.g. `http://192.168.0.102`) and a **Remote Access URL** (e.g. Cloudflare Tunnel, Tailscale, or Nginx Reverse Proxy).
- **Smart LAN-First Auto-Fallback:** Probes `<LocalUrl>/health` (1.8 s timeout) on launch, app resume, and Wi-Fi ↔ Cellular network switches. Connects directly over fast local LAN when you're at home, and seamlessly falls back to your Remote URL when away.
- **Live URL Tester:** Verify both Local LAN and Remote reachability, latency, and HexCasa version before connecting.
- **Full-Screen HexCasa WebView:** Compact native status pill (`● LAN` / `● Remote`) with 1-tap LAN re-probe, reload, and server switcher.

## Build & Run

### iOS Simulator (macOS + Xcode + `.NET 10 MAUI`)
```bash
cd mobile/HexCasa.Mobile
dotnet build -f net10.0-ios
# Launch on iOS Simulator:
dotnet build -t:Run -f net10.0-ios
```

### Physical iPhone (via USB + Xcode signing)
```bash
dotnet build -t:Run -f net10.0-ios -p:RuntimeIdentifier=ios-arm64
```
*(Ensure you have your Apple Developer Team configured in Xcode or pass `-p:CodesignKey=...`.)*

### Android (`.apk` / Emulator / Device)
```bash
# One-time workload install if not already installed:
dotnet workload install android

cd mobile/HexCasa.Mobile
dotnet build -f net10.0-android
```
