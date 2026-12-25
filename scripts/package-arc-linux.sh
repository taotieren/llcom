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
if [[ ! "$VERSION" =~ ^[0-9]+\.[0-9]+\.[0-9]+(\.[0-9]+)?(-[A-Za-z0-9.]+)?$ ]]; then
  echo "Invalid VERSION: $VERSION" >&2
  exit 1
fi

RID="${RID:-}"
if [[ -z "$RID" ]]; then
  case "$(uname -m)" in
    aarch64|arm64) RID="linux-arm64" ;;
    *) RID="linux-x64" ;;
  esac
fi
case "$RID" in
  linux-x64)  PKG_ARCH="amd64"; FILE_ARCH="x64" ;;
  linux-arm64) PKG_ARCH="arm64"; FILE_ARCH="arm64" ;;
  *) echo "Unsupported Linux RID: $RID (expected linux-x64|linux-arm64)" >&2; exit 1 ;;
esac
ARTIFACT="llcom_arc_linux_${FILE_ARCH}"

if [[ ! -x "$DIST_DIR/llcom" ]]; then
  echo "Missing executable: $DIST_DIR/llcom" >&2
  exit 1
fi

REQUIRED_ASSETS=(
  "llcom.desktop" "llcom.metainfo.xml"
  "icons/llcom.ico" "icons/llcom.icns" "icons/llcom.png"
  "icons/16x16.png" "icons/32x32.png" "icons/48x48.png"
  "icons/64x64.png" "icons/128x128.png"
)
MISSING=0
for REL in "${REQUIRED_ASSETS[@]}"; do
  if [[ ! -f "$DIST_DIR/$REL" ]]; then
    echo "Missing required asset: $REL" >&2
    MISSING=1
  fi
done
if (( MISSING != 0 )); then
  echo "Package verification failed: required assets are incomplete in $DIST_DIR" >&2
  exit 1
fi

mkdir -p "$OUT_DIR"
WORK="$(mktemp -d)"
trap 'rm -rf "$WORK"' EXIT

# Linux 包内不需要 macOS icns 或 Windows 可执行文件；同时规范化文件权限避免构建 umask 泄漏。
prune_linux_payload() {
  local dir="$1"
  rm -f "$dir/icons/llcom.icns" "$dir/llcom.exe"
  find "$dir" -type d -exec chmod 755 {} +
  find "$dir" -type f -exec chmod 644 {} +
  chmod 755 "$dir/llcom"
}

# 让 AppStream <release version> 与 csproj <Version> 保持同步（版本单一来源）。
sync_metainfo_version() {
  local xml="$1"
  [[ -f "$xml" ]] || return 0
  awk -v ver="$VERSION" '
    { gsub(/<release version="[^"]*"/, "<release version=\"" ver "\""); print }
  ' "$xml" > "$xml.tmp"
  mv -f "$xml.tmp" "$xml"
}

TAR_FILE="$OUT_DIR/${ARTIFACT}.tar.gz"
DEB_FILE="$OUT_DIR/${ARTIFACT}.deb"
RPM_FILE="$OUT_DIR/${ARTIFACT}.rpm"

# 1) 便携 tar.gz：压缩包根目录直接为发布内容（与 RID 过滤后的 Linux zip 一致）。
TAR_STAGE="$WORK/tar-stage"
cp -a "$DIST_DIR/." "$TAR_STAGE/"
prune_linux_payload "$TAR_STAGE"
sync_metainfo_version "$TAR_STAGE/llcom.metainfo.xml"
rm -f "$TAR_FILE"
(cd "$TAR_STAGE" && tar -czf "$TAR_FILE" .)

# 2) deb：使用 dpkg-deb --build，不依赖 fpm。
if ! command -v dpkg-deb >/dev/null 2>&1; then
  echo "dpkg-deb not found; install dpkg (Debian/Ubuntu: sudo apt-get install -y dpkg) to build $DEB_FILE" >&2
  exit 1
fi

DEB_STAGE="$WORK/deb"
mkdir -p "$DEB_STAGE/DEBIAN" "$DEB_STAGE/usr/bin" "$DEB_STAGE/usr/lib" \
  "$DEB_STAGE/usr/share/applications" "$DEB_STAGE/usr/share/metainfo"

cat > "$DEB_STAGE/DEBIAN/control" <<EOF
Package: llcom
Version: $VERSION
Architecture: $PKG_ARCH
Maintainer: 晨旭 <chenxuuu@gmail.com>
Depends: dotnet-runtime-11.0, libusb-1.0-0
Section: devel
Priority: optional
Description: Debug serial port with Lua scripts
 LLCOM is a cross-platform serial port debugging tool with Lua scripts.
 It supports serial port debugging, data conversion and Lua automation.
EOF

# wrapper 使 AppContext.BaseDirectory 落在只读的 /usr/lib/llcom，
# 从而触发用户可写 ProfilePath 来存放运行期配置与日志。
cat > "$DEB_STAGE/usr/bin/llcom" <<'EOF'
#!/bin/sh
exec /usr/lib/llcom/llcom "$@"
EOF
chmod 755 "$DEB_STAGE/usr/bin/llcom"

cp -a "$DIST_DIR" "$DEB_STAGE/usr/lib/llcom"
prune_linux_payload "$DEB_STAGE/usr/lib/llcom"

