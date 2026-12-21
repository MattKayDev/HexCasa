#!/usr/bin/env bash
set -euo pipefail

# ==============================================================================
# HexCasa OS Installer (Release 2)
# Installs official CasaOS on port 90 (backend) + HexCasa on port 80 (frontend).
# Source: https://github.com/MattKayDev/HexCasa
# ==============================================================================

HEXCASA_PORT="${HEXCASA_PORT:-80}"
CASAOS_PORT="${CASAOS_PORT:-90}"
IMAGE_TAG="${IMAGE_TAG:-0.15.2}"
IMAGE_REPO="ghcr.io/mattkaydev/hexcasa"
INSTALL_DIR="/opt/hexcasa"
WITH_HDPARM=false
DRY_RUN=false

usage() {
  cat <<EOF
HexCasa OS Installer (CasaOS backend + HexCasa frontend)

Usage:
  curl -fsSL https://raw.githubusercontent.com/MattKayDev/HexCasa/main/deploy/os-installer/install.sh | sudo bash
  sudo bash install.sh [options]

Options:
  --port <port>         Port for HexCasa Web UI (default: 80)
  --casaos-port <port>  Port for CasaOS backend gateway (default: 90)
  --tag <tag>           HexCasa Docker image tag (default: 0.15.2)
  --with-hdparm         Also install hdparm & smartmontools for HDD spindown control
  --dry-run             Print actions without making changes
  -h, --help            Show this help message
EOF
}

while [[ $# -gt 0 ]]; do
  case "$1" in
    --port) HEXCASA_PORT="$2"; shift 2 ;;
    --casaos-port) CASAOS_PORT="$2"; shift 2 ;;
    --tag) IMAGE_TAG="$2"; shift 2 ;;
    --with-hdparm) WITH_HDPARM=true; shift ;;
    --dry-run) DRY_RUN=true; shift ;;
    -h|--help) usage; exit 0 ;;
    *) echo "Unknown option: $1"; usage; exit 1 ;;
  esac
done

log() { echo -e "\033[1;35m[HexCasa OS]\033[0m $*"; }
err() { echo -e "\033[1;31m[ERROR]\033[0m $*" >&2; }

if [[ "$DRY_RUN" == "false" && "$(id -u)" -ne 0 ]]; then
  err "Please run as root (use sudo)."
  exit 1
fi

validate_port() {
  local name="$1"
  local value="$2"
  if [[ ! "$value" =~ ^[0-9]+$ ]] || (( value < 1 || value > 65535 )); then
    err "${name} must be an integer between 1 and 65535 (got '${value}')."
    exit 1
  fi
}

validate_port "--port" "$HEXCASA_PORT"
validate_port "--casaos-port" "$CASAOS_PORT"

if [[ ! "$IMAGE_TAG" =~ ^[A-Za-z0-9._-]+$ ]]; then
  err "Invalid --tag value '${IMAGE_TAG}'. Only alphanumeric characters, '.', '_' and '-' are allowed."
  exit 1
fi

if [[ "$HEXCASA_PORT" == "$CASAOS_PORT" ]]; then
  err "HexCasa port ($HEXCASA_PORT) and CasaOS port ($CASAOS_PORT) must be different."
  exit 1
fi

detect_lan_ip() {
  hostname -I 2>/dev/null | awk '{print $1}' || ip route get 1.1.1.1 2>/dev/null | awk '{for(i=1;i<=NF;i++) if ($i=="src") print $(i+1)}' || echo "127.0.0.1"
}

LAN_IP="$(detect_lan_ip)"
log "Target configuration:"
log "  HexCasa Frontend : http://${LAN_IP}:${HEXCASA_PORT}  (${IMAGE_REPO}:${IMAGE_TAG})"
log "  CasaOS Backend   : http://${LAN_IP}:${CASAOS_PORT}"
log "  Install hdparm   : ${WITH_HDPARM}"

if [[ "$DRY_RUN" == "true" ]]; then
  log "Dry run complete — no changes made."
  exit 0
fi

