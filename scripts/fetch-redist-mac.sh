#!/usr/bin/env bash
# Fetches the tools bundled into the Mac app, into redist-mac/:
#   go2rtc  - Wyze streaming (MIT, github.com/AlexxIT/go2rtc), checked against GitHub's SHA-256
#   ffmpeg  - video decoding (GPL, static arm64 build from ffmpeg.martin-riedl.de), checked against its published SHA-256
set -euo pipefail
GO2RTC_VERSION="${GO2RTC_VERSION:-v1.11.0}"
ROOT="$(cd "$(dirname "$0")/.." && pwd)"
OUT="$ROOT/redist-mac"
WORK="$(mktemp -d)"
trap 'rm -rf "$WORK"' EXIT
mkdir -p "$OUT"

auth=()
[[ -n "${GITHUB_TOKEN:-}" ]] && auth=(-H "Authorization: Bearer $GITHUB_TOKEN")

# --- go2rtc -------------------------------------------------------------------
release="$(curl -fsSL "${auth[@]}" "https://api.github.com/repos/AlexxIT/go2rtc/releases/tags/$GO2RTC_VERSION")"
read -r url digest < <(python3 -c '
import json,sys
r=json.load(sys.stdin)
a=[a for a in r["assets"] if a["name"]=="go2rtc_mac_arm64.zip"]
if not a: sys.exit("go2rtc_mac_arm64.zip not found")
d=a[0].get("digest") or ""
if not d.startswith("sha256:"): sys.exit("GitHub reports no SHA-256 digest for go2rtc_mac_arm64.zip")
print(a[0]["browser_download_url"], d[7:])' <<<"$release")
curl -fsSL -o "$WORK/go2rtc.zip" "$url"
echo "$digest  $WORK/go2rtc.zip" | shasum -a 256 -c -
unzip -q -o "$WORK/go2rtc.zip" -d "$WORK/go2rtc"
find "$WORK/go2rtc" -type f -name 'go2rtc*' ! -name '*.zip' -exec cp {} "$OUT/go2rtc" \; -quit
chmod +x "$OUT/go2rtc"

# --- ffmpeg -------------------------------------------------------------------
FF="https://ffmpeg.martin-riedl.de/redirect/latest/macos/arm64/release/ffmpeg.zip"
curl -fsSL -o "$WORK/ffmpeg.zip" "$FF"
expected="$(curl -fsSL "$FF.sha256" | awk '{print $1}')"
[[ "$expected" =~ ^[0-9a-f]{64}$ ]] || { echo "No SHA-256 published for ffmpeg" >&2; exit 1; }
echo "$expected  $WORK/ffmpeg.zip" | shasum -a 256 -c -
unzip -q -o "$WORK/ffmpeg.zip" -d "$WORK/ffmpeg"
find "$WORK/ffmpeg" -type f -name ffmpeg -exec cp {} "$OUT/ffmpeg" \; -quit
chmod +x "$OUT/ffmpeg"
file "$OUT/ffmpeg" "$OUT/go2rtc"
"$OUT/ffmpeg" -hide_banner -version | head -1
