#!/usr/bin/env bash
# Fetches the tools bundled into the Mac app, into redist-mac/:
#   go2rtc  - Wyze streaming (MIT, github.com/AlexxIT/go2rtc), checked against GitHub's SHA-256
#   ffmpeg  - video decoding (GPL, static arm64 build from ffmpeg.martin-riedl.de), checked against its published SHA-256
#   gwell-proxy - Wyze Cam OG / Window Cam streaming (AGPL-3.0, github.com/IDisposable/docker-wyze-bridge),
#             built with Go from a pinned commit (git checks the commit's hash). Needs Go 1.27.
set -euo pipefail
GO2RTC_VERSION="${GO2RTC_VERSION:-v1.11.0}"
GWELL_REPO="https://github.com/IDisposable/docker-wyze-bridge"
GWELL_COMMIT="${GWELL_COMMIT:-0228bba721bc2c6ce1a7d3710408109425ce2ac5}"
ROOT="$(cd "$(dirname "$0")/.." && pwd)"
OUT="$ROOT/redist-mac"
WORK="$(mktemp -d)"
trap 'rm -rf "$WORK"' EXIT
mkdir -p "$OUT"

auth=()
[[ -n "${GITHUB_TOKEN:-}" ]] && auth=(-H "Authorization: Bearer $GITHUB_TOKEN")

# --- go2rtc -------------------------------------------------------------------
release="$(curl -fsSL "${auth[@]}" "https://api.github.com/repos/AlexxIT/go2rtc/releases/tags/$GO2RTC_VERSION")"
read -r name url digest < <(python3 -c '
import json,re,sys
r=json.load(sys.stdin)
names=[a["name"] for a in r["assets"]]
a=[a for a in r["assets"] if re.search(r"(mac|darwin|osx).*arm64", a["name"], re.I)]
if not a: sys.exit("No Apple Silicon go2rtc in this release; assets: " + ", ".join(names))
d=a[0].get("digest") or ""
if not d.startswith("sha256:"): sys.exit("GitHub reports no SHA-256 digest for " + a[0]["name"])
print(a[0]["name"], a[0]["browser_download_url"], d[7:])' <<<"$release")
echo "go2rtc: $name"
curl -fsSL -o "$WORK/go2rtc.dl" "$url"
echo "$digest  $WORK/go2rtc.dl" | shasum -a 256 -c -
mkdir -p "$WORK/go2rtc"
case "$name" in
  *.zip) unzip -q -o "$WORK/go2rtc.dl" -d "$WORK/go2rtc" ;;
  *.tar.gz|*.tgz) tar -xzf "$WORK/go2rtc.dl" -C "$WORK/go2rtc" ;;
  *) cp "$WORK/go2rtc.dl" "$WORK/go2rtc/go2rtc" ;;
esac
find "$WORK/go2rtc" -type f -name 'go2rtc*' -exec cp {} "$OUT/go2rtc" \; -quit
chmod +x "$OUT/go2rtc"

# --- ffmpeg -------------------------------------------------------------------
FF="${FFMPEG_URL:-https://ffmpeg.martin-riedl.de/redirect/latest/macos/arm64/release/ffmpeg.zip}"
echo "ffmpeg: $FF"
final="$(curl -fsSL -o "$WORK/ffmpeg.zip" -w '%{url_effective}' "$FF")" || { echo "Couldn't download $FF" >&2; exit 1; }
echo "ffmpeg resolved to: $final"
expected=""
for sum in "$final.sha256" "$final.sha256sum" "${final%.zip}.sha256" "$FF.sha256" "$(dirname "$final")/checksums.sha256"; do
  if text="$(curl -fsSL "$sum" 2>/dev/null)"; then
    expected="$(awk '{print tolower($1)}' <<<"$text" | head -1)"
    echo "checksum from $sum"
    break
  fi
done
[[ "$expected" =~ ^[0-9a-f]{64}$ ]] || { echo "No SHA-256 found next to $final" >&2; shasum -a 256 "$WORK/ffmpeg.zip" >&2; exit 1; }
echo "$expected  $WORK/ffmpeg.zip" | shasum -a 256 -c -
unzip -q -o "$WORK/ffmpeg.zip" -d "$WORK/ffmpeg"
find "$WORK/ffmpeg" -type f -name ffmpeg -exec cp {} "$OUT/ffmpeg" \; -quit
chmod +x "$OUT/ffmpeg"
# --- gwell-proxy --------------------------------------------------------------
echo "gwell-proxy: $GWELL_COMMIT"
git init -q "$WORK/gwell"
git -C "$WORK/gwell" fetch -q --depth 1 "$GWELL_REPO" "$GWELL_COMMIT"
git -C "$WORK/gwell" -c advice.detachedHead=false checkout -q FETCH_HEAD
[[ "$(git -C "$WORK/gwell" rev-parse HEAD)" == "$GWELL_COMMIT" ]] || { echo "gwell-proxy: wrong commit" >&2; exit 1; }
(cd "$WORK/gwell" && CGO_ENABLED=0 GOOS=darwin GOARCH=arm64 go build -trimpath -ldflags "-s -w" -o "$OUT/gwell-proxy" ./cmd/gwell-proxy)

file "$OUT/ffmpeg" "$OUT/go2rtc" "$OUT/gwell-proxy"
"$OUT/ffmpeg" -hide_banner -version | head -1
