#!/usr/bin/env bash
# Installs or updates AITrans for the current user on Linux (no root needed):
#   - self-contained build (bundles .NET) in ~/.local/share/AITrans
#   - icon and application-menu entry, plus a launcher on the desktop
#
# Usage:
#   ./install-linux.sh                  install or update
#   ./install-linux.sh --no-desktop     without the launcher on the desktop
#   ./install-linux.sh --uninstall      remove the app, icon and launchers (settings are kept)
set -euo pipefail

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
PROJECT_FILE="$SCRIPT_DIR/AITrans.Desktop.csproj"
ICON_SOURCE="$SCRIPT_DIR/../AITrans/Assets/translation_logo2.ico"

case "$(uname -m)" in
  x86_64)  RUNTIME_IDENTIFIER="linux-x64" ;;
  aarch64) RUNTIME_IDENTIFIER="linux-arm64" ;;
  *) echo "Unsupported architecture: $(uname -m)" >&2; exit 1 ;;
esac

DATA_HOME="${XDG_DATA_HOME:-$HOME/.local/share}"
INSTALL_DIR="${AITRANS_INSTALL_DIR:-$DATA_HOME/AITrans}"
APP_EXECUTABLE="AITrans.Desktop"
ICON_FILE="$DATA_HOME/icons/hicolor/128x128/apps/aitrans.png"
MENU_FILE="$DATA_HOME/applications/aitrans.desktop"
DESKTOP_DIR="$(xdg-user-dir DESKTOP 2>/dev/null || echo "$HOME/Desktop")"
DESKTOP_FILE="$DESKTOP_DIR/aitrans.desktop"

ADD_DESKTOP_LAUNCHER=1
UNINSTALL=0
for arg in "$@"; do
  case "$arg" in
    --no-desktop) ADD_DESKTOP_LAUNCHER=0 ;;
    --uninstall)  UNINSTALL=1 ;;
    -h|--help)    sed -n '2,9p' "$0" | sed 's/^# \{0,1\}//'; exit 0 ;;
    *) echo "Unknown option: $arg (see --help)" >&2; exit 1 ;;
  esac
done

refresh_menus() {
  update-desktop-database "$DATA_HOME/applications" >/dev/null 2>&1 || true
  gtk-update-icon-cache -q -t "$DATA_HOME/icons/hicolor" >/dev/null 2>&1 || true
  if command -v kbuildsycoca6 >/dev/null 2>&1; then kbuildsycoca6 >/dev/null 2>&1 || true; fi
}

if [[ $UNINSTALL -eq 1 ]]; then
  rm -rf "$INSTALL_DIR"
  rm -f "$ICON_FILE" "$MENU_FILE" "$DESKTOP_FILE"
  refresh_menus
  echo "AITrans removed (settings and data in your home folder are kept)."
  exit 0
fi

command -v dotnet >/dev/null 2>&1 || { echo "dotnet SDK not found in PATH." >&2; exit 1; }

if pgrep -f "$INSTALL_DIR/$APP_EXECUTABLE" >/dev/null 2>&1; then
  echo "AITrans is running. Close it before updating." >&2
  exit 1
fi

# Build into a staging folder first: a failed build leaves the installed version untouched,
# and swapping whole folders drops files the new version no longer ships.
STAGING_DIR="$INSTALL_DIR.new"
rm -rf "$STAGING_DIR"
trap 'rm -rf "$STAGING_DIR"' EXIT

echo "Publishing self-contained build for $RUNTIME_IDENTIFIER..."
dotnet publish "$PROJECT_FILE" \
  -c Release \
  -r "$RUNTIME_IDENTIFIER" \
  --self-contained true \
  -o "$STAGING_DIR" \
  -nologo -v quiet

chmod -R u+rwX,go+rX,go-w "$STAGING_DIR"
chmod +x "$STAGING_DIR/$APP_EXECUTABLE"

mkdir -p "$(dirname "$INSTALL_DIR")"
rm -rf "$INSTALL_DIR.old"
[[ -d "$INSTALL_DIR" ]] && mv "$INSTALL_DIR" "$INSTALL_DIR.old"
mv "$STAGING_DIR" "$INSTALL_DIR"
rm -rf "$INSTALL_DIR.old"
trap - EXIT

# Icon (the .ico is 128×128). Needs ImageMagick; without it the menu shows a generic icon.
mkdir -p "$(dirname "$ICON_FILE")"
if command -v magick >/dev/null 2>&1; then
  magick "$ICON_SOURCE" "$ICON_FILE"
elif command -v convert >/dev/null 2>&1; then
  convert "$ICON_SOURCE" "$ICON_FILE"
else
  echo "ImageMagick not found: skipping the icon (sudo dnf install ImageMagick)." >&2
fi

mkdir -p "$(dirname "$MENU_FILE")"
cat > "$MENU_FILE" <<EOF
[Desktop Entry]
Type=Application
Name=AITrans
GenericName=AI Translator
Comment=AI превод, четене на глас и флашкарти
Exec="$INSTALL_DIR/$APP_EXECUTABLE"
Path=$INSTALL_DIR
Icon=aitrans
Terminal=false
Categories=Office;
StartupWMClass=AITrans.Desktop
EOF
chmod +x "$MENU_FILE"

if [[ $ADD_DESKTOP_LAUNCHER -eq 1 && -d "$DESKTOP_DIR" ]]; then
  cp "$MENU_FILE" "$DESKTOP_FILE"
  chmod +x "$DESKTOP_FILE"
fi

refresh_menus

echo
echo "AITrans installed in $INSTALL_DIR"
if [[ $ADD_DESKTOP_LAUNCHER -eq 1 ]]; then
  echo "Start it from the application menu (Office → AITrans) or the desktop launcher."
else
  echo "Start it from the application menu (Office → AITrans)."
fi