cp -a "$DIST_DIR/llcom.desktop" "$DEB_STAGE/usr/share/applications/llcom.desktop"
cp -a "$DIST_DIR/llcom.metainfo.xml" "$DEB_STAGE/usr/share/metainfo/llcom.metainfo.xml"
sync_metainfo_version "$DEB_STAGE/usr/share/metainfo/llcom.metainfo.xml"

for size in 16 32 48 64 128; do
  install -Dm644 "$DIST_DIR/icons/${size}x${size}.png" \
    "$DEB_STAGE/usr/share/icons/hicolor/${size}x${size}/apps/llcom.png"
done
install -Dm644 "$DIST_DIR/icons/llcom.png" \
  "$DEB_STAGE/usr/share/icons/hicolor/256x256/apps/llcom.png"

find "$DEB_STAGE" -type d -exec chmod 755 {} +
chmod 755 "$DEB_STAGE/usr/bin/llcom"

rm -f "$DEB_FILE"
# --root-owner-group 强制包内属主为 root:root，避免构建用户的 uid/gid 泄漏；
# 旧版 dpkg 不支持该选项时回退到 fakeroot。
if ! dpkg-deb --build --root-owner-group "$DEB_STAGE" "$DEB_FILE"; then
  if command -v fakeroot >/dev/null 2>&1; then
    fakeroot dpkg-deb --build "$DEB_STAGE" "$DEB_FILE"
  else
    echo "dpkg-deb --root-owner-group failed and fakeroot is not available" >&2
    exit 1
  fi
fi

# 3) rpm：使用 rpmbuild -bb 与临时 _topdir，spec 中所有路径基于 RPM 宏与 buildroot。
if ! command -v rpmbuild >/dev/null 2>&1; then
  echo "rpmbuild not found; install rpm (Debian/Ubuntu: sudo apt-get install -y rpm) to build $RPM_FILE" >&2
  exit 1
fi

RPM_TOP="$WORK/rpm"
mkdir -p "$RPM_TOP/BUILD" "$RPM_TOP/RPMS" "$RPM_TOP/SOURCES" "$RPM_TOP/SPECS" "$RPM_TOP/SRPMS"
cp -a "$DIST_DIR" "$RPM_TOP/SOURCES/llcom"
prune_linux_payload "$RPM_TOP/SOURCES/llcom"
sync_metainfo_version "$RPM_TOP/SOURCES/llcom/llcom.metainfo.xml"
cat > "$RPM_TOP/SOURCES/llcom-wrapper" <<'EOF'
#!/bin/sh
exec /usr/lib/llcom/llcom "$@"
EOF

cat > "$RPM_TOP/SPECS/llcom.spec" <<EOF
%define debug_package %{nil}
%global _build_id_links none

Name:           llcom
Version:        $VERSION
Release:        1
BuildArch:      $PKG_ARCH
License:        Apache-2.0 AND LGPL-3.0-or-later AND MPL-2.0 AND MIT
Summary:        Debug serial port with Lua scripts
URL:            https://github.com/chenxuuu/llcom
Requires:       dotnet-runtime-11.0
Requires:       libusb1
Requires:       hicolor-icon-theme
AutoReqProv:    no

%description
Debug serial port with Lua scripts.
LLCOM is a cross-platform serial port debugging tool with Lua scripts.

%prep
# Prebuilt .NET publish payload is staged under %{_sourcedir}/llcom.

%build
# Prebuilt binary; no compilation required.

%install
rm -rf "%{buildroot}"
install -Dm755 "%{_sourcedir}/llcom-wrapper" "%{buildroot}/usr/bin/llcom"
install -d "%{buildroot}/usr/lib"
cp -a "%{_sourcedir}/llcom" "%{buildroot}/usr/lib/llcom"
chmod 755 "%{buildroot}/usr/lib/llcom/llcom"
install -Dm644 "%{_sourcedir}/llcom/llcom.desktop" "%{buildroot}/usr/share/applications/llcom.desktop"
install -Dm644 "%{_sourcedir}/llcom/llcom.metainfo.xml" "%{buildroot}/usr/share/metainfo/llcom.metainfo.xml"
for size in 16 32 48 64 128; do
    install -Dm644 "%{_sourcedir}/llcom/icons/\${size}x\${size}.png" \\
      "%{buildroot}/usr/share/icons/hicolor/\${size}x\${size}/apps/llcom.png"
done
install -Dm644 "%{_sourcedir}/llcom/icons/llcom.png" \\
  "%{buildroot}/usr/share/icons/hicolor/256x256/apps/llcom.png"
find "%{buildroot}/usr/lib/llcom" -type d -exec chmod 755 {} +
find "%{buildroot}/usr/lib/llcom" -type f -exec chmod 644 {} +
chmod 755 "%{buildroot}/usr/lib/llcom/llcom"

%files
%defattr(-,root,root,-)
/usr/bin/llcom
/usr/lib/llcom
/usr/share/applications/llcom.desktop
%{_datadir}/icons/hicolor/*/apps/llcom.png
/usr/share/metainfo/llcom.metainfo.xml

%changelog
EOF

rpmbuild -bb --define "_topdir $RPM_TOP" "$RPM_TOP/SPECS/llcom.spec"
rm -f "$RPM_FILE"
cp "$RPM_TOP"/RPMS/*/*.rpm "$RPM_FILE"

echo "Package tar.gz: $TAR_FILE"
echo "Package deb:    $DEB_FILE"
echo "Package rpm:    $RPM_FILE"
