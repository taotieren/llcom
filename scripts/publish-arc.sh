#!/usr/bin/env bash
set -euo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
PROJECT="$ROOT/llcom.Arc/llcom.Arc.csproj"
OUT_DIR="${1:-$ROOT/dist/llcom}"

RID="${RID:-}"
if [[ -z "$RID" ]]; then
  case "$(uname -s)" in
    Linux)
      case "$(uname -m)" in
        aarch64|arm64) RID="linux-arm64" ;;
        *) RID="linux-x64" ;;
      esac
      ;;
    Darwin)
      case "$(uname -m)" in
        arm64) RID="osx-arm64" ;;
        *) RID="osx-x64" ;;
      esac
      ;;
    # Windows 下默认 win-x64；win-arm64 由 RID 环境变量显式指定（支持交叉发布）。
    MINGW*|MSYS*|CYGWIN*) RID="win-x64" ;;
    *) echo "Unsupported OS; set RID explicitly" >&2; exit 1 ;;
  esac
fi
case "$RID" in
  linux-x64|linux-arm64|osx-arm64|osx-x64|win-x64|win-arm64) ;;
  *) echo "Unsupported RID: $RID (expected linux-x64|linux-arm64|osx-arm64|osx-x64|win-x64|win-arm64)" >&2; exit 1 ;;
esac

