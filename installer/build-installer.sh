#!/usr/bin/env bash
# 构建 Windows 安装包（Inno Setup 6）
#
# 用法：
#   bash installer/build-installer.sh [dist目录] [版本号]
#
#   dist目录  默认为 dist/ 下最新的时间戳目录（publish.sh 的产物）
#   版本号    默认为 1.0.0，会写进安装包文件名与「应用和功能」列表
#
# ISCC 默认 D:/软件/InnoSetup/ISCC.exe，可用环境变量 ISCC 覆盖。
set -euo pipefail

cd "$(dirname "$0")/.."

ISCC="${ISCC:-D:/软件/InnoSetup/ISCC.exe}"
if [ ! -f "$ISCC" ]; then
  echo "找不到 ISCC.exe：$ISCC" >&2
  echo "请先安装 Inno Setup 6，或用环境变量 ISCC 指定路径。" >&2
  exit 1
fi

DIST_DIR="${1:-}"
if [ -z "$DIST_DIR" ]; then
  DIST_DIR="$(ls -d dist/2* 2>/dev/null | sort | tail -n 1)"
fi

if [ -z "$DIST_DIR" ] || [ ! -f "$DIST_DIR/Lanhang.Desktop.exe" ]; then
  echo "发布目录无效：${DIST_DIR:-<空>}（先跑 publish.sh）" >&2
  exit 1
fi

DEFAULT_VERSION="$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' Directory.Build.props 2>/dev/null | head -n 1)"
VERSION="${2:-${DEFAULT_VERSION:-1.2.0}}"

# Inno 的 #define 相对 .iss 所在目录解析，这里统一传绝对路径
DIST_ABS="$(cd "$DIST_DIR" && pwd -W 2>/dev/null || pwd)"
OUT_ABS="$(pwd -W 2>/dev/null || pwd)/dist"

echo "== 打包：$DIST_ABS"
echo "== 版本：$VERSION"

# MSYS_NO_PATHCONV=1：阻止 Git Bash 把 /D... 参数当路径改写，否则 ISCC 会报
# 「You may not specify more than one script filename」
MSYS_NO_PATHCONV=1 "$ISCC" "installer/lanhang-lite.iss" \
  "/DMyDistDir=$DIST_ABS" \
  "/DMyAppVersion=$VERSION" \
  "/DMyOutputDir=$OUT_ABS" \
  | tail -n 5

echo
echo "产物：dist/LanhangLite-Setup-$VERSION.exe"
