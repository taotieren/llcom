#!/usr/bin/env bash
set -euo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
DIST_DIR="${DIST_DIR:-$ROOT/dist/llcom}"
OUT_DIR="${OUT_DIR:-$ROOT/temp}"
# 版本号单一来源：llcom.Arc.csproj 的 <Version>，允许 VERSION 环境变量覆盖。
VERSION="${VERSION:-$(awk -F'[<>]' '/<Version>/{print $3; exit}' "$ROOT/llcom.Arc/llcom.Arc.csproj")}"
if [[ -z "$VERSION" ]]; then
  echo "Unable to read <Version> from $ROOT/llcom.Arc/llcom.Arc.csproj (set VERSION to override)" >&2
  exit 1
fi
# App Store / Info.plist 的 CFBundleShortVersionString 要求 3 段 Major.Minor.Patch，
# CFBundleVersion 保留完整构建版本（含第 4 段）。
IFS='.' read -r VERSION_MAJOR VERSION_MINOR VERSION_PATCH _ <<< "${VERSION%%-*}"
SHORT_VERSION="${VERSION_MAJOR}.${VERSION_MINOR}.${VERSION_PATCH}"

RID="${RID:-}"
if [[ -z "$RID" ]]; then
  case "$(uname -m)" in
    arm64) RID="osx-arm64" ;;
    *) RID="osx-x64" ;;
  esac
fi
case "$RID" in
  osx-arm64|osx-x64) ;;
  *) echo "Unsupported macOS RID: $RID (expected osx-arm64|osx-x64)" >&2; exit 1 ;;
esac

if [[ ! -f "$DIST_DIR/llcom" ]]; then
  echo "Missing executable: $DIST_DIR/llcom" >&2
  exit 1
fi
if [[ ! -f "$DIST_DIR/icons/llcom.icns" ]]; then
  echo "Missing required asset: icons/llcom.icns" >&2
  exit 1
fi
for NATIVE_DYLIB in liblua54.dylib libSystem.IO.Ports.Native.dylib; do
  if [[ ! -f "$DIST_DIR/$NATIVE_DYLIB" ]]; then
    echo "Missing $NATIVE_DYLIB: run 'RID=$RID bash scripts/publish-arc.sh' (macOS uses non-single-file publish)" >&2
    exit 1
  fi
done

mkdir -p "$OUT_DIR"
WORK="$(mktemp -d)"
trap 'rm -rf "$WORK"' EXIT

APP="$WORK/llcom.app"
mkdir -p "$APP/Contents/MacOS" "$APP/Contents/Resources"

# Apple TN2206：Contents/MacOS 只放已签名代码与显式原生库，全部数据资源迁移到 Contents/Resources。
# Global.AppPath 仍为 AppContext.BaseDirectory（Contents/MacOS），用于 ProfilePathResolver 与单实例锁；
# Global.ContentRoot 解析为 Contents/Resources，统一承载只读资源（core_script / user_script_* / Languages / LICENSE 等）。
cp -f "$DIST_DIR/llcom" "$APP/Contents/MacOS/llcom"
chmod 755 "$APP/Contents/MacOS/llcom"
for NATIVE_DYLIB in liblua54.dylib libSystem.IO.Ports.Native.dylib; do
  cp -f "$DIST_DIR/$NATIVE_DYLIB" "$APP/Contents/MacOS/$NATIVE_DYLIB"
  chmod 755 "$APP/Contents/MacOS/$NATIVE_DYLIB"
done

for RESOURCE_DIR in core_script user_script_run user_script_send_convert user_script_recv_convert Languages icons; do
  if [[ -d "$DIST_DIR/$RESOURCE_DIR" ]]; then
    mkdir -p "$APP/Contents/Resources/$RESOURCE_DIR"
    cp -a "$DIST_DIR/$RESOURCE_DIR/." "$APP/Contents/Resources/$RESOURCE_DIR/"
  fi
done
for RESOURCE_FILE in LICENSE THIRD-PARTY-NOTICES.txt 反馈网址.txt; do
  if [[ -f "$DIST_DIR/$RESOURCE_FILE" ]]; then
    cp -f "$DIST_DIR/$RESOURCE_FILE" "$APP/Contents/Resources/$RESOURCE_FILE"
  fi
done
cp -f "$DIST_DIR/icons/llcom.icns" "$APP/Contents/Resources/llcom.icns"

# LibUsbDotNet 3.0.102-alpha 的 macOS native resolver 请求 libusb-1.0.0.dylib，
# 而 NuGet 包内携带的是 libusb-1.0.dylib；非单文件发布时两者都作为显式 Mach-O
# 文件放在 Contents/MacOS（AppContext.BaseDirectory 与 NATIVE_DLL_SEARCH_DIRECTORIES
# 覆盖该目录），不再依赖 $HOME/.net 自解压。
LIBUSB_VERSION="$(awk -F'"' '/<PackageReference Include="LibUsbDotNet"/{print $4; exit}' "$ROOT/llcom.Arc/llcom.Arc.csproj")"
NUGET_CACHE="${NUGET_PACKAGES:-$HOME/.nuget/packages}"
# 严格按目标 RID 从 NuGet runtimes 取对应架构的 dylib，避免交叉发布时混入错误架构。
LIBUSB_SRC="${LIBUSB_DYLIB:-}"
if [[ -z "$LIBUSB_SRC" ]]; then
  for candidate in \
    "$NUGET_CACHE/libusbdotnet/$LIBUSB_VERSION/runtimes/$RID/native/libusb-1.0.dylib" \
    "$DIST_DIR/libusb-1.0.dylib" \
    "$DIST_DIR/libusb-1.0.0.dylib"
  do
    if [[ -f "$candidate" ]]; then
      LIBUSB_SRC="$candidate"
      break
    fi
  done
