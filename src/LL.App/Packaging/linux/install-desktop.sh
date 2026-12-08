#!/usr/bin/env bash
set -euo pipefail

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
APP_DIR="$(cd "${SCRIPT_DIR}/../.." && pwd)"

ICON_DIR="${HOME}/.local/share/icons/hicolor/512x512/apps"
APPS_DIR="${HOME}/.local/share/applications"

mkdir -p "${ICON_DIR}" "${APPS_DIR}"
cp "${APP_DIR}/Assets/ll-icon-512.png" "${ICON_DIR}/ll-launcher.png"
sed "s|^Exec=.*|Exec=${APP_DIR}/LL.App|" "${SCRIPT_DIR}/ll.desktop" > "${APPS_DIR}/ll-launcher.desktop"

if command -v update-desktop-database >/dev/null 2>&1; then
  update-desktop-database "${APPS_DIR}" || true
fi

echo "Installed LL desktop entry and icon for current user."
