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

mkdir -p "$OUT_DIR"
WORK="$(mktemp -d)"
trap 'rm -rf "$WORK"' EXIT

APP="$WORK/llcom.app"
mkdir -p "$APP/Contents/MacOS" "$APP/Contents/Resources"

# 可执行文件与外置资源放在 Contents/MacOS，与发布目录保持一致；
# App 图标单独放在 Contents/Resources；过滤 Windows/Linux 专用元数据。
cp -a "$DIST_DIR/." "$APP/Contents/MacOS/"
rm -f "$APP/Contents/MacOS/llcom.desktop" "$APP/Contents/MacOS/llcom.metainfo.xml" \
  "$APP/Contents/MacOS/icons/llcom.ico" "$APP/Contents/MacOS/llcom.exe"
cp -a "$DIST_DIR/icons/llcom.icns" "$APP/Contents/Resources/llcom.icns"

# LibUsbDotNet 3.0.102-alpha 的 macOS native resolver 请求 libusb-1.0.0.dylib，
# 而 NuGet 包内携带的是 libusb-1.0.dylib；单文件自解压后文件名不变，
# 因此把同一份 dylib 以 libusb-1.0.0.dylib 名称放进 Contents/MacOS
# （AppContext.BaseDirectory 与 NATIVE_DLL_SEARCH_DIRECTORIES 覆盖该目录），
# 同时保留 libusb-1.0.dylib 原名称兼容。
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
cp -f "$LIBUSB_SRC" "$APP/Contents/MacOS/libusb-1.0.0.dylib"
chmod 755 "$APP/Contents/MacOS/libusb-1.0.0.dylib"
if [[ ! -f "$APP/Contents/MacOS/libusb-1.0.dylib" ]]; then
  cp -f "$LIBUSB_SRC" "$APP/Contents/MacOS/libusb-1.0.dylib"
  chmod 755 "$APP/Contents/MacOS/libusb-1.0.dylib"
fi
[[ -f "$APP/Contents/MacOS/libusb-1.0.0.dylib" ]] || {
  echo "Missing required native library: Contents/MacOS/libusb-1.0.0.dylib" >&2
  exit 1
}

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

ARTIFACT_RID="${RID//-/_}"
DMG_FILE="$OUT_DIR/llcom_arc_${ARTIFACT_RID}.dmg"
PKG_FILE="$OUT_DIR/llcom_arc_${ARTIFACT_RID}.pkg"

rm -f "$DMG_FILE" "$PKG_FILE"
hdiutil create -volname LLCOM -srcfolder "$APP" -ov -format UDZO "$DMG_FILE"
pkgbuild --component "$APP" --identifier org.chenxuu.llcom --version "$VERSION" --install-location /Applications "$PKG_FILE"

# 注意：此脚本未进行代码签名与公证（notarization），正式分发前需另行处理。
# 本轮保持 Contents/MacOS 承载外置资源与 dylib 的 bundle 数据布局不变；
# 后续启用签名/公证前，需另行把 bundle 数据资源迁移到 Contents/Resources
# 并调整 Global.AppPath（超出本轮范围，是签名/公证的前置改造项）。
echo "Package dmg: $DMG_FILE"
echo "Package pkg: $PKG_FILE"