fi
if [[ -z "$LIBUSB_SRC" || ! -f "$LIBUSB_SRC" ]]; then
  echo "Missing $RID libusb-1.0.dylib (restore LibUsbDotNet $LIBUSB_VERSION for $RID or set LIBUSB_DYLIB)" >&2
  exit 1
fi
cp -f "$LIBUSB_SRC" "$APP/Contents/MacOS/libusb-1.0.dylib"
chmod 755 "$APP/Contents/MacOS/libusb-1.0.dylib"
cp -f "$LIBUSB_SRC" "$APP/Contents/MacOS/libusb-1.0.0.dylib"
chmod 755 "$APP/Contents/MacOS/libusb-1.0.0.dylib"

# 封印前校验：Contents/MacOS 只允许代码与显式原生库，必需只读资源必须落在 Contents/Resources。
UNEXPECTED_MACOS="$(find "$APP/Contents/MacOS" -mindepth 1 -maxdepth 1 \
  ! -name llcom ! -name liblua54.dylib ! -name libSystem.IO.Ports.Native.dylib \
  ! -name libusb-1.0.dylib ! -name libusb-1.0.0.dylib -print)"
if [[ -n "$UNEXPECTED_MACOS" ]]; then
  echo "ERROR: Contents/MacOS must contain only signed code and native libraries: $UNEXPECTED_MACOS" >&2
  exit 1
fi
for REQUIRED_RESOURCE in \
  core_script/head.lua Languages/en-US.json LICENSE THIRD-PARTY-NOTICES.txt 反馈网址.txt llcom.icns
do
  if [[ ! -f "$APP/Contents/Resources/$REQUIRED_RESOURCE" ]]; then
    echo "Missing required bundle resource: Contents/Resources/$REQUIRED_RESOURCE" >&2
    exit 1
  fi
done

# .NET 11 官方支持矩阵仅含 macOS 15/26/27（Arm64、x64），最低系统版本为 15.0。
cat > "$APP/Contents/Info.plist" <<EOF
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
  <key>CFBundleExecutable</key>
  <string>llcom</string>
  <key>CFBundleIdentifier</key>
  <string>org.chenxuu.llcom</string>
  <key>CFBundleName</key>
  <string>LLCOM</string>
  <key>CFBundleDisplayName</key>
  <string>LLCOM</string>
  <key>CFBundlePackageType</key>
  <string>APPL</string>
  <key>CFBundleVersion</key>
  <string>$VERSION</string>
  <key>CFBundleShortVersionString</key>
  <string>$SHORT_VERSION</string>
  <key>CFBundleIconFile</key>
  <string>llcom.icns</string>
  <key>NSHighResolutionCapable</key>
  <true/>
  <key>LSMinimumSystemVersion</key>
  <string>15.0</string>
</dict>
</plist>
EOF
if [[ "$(uname -s)" == "Darwin" ]] && command -v plutil >/dev/null 2>&1; then
  plutil -lint "$APP/Contents/Info.plist"
fi

# 可选代码签名钩子：默认不设置 LLCOM_CODESIGN_IDENTITY 时保持未签名、未公证，不引入假行为。
# 正式分发仍需 Developer ID Application 证书、Hardened Runtime、时间戳与 notarytool 公证；
# 先签显式 dylib 与主可执行文件，最后签 bundle 以封印 Contents/Resources 中的只读资源。
if [[ -n "${LLCOM_CODESIGN_IDENTITY:-}" ]]; then
  if [[ "$(uname -s)" != "Darwin" ]] || ! command -v codesign >/dev/null 2>&1; then
    echo "LLCOM_CODESIGN_IDENTITY is set but codesign is unavailable on this host" >&2
    exit 1
  fi
  codesign --force --options runtime --timestamp --sign "$LLCOM_CODESIGN_IDENTITY" \
    "$APP/Contents/MacOS/liblua54.dylib" \
    "$APP/Contents/MacOS/libSystem.IO.Ports.Native.dylib" \
    "$APP/Contents/MacOS/libusb-1.0.dylib" \
    "$APP/Contents/MacOS/libusb-1.0.0.dylib" \
    "$APP/Contents/MacOS/llcom"
  codesign --force --options runtime --timestamp --sign "$LLCOM_CODESIGN_IDENTITY" "$APP"
fi

ARTIFACT_RID="${RID//-/_}"
DMG_FILE="$OUT_DIR/llcom_arc_${ARTIFACT_RID}.dmg"
PKG_FILE="$OUT_DIR/llcom_arc_${ARTIFACT_RID}.pkg"

rm -f "$DMG_FILE" "$PKG_FILE"
hdiutil create -volname LLCOM -srcfolder "$APP" -ov -format UDZO "$DMG_FILE"
pkgbuild --component "$APP" --identifier org.chenxuu.llcom --version "$VERSION" --install-location /Applications "$PKG_FILE"

# 注意：默认不执行代码签名与公证（notarization）；仅当显式设置 LLCOM_CODESIGN_IDENTITY
# 时才调用 codesign，正式对外分发仍需 Developer ID 签名与 notarytool 公证。
echo "Package dmg: $DMG_FILE"
echo "Package pkg: $PKG_FILE"