# ZIP_NAME 仅允许简单文件名，避免路径分隔符造成路径穿越；留空则使用默认包名。
if [[ -n "${ZIP_NAME:-}" ]]; then
  if [[ "$ZIP_NAME" == */* || "$ZIP_NAME" == *\\* || "$ZIP_NAME" == "." || "$ZIP_NAME" == ".." || ! "$ZIP_NAME" =~ ^[A-Za-z0-9._-]+$ ]]; then
    echo "Invalid ZIP_NAME: $ZIP_NAME (only a simple file name is allowed, no path separators)" >&2
    exit 1
  fi
fi

rm -rf "$OUT_DIR"
mkdir -p "$OUT_DIR"

# 优先尊重已导出的 DOTNET_HOST / DOTNET_ROOT；所有候选宿主统一校验 .NET 11 运行库与 SDK，
# 避免选到仅有旧版运行库的 dotnet（对齐 README 中系统 dotnet 缺 .NET 11 时的用法）。
dotnet_supports_net11() {
  local candidate="$1"
  [[ -n "$candidate" && -x "$candidate" ]] || return 1
  "$candidate" --list-runtimes 2>/dev/null | grep -q 'Microsoft.NETCore.App 11\.' &&
    "$candidate" --list-sdks 2>/dev/null | grep -q '^11\.'
}

DOTNET_BIN=""
DOTNET_CANDIDATES=(
  "${DOTNET_HOST:-}"
  "${DOTNET_ROOT:+$DOTNET_ROOT/dotnet}"
  "/usr/share/dotnet/dotnet"
  "$HOME/.dotnet/dotnet"
  "$(command -v dotnet || true)"
)
for candidate in "${DOTNET_CANDIDATES[@]}"; do
  if [[ -z "$candidate" ]]; then
    continue
  fi
  resolved="$candidate"
  if [[ ! -x "$resolved" ]] && command -v "$resolved" >/dev/null 2>&1; then
    resolved="$(command -v "$resolved")"
  fi
  if dotnet_supports_net11 "$resolved"; then
    DOTNET_BIN="$resolved"
    break
  fi
done
if [[ -z "$DOTNET_BIN" ]]; then
  echo "No dotnet host with .NET 11 runtime and SDK found (set DOTNET_HOST or DOTNET_ROOT)" >&2
  exit 1
fi
DOTNET_HOST_DIR="$(dirname "$DOTNET_BIN")"
if [[ "$DOTNET_HOST_DIR" == "/usr/bin" || "$DOTNET_HOST_DIR" == "/usr/local/bin" ]]; then
  unset DOTNET_ROOT
else
  export DOTNET_ROOT="$DOTNET_HOST_DIR"
fi

# macOS .app 签名封印要求 liblua54.dylib / libusb-1.0.dylib 作为显式 Mach-O 文件落在发布目录内；
# 单文件自解压会把它们释放到 $HOME/.net（签名封印之外），启用 Hardened Runtime 后无法通过 library validation。
# 因此仅 osx-* 使用非单文件发布，其它 RID 维持原有单文件策略。
PUBLISH_PROPS=(-p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true)
case "$RID" in
  osx-*) PUBLISH_PROPS=(-p:PublishSingleFile=false) ;;
esac

"$DOTNET_BIN" publish "$PROJECT" \
  -c Release \
  -r "$RID" \
  --self-contained false \
  "${PUBLISH_PROPS[@]}" \
  -p:DebugType=None \
  -p:DebugSymbols=false \
  -o "$OUT_DIR"

BIN="$OUT_DIR/llcom"
[[ -f "$BIN" ]] || BIN="$OUT_DIR/llcom.exe"
chmod +x "$BIN"

# 对齐旧版 build.yml 的 Clean build output：仅删除发布目录根层的调试/配置文件，
# 不影响 core_script/、Languages/、user_script_*/ 等外置资源目录与必需资源。
find "$OUT_DIR" -maxdepth 1 -type f \( -name '*.xml' -o -name '*.pdb' -o -name '*.config' \) -delete

# 上述清理会同时匹配随发布资源落地的 llcom.metainfo.xml；从源资源还原后继续校验。
cp -f "$ROOT/llcom.Arc/Assets/Packaging/llcom.metainfo.xml" "$OUT_DIR/llcom.metainfo.xml"

# 基于本机 NuGet 缓存的 .nuspec 生成第三方许可清单，覆盖直接 PackageReference
# 与 project.assets.json 中解析出的全部传递依赖，随 zip/tar.gz/deb/rpm/dmg/pkg 分发。
NUGET_CACHE="${NUGET_PACKAGES:-$HOME/.nuget/packages}"
ASSETS_JSON="$ROOT/llcom.Arc/obj/project.assets.json"
NOTICES="$OUT_DIR/THIRD-PARTY-NOTICES.txt"
{
  echo "LLCOM THIRD-PARTY NOTICES"
  echo "========================="
  echo "Generated from local NuGet .nuspec metadata (cache: $NUGET_CACHE)."
  echo "LLCOM itself: Apache-2.0 AND MPL-2.0 (see LICENSE)."
  echo "Entries cover direct PackageReferences and transitive packages resolved in obj/project.assets.json."
  echo "'Unspecified in .nuspec' means the package metadata declares no SPDX license;"
  echo "consult the listed License URL / Project URL for its terms."
  echo ""
} > "$NOTICES"

{
  awk -F'"' '/<PackageReference Include=/{print $2 "/" $4}' "$PROJECT"
  if [[ -f "$ASSETS_JSON" ]]; then
    awk '/^      "[^"]+\/[^"]+": \{/ {
      sub(/^      "/, "")
      sub(/": \{.*$/, "")
      print
    }' "$ASSETS_JSON"
  fi
} | sort -fu | while IFS='/' read -r PKG_ID PKG_VER; do
  [[ -n "${PKG_ID:-}" && -n "${PKG_VER:-}" ]] || continue
  PKG_ID_LC="$(printf '%s' "$PKG_ID" | tr '[:upper:]' '[:lower:]')"
  PKG_VER_LC="$(printf '%s' "$PKG_VER" | tr '[:upper:]' '[:lower:]')"
  PKG_DIR="$NUGET_CACHE/$PKG_ID_LC/$PKG_VER_LC"
  NUSPEC="$PKG_DIR/$PKG_ID_LC.nuspec"
  SPDX=""
  COPYRIGHT=""
  PROJECT_URL=""
  LICENSE_URL=""
  AUTHORS=""
  if [[ -f "$NUSPEC" ]]; then
    IFS=$'\037' read -r SPDX COPYRIGHT PROJECT_URL LICENSE_URL AUTHORS < <(
      awk '
        function clean(s) {
          gsub(/\r/, "", s)
          gsub(/&amp;/, "\\&", s)
          gsub(/&lt;/, "<", s)
          gsub(/&gt;/, ">", s)
          gsub(/&quot;/, "\"", s)
          gsub(/&apos;/, "\x27", s)
          return s
        }
        function gettag(line, name,    body) {
          if (match(line, "<" name "[^>]*>")) {
            body = substr(line, RSTART + RLENGTH)
            if (match(body, "</" name ">"))
              return clean(substr(body, 1, RSTART - 1))
          }
          return ""
        }
        /<license[^>]*>/ {
          if (spdx == "" && $0 ~ /type="expression"/) spdx = gettag($0, "license")
        }
        /<licenseUrl>/ { if (license_url == "") license_url = gettag($0, "licenseUrl") }
        /<projectUrl>/ { if (project_url == "") project_url = gettag($0, "projectUrl") }
        /<copyright>/ { if (copyright == "") copyright = gettag($0, "copyright") }
        /<authors>/ { if (authors == "") authors = gettag($0, "authors") }
        END { printf "%s\037%s\037%s\037%s\037%s\n", spdx, copyright, project_url, license_url, authors }
      ' "$NUSPEC"
    )
    if [[ -z "$SPDX" && -n "$LICENSE_URL" ]]; then
      case "$LICENSE_URL" in
        *licenses.nuget.org/*) SPDX="${LICENSE_URL##*licenses.nuget.org/}" ;;
      esac
    fi
    # 少数旧包仅提供 licenseUrl 或随包 LICENSE 文件；从本机包内 LICENSE 文本推断 SPDX。
    if [[ -z "$SPDX" ]]; then
      LICENSE_FILE="$(find "$PKG_DIR" -maxdepth 1 -type f -iname 'license*' -print -quit 2>/dev/null || true)"
      if [[ -n "$LICENSE_FILE" ]]; then
        if grep -qi 'Apache License' "$LICENSE_FILE"; then
          SPDX="Apache-2.0"
        elif grep -qi 'Permission is hereby granted, free of charge' "$LICENSE_FILE"; then
          SPDX="MIT"
        fi
      fi
    fi
  fi
  [[ -n "$SPDX" ]] || SPDX="Unspecified in .nuspec"
  printf 'Component: %s %s\nSPDX-License: %s\nCopyright: %s\nProject URL: %s\nLicense URL: %s\n\n' \
    "$PKG_ID" "$PKG_VER" "$SPDX" "${COPYRIGHT:-${AUTHORS:--}}" "${PROJECT_URL:--}" "${LICENSE_URL:--}"
done >> "$NOTICES"

# 校验外置资源全部落地，缺任一文件即报错退出，避免产出不可运行的发布目录。
REQUIRED_ASSETS=(
  "core_script/head.lua" "core_script/JSON.lua" "core_script/log.lua"
  "core_script/strings.lua" "core_script/sys.lua"
  "user_script_run/循环发送快捷发送区数据.lua" "user_script_run/AT控制TCP连接-快发模式.lua"
  "user_script_run/AT控制TCP连接-慢发模式.lua" "user_script_run/channel-demo.lua"
  "user_script_run/example.lua"
  "user_script_send_convert/16进制数据.lua" "user_script_send_convert/加上换行回车.lua"
  "user_script_send_convert/解析换行回车的转义字符.lua" "user_script_send_convert/checksum.lua"
  "user_script_send_convert/default.lua" "user_script_send_convert/GPS NMEA.lua"
  "user_script_recv_convert/绘制曲线-多条.lua" "user_script_recv_convert/绘制曲线-解析结构体.lua"
  "user_script_recv_convert/绘制曲线.lua" "user_script_recv_convert/default.lua"
  "Languages/en-US.json" "Languages/zh-CN.json"
  "LICENSE" "THIRD-PARTY-NOTICES.txt" "反馈网址.txt"
  "llcom.desktop" "llcom.metainfo.xml"
  "icons/llcom.ico" "icons/llcom.icns" "icons/llcom.png"
  "icons/16x16.png" "icons/32x32.png" "icons/48x48.png"
  "icons/64x64.png" "icons/128x128.png"
)
MISSING=0
for REL in "${REQUIRED_ASSETS[@]}"; do
  if [[ ! -f "$OUT_DIR/$REL" ]]; then
    echo "Missing required external asset: $REL" >&2
    MISSING=1
  fi
done
# macOS 非单文件发布必须显式输出原生 Mach-O 库，供 package-arc-macos.sh 放入 Contents/MacOS 并签名。
case "$RID" in
  osx-*)
    for DYLIB in "liblua54.dylib" "libusb-1.0.dylib" "libSystem.IO.Ports.Native.dylib"; do
      if [[ ! -f "$OUT_DIR/$DYLIB" ]]; then
        echo "Missing required macOS native library: $DYLIB" >&2
        MISSING=1
      fi
    done
    ;;
esac
if (( MISSING != 0 )); then
  echo "Publish verification failed: external assets are incomplete in $OUT_DIR" >&2
  exit 1
fi

# 发布目录不得包含 --check/运行期生成的用户配置，避免 settings.json* 随
# zip/tar.gz/deb/rpm/dmg/pkg 一起分发（CI 以 LLCOM_PROFILE_PATH 隔离 --check）。
if compgen -G "$OUT_DIR/settings.json*" >/dev/null; then
  echo "Publish directory contains runtime settings.json* (run --check with LLCOM_PROFILE_PATH): $OUT_DIR" >&2
  exit 1
fi

# 按 RID 过滤无关平台元数据；仅作用于临时归档视图，不改动 dist/llcom 的发布校验布局。
ZIP_VIEW="$(mktemp -d)"
trap 'rm -rf "$ZIP_VIEW"' EXIT
cp -a "$OUT_DIR/." "$ZIP_VIEW/"
case "$RID" in
  win-*)
    rm -f "$ZIP_VIEW/llcom.desktop" "$ZIP_VIEW/llcom.metainfo.xml" "$ZIP_VIEW/icons/llcom.icns" "$ZIP_VIEW/llcom" \
      "$ZIP_VIEW/liblua54.dylib" "$ZIP_VIEW/libusb-1.0.dylib" "$ZIP_VIEW/libSystem.IO.Ports.Native.dylib"
    ;;
  linux-*)
    rm -f "$ZIP_VIEW/icons/llcom.icns" "$ZIP_VIEW/llcom.exe" \
      "$ZIP_VIEW/liblua54.dylib" "$ZIP_VIEW/libusb-1.0.dylib" "$ZIP_VIEW/libSystem.IO.Ports.Native.dylib"
    ;;
  osx-*)
    rm -f "$ZIP_VIEW/llcom.desktop" "$ZIP_VIEW/llcom.metainfo.xml" \
      "$ZIP_VIEW/icons/llcom.ico" "$ZIP_VIEW/llcom.exe"
    ;;
esac

# 对齐旧版 build.yml 的 Package zip for release（temp/llcom.zip），
# 使用独立文件名避免与旧版 ZIP 冲突；压缩包根目录直接为发布目录内容。
ZIP_DIR="$ROOT/temp"
ZIP_FILE="$ZIP_DIR/${ZIP_NAME:-llcom_arc.zip}"
mkdir -p "$ZIP_DIR"
rm -f "$ZIP_FILE"
PUBLISH_OUT_DIR="$OUT_DIR"
OUT_DIR="$ZIP_VIEW"
case "$(uname -s)" in
  MINGW*|MSYS*|CYGWIN*)
    # Windows Git Bash 下 zip 不一定可用，python3 也可能是 WindowsApps 占位符；
    # 统一通过 PowerShell Compress-Archive 打包，保持压缩包根目录即发布内容。
    OUT_PS="$(cygpath -m "$OUT_DIR" 2>/dev/null || printf '%s' "$OUT_DIR")"
    ZIP_PS="$(cygpath -m "$ZIP_FILE" 2>/dev/null || printf '%s' "$ZIP_FILE")"
    LLCOM_ARCHIVE_SRC="$OUT_PS" LLCOM_ARCHIVE_ZIP="$ZIP_PS" \
      powershell -NoProfile -Command "Compress-Archive -Path (Get-ChildItem -LiteralPath \$env:LLCOM_ARCHIVE_SRC -Force | ForEach-Object FullName) -DestinationPath \$env:LLCOM_ARCHIVE_ZIP -Force"
    ;;
  *)
    if command -v zip >/dev/null 2>&1; then
      (cd "$OUT_DIR" && zip -q -r "$ZIP_FILE" .)
    else
      python3 - "$OUT_DIR" "$ZIP_FILE" <<'PY'
import os
import sys
import zipfile

out_dir, zip_file = sys.argv[1], sys.argv[2]
with zipfile.ZipFile(zip_file, "w", zipfile.ZIP_DEFLATED) as archive:
    for current, _, names in os.walk(out_dir):
        for name in names:
            full = os.path.join(current, name)
            archive.write(full, os.path.relpath(full, out_dir))
PY
    fi
    ;;
esac
OUT_DIR="$PUBLISH_OUT_DIR"

echo "Target RID: $RID"
echo "Published executable: $BIN"
echo "External assets:      $OUT_DIR (Lua scripts, languages, LICENSE, THIRD-PARTY-NOTICES.txt)"
echo "Package zip:          $ZIP_FILE"
