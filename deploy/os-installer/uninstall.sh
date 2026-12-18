#!/usr/bin/env bash
set -euo pipefail

# ==============================================================================
# HexCasa OS Uninstaller
# Removes the HexCasa frontend container and optionally restores CasaOS to :80.
# ==============================================================================

INSTALL_DIR="/opt/hexcasa"
RESTORE_CASAOS_PORT=false

while [[ $# -gt 0 ]]; do
  case "$1" in
    --restore-casaos-port) RESTORE_CASAOS_PORT=true; shift ;;
    -h|--help)
      echo "Usage: sudo bash uninstall.sh [--restore-casaos-port]"
      exit 0
      ;;
    *) echo "Unknown option: $1"; exit 1 ;;
  esac
done

if [[ "$(id -u)" -ne 0 ]]; then
  echo "Please run as root (use sudo)." >&2
  exit 1
fi

if [[ -f "${INSTALL_DIR}/docker-compose.yml" ]]; then
  echo "[HexCasa] Stopping and removing HexCasa container..."
  if docker compose version >/dev/null 2>&1; then
    docker compose -f "${INSTALL_DIR}/docker-compose.yml" down
  else
    docker-compose -f "${INSTALL_DIR}/docker-compose.yml" down
  fi
  rm -rf "$INSTALL_DIR"
else
  docker rm -f hexcasa 2>/dev/null || true
fi

if [[ "$RESTORE_CASAOS_PORT" == "true" ]]; then
  GATEWAY_INI="/etc/casaos/gateway.ini"
  if [[ -f "$GATEWAY_INI" ]]; then
    echo "[HexCasa] Restoring CasaOS Gateway back to port 80..."
    sed -i.bak -E "s/^\s*port\s*=.*/port = 80/" "$GATEWAY_INI"
    systemctl restart casaos-gateway
  fi
fi

echo "[HexCasa] Uninstall complete. Your CasaOS installation and apps are untouched."