# 1. Install official CasaOS if not present
if ! systemctl list-unit-files | grep -q "casaos-gateway.service"; then
  log "Installing official CasaOS..."
  CASAOS_INSTALLER="$(mktemp /tmp/casaos-install.XXXXXX.sh)"
  trap 'rm -f "$CASAOS_INSTALLER"' EXIT
  curl -fsSL --proto '=https' --tlsv1.2 https://get.casaos.io -o "$CASAOS_INSTALLER"
  if [[ ! -s "$CASAOS_INSTALLER" ]]; then
    err "Failed to download CasaOS installer."
    exit 1
  fi
  bash "$CASAOS_INSTALLER"
  rm -f "$CASAOS_INSTALLER"
  trap - EXIT
else
  log "CasaOS is already installed — keeping your existing setup intact."
fi

# 2. Optional hdparm + smartmontools for 16TB HDD spindown control
if [[ "$WITH_HDPARM" == "true" ]] && command -v apt-get >/dev/null 2>&1; then
  log "Installing hdparm and smartmontools..."
  apt-get update -qq
  apt-get install -y -qq hdparm smartmontools
fi

# 3. Configure CasaOS Gateway to listen on CASAOS_PORT (default 90)
GATEWAY_INI="/etc/casaos/gateway.ini"
if [[ -f "$GATEWAY_INI" ]]; then
  log "Configuring CasaOS Gateway port to ${CASAOS_PORT} in ${GATEWAY_INI}..."
  if grep -qE '^\s*port\s*=' "$GATEWAY_INI"; then
    sed -i.bak -E "s/^\s*port\s*=.*/port = ${CASAOS_PORT}/" "$GATEWAY_INI"
  else
    printf "\n[gateway]\nport = %s\n" "$CASAOS_PORT" >> "$GATEWAY_INI"
  fi
  systemctl restart casaos-gateway
else
  log "Warning: ${GATEWAY_INI} not found — skipping CasaOS port update."
fi

# Wait briefly for CasaOS Gateway to come up on the new port
log "Waiting for CasaOS Gateway on port ${CASAOS_PORT}..."
for i in $(seq 1 15); do
  if curl -fsS -m 2 "http://127.0.0.1:${CASAOS_PORT}/v1/users/status" >/dev/null 2>&1; then
    log "CasaOS Gateway is online on port ${CASAOS_PORT}."
    break
  fi
  sleep 1
done

# 4. Deploy HexCasa container on HEXCASA_PORT (default 80)
mkdir -p "$INSTALL_DIR"
cat > "${INSTALL_DIR}/docker-compose.yml" <<EOF
name: hexcasa
services:
  hexcasa:
    image: ${IMAGE_REPO}:${IMAGE_TAG}
    container_name: hexcasa
    restart: unless-stopped
    extra_hosts:
      - "host.docker.internal:host-gateway"
    environment:
      - CASAOS_URL=http://${LAN_IP}:${CASAOS_PORT}
      - TZ=${TZ:-UTC}
    ports:
      - "${HEXCASA_PORT}:8080"
    volumes:
      - /DATA/AppData/hexcasa:/app/data
EOF

log "Pulling and starting HexCasa (${IMAGE_REPO}:${IMAGE_TAG})..."
if docker compose version >/dev/null 2>&1; then
  docker compose -f "${INSTALL_DIR}/docker-compose.yml" pull
  docker compose -f "${INSTALL_DIR}/docker-compose.yml" up -d
else
  docker-compose -f "${INSTALL_DIR}/docker-compose.yml" pull
  docker-compose -f "${INSTALL_DIR}/docker-compose.yml" up -d
fi

echo ""
echo "=================================================================="
echo "  HexCasa OS Installation Complete!"
echo "=================================================================="
if [[ "$HEXCASA_PORT" == "80" ]]; then
  echo "  HexCasa Web UI  : http://${LAN_IP}"
else
  echo "  HexCasa Web UI  : http://${LAN_IP}:${HEXCASA_PORT}"
fi
echo "  CasaOS Backend  : http://${LAN_IP}:${CASAOS_PORT}  (Expert Mode)"
echo "  Compose File    : ${INSTALL_DIR}/docker-compose.yml"
echo "=================================================================="
