#!/bin/bash
# Checks the Mac signing files, then sends the 8 signing secrets straight to
# GitHub. No secret value is printed or written anywhere else.
#
# Put these in one folder (default ~/LiveBackdropSigning):
#   cert.p12                  optional: without it, the script exports the Developer ID
#                             certificate and key from your login keychain itself
#   app.provisionprofile      Developer ID profile for io.github.gmoyle.livebackdrop
#   camera.provisionprofile   Developer ID profile for io.github.gmoyle.livebackdrop.camera
#   AuthKey_<KEYID>.p8        App Store Connect API key (Developer access) for notarising
#
# Then run it yourself in Terminal:
#   scripts/set-mac-secrets.sh [folder]
# DRY_RUN=1 checks everything and stops before sending anything.
set -euo pipefail

REPO="${REPO:-gmoyle/livebackdrop}"
TEAM_ID="${TEAM_ID:-85XT8FWW2B}"
APP_ID="${APP_ID:-io.github.gmoyle.livebackdrop}"
EXT_ID="${EXT_ID:-$APP_ID.camera}"
DIR="${1:-$HOME/LiveBackdropSigning}"

fail() { echo "✗ $*" >&2; exit 1; }
ok()   { echo "✓ $*"; }
warn() { echo "! $*"; }

tmp="$(mktemp -d)"
trap 'rm -rf "$tmp"; unset P12_PW' EXIT

# --- GitHub ------------------------------------------------------------------
command -v gh >/dev/null || fail "gh isn't installed (brew install gh)."
gh auth status >/dev/null 2>&1 || fail "gh isn't signed in. Run: gh auth login"
gh repo view "$REPO" >/dev/null 2>&1 || fail "Can't reach $REPO with your gh sign-in."
[[ -d "$DIR" ]] || fail "There's no folder $DIR."
ok "GitHub: $REPO"

# --- Certificate ---------------------------------------------------------------
P12="$DIR/cert.p12"

# Splits a PEM bundle into its blocks and copies out the certificate whose
# subject holds "Developer ID Application" and the team, and the key that matches it.
pick_identity() {   # all.pem out-cert.pem out-key.pem
  local all="$1" bdir="$tmp/blocks" b c k cpub
  rm -rf "$bdir"; mkdir -p "$bdir"
  awk -v d="$bdir" '/-----BEGIN /{n++; f=sprintf("%s/%03d.pem", d, n)} f{print > f} /-----END /{f=""}' "$all"
  for c in "$bdir"/*.pem; do
    grep -q 'BEGIN CERTIFICATE' "$c" || continue
    s="$(openssl x509 -noout -subject -in "$c" 2>/dev/null)" || continue
    [[ "$s" == *"Developer ID Application"* && "$s" == *"$TEAM_ID"* ]] || continue
    cpub="$(openssl x509 -noout -pubkey -in "$c" | openssl sha256)"
    for k in "$bdir"/*.pem; do
      grep -q 'PRIVATE KEY' "$k" || continue
      if [[ "$(openssl pkey -in "$k" -pubout 2>/dev/null | openssl sha256)" == "$cpub" ]]; then
        cp "$c" "$2"; cp "$k" "$3"; return 0
      fi
    done
  done
  return 1
}

if [[ -f "$P12" ]]; then
  read -r -s -p "Password you chose when exporting cert.p12: " P12_PW; echo
else
  echo "Exporting your Developer ID certificate and its key from the login keychain."
  echo "macOS will ask you to allow it, once for each certificate with a key in that keychain."
  allpw="$(openssl rand -hex 24)"
  ( umask 077
    security export -k "$HOME/Library/Keychains/login.keychain-db" -t identities -f pkcs12 -P "$allpw" -o "$tmp/all.p12" >/dev/null ) \
    || fail "The keychain export was cancelled or failed."
  ok=no
  for legacy in "" "-legacy"; do
    ALLPW="$allpw" openssl pkcs12 $legacy -in "$tmp/all.p12" -nodes -passin env:ALLPW -out "$tmp/all.pem" 2>/dev/null && { ok=yes; break; }
  done
  [[ $ok == yes ]] || fail "Couldn't read the keychain export."
  pick_identity "$tmp/all.pem" "$tmp/cert.pem" "$tmp/key.pem" \
    || fail "No Developer ID Application certificate with its key for team $TEAM_ID in the login keychain."
  P12_PW="$(openssl rand -base64 24)"
  export P12_PW
  P12="$tmp/cert.p12"   # its random password lives only in this run, so the file does too
  # 3DES/SHA-1 so `security import` on the CI Mac can read it.
  ( umask 077
    openssl pkcs12 -export -inkey "$tmp/key.pem" -in "$tmp/cert.pem" -out "$P12" -passout env:P12_PW \
      -certpbe PBE-SHA1-3DES -keypbe PBE-SHA1-3DES -macalg sha1 2>/dev/null ) \
    || fail "Couldn't make cert.p12."
  rm -f "$tmp/all.p12" "$tmp/all.pem" "$tmp/key.pem"; rm -rf "$tmp/blocks"
  ok "Exported only the Developer ID certificate and its key, with a new random password"
fi
export P12_PW

cert_pem=""; keys=0
for legacy in "" "-legacy"; do   # OpenSSL 3 needs -legacy for some Keychain exports
  if cert_pem="$(openssl pkcs12 $legacy -in "$P12" -nokeys -clcerts -passin env:P12_PW 2>/dev/null)" && [[ -n "$cert_pem" ]]; then
    # Counts the private keys without showing them.
    keys="$(openssl pkcs12 $legacy -in "$P12" -nocerts -nodes -passin env:P12_PW 2>/dev/null | grep -c 'BEGIN.*PRIVATE KEY' || true)"
    break
  fi
  cert_pem=""
done
[[ -n "$cert_pem" ]] || fail "cert.p12 wouldn't open: wrong password, or not a .p12 file."
[[ "$keys" -ge 1 ]] || fail "cert.p12 has no private key. Export it from My Certificates (with its key), not from Certificates."

subject="$(openssl x509 -noout -subject <<<"$cert_pem")"
[[ "$subject" == *"Developer ID Application"* ]] || fail "cert.p12 isn't a Developer ID Application certificate ($subject)."
[[ "$subject" == *"$TEAM_ID"* ]] || fail "cert.p12 isn't for team $TEAM_ID ($subject)."
expires="$(openssl x509 -noout -enddate <<<"$cert_pem" | cut -d= -f2)"
if ! openssl x509 -noout -checkend $((60*24*3600)) <<<"$cert_pem" >/dev/null; then
  openssl x509 -noout -checkend 0 <<<"$cert_pem" >/dev/null || fail "The certificate expired on $expires."
  warn "The certificate expires on $expires. Renew it soon, then run this again."
fi
cert_der="$(openssl x509 -outform DER <<<"$cert_pem" | base64)"
ok "Certificate: ${subject#*CN=} … expires $expires"

# --- Profiles --------------------------------------------------------------------
check_profile() {   # file bundle-id needs-system-extension
  local f="$1" id="$2" sysext="$3" p="$tmp/$(basename "$1").plist" got i c match=no
  [[ -f "$f" ]] || fail "No $f (the Developer ID profile for $id)."
  # openssl, not `security cms -D`, which adds the profile's certificates to the login keychain.
  openssl cms -verify -noverify -inform DER -in "$f" -out "$p" 2>/dev/null \
    || openssl smime -verify -noverify -inform DER -in "$f" -out "$p" 2>/dev/null \
    || fail "$(basename "$f") isn't a provisioning profile."
  got="$(/usr/libexec/PlistBuddy -c 'Print :Entitlements:com.apple.application-identifier' "$p" 2>/dev/null || true)"
  [[ "$got" == "$TEAM_ID.$id" ]] || fail "$(basename "$f") is for '$got', not $TEAM_ID.$id."
  if [[ "$sysext" == yes ]]; then
    [[ "$(/usr/libexec/PlistBuddy -c 'Print :Entitlements:com.apple.developer.system-extension.install' "$p" 2>/dev/null || true)" == true ]] \
      || fail "$(basename "$f") doesn't allow installing a system extension. Turn on System Extension for $id, then make the profile again."
  fi
  if [[ "$(/usr/libexec/PlistBuddy -c 'Print :ProvisionsAllDevices' "$p" 2>/dev/null || true)" != true ]]; then
    warn "$(basename "$f") isn't a Developer ID profile (it lists devices). Make it under Distribution › Developer ID."
  fi
  i=0
  while c="$(plutil -extract "DeveloperCertificates.$i" raw -o - "$p" 2>/dev/null)"; do
    [[ "$(tr -d '\n' <<<"$c")" == "$(tr -d '\n' <<<"$cert_der")" ]] && match=yes
    i=$((i + 1))
  done
  [[ "$match" == yes ]] || warn "$(basename "$f") may not include the certificate in cert.p12. If signing fails, make the profile again with that certificate."
  ok "Profile: $(basename "$f") for $id, expires $(/usr/libexec/PlistBuddy -c 'Print :ExpirationDate' "$p")"
}
APP_PROFILE="$DIR/app.provisionprofile"
EXT_PROFILE="$DIR/camera.provisionprofile"
check_profile "$APP_PROFILE" "$APP_ID" yes
check_profile "$EXT_PROFILE" "$EXT_ID" no

# --- Notary key ------------------------------------------------------------------
shopt -s nullglob
p8s=("$DIR"/AuthKey_*.p8)
shopt -u nullglob
[[ ${#p8s[@]} -eq 1 ]] || fail "Put exactly one AuthKey_<KEYID>.p8 in $DIR (found ${#p8s[@]})."
P8="${p8s[0]}"
KEY_ID="$(basename "$P8" .p8)"; KEY_ID="${KEY_ID#AuthKey_}"
[[ "$(grep -c 'BEGIN PRIVATE KEY' "$P8" || true)" -eq 1 ]] || fail "$(basename "$P8") isn't an API key file."
read -r -p "Issuer ID (App Store Connect › Users and Access › Integrations, above the keys): " ISSUER
ISSUER="$(tr -d '[:space:]' <<<"$ISSUER")"
[[ "$ISSUER" =~ ^[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}$ ]] || fail "That doesn't look like an Issuer ID (it's a UUID like 69a6de7e-…)."
ok "Notary key: $KEY_ID, issuer $ISSUER"

# --- Send ------------------------------------------------------------------------
echo
echo "Ready to set 8 secrets on $REPO."
echo "After this, every push builds a signed, notarised Mac app."
if [[ "${DRY_RUN:-}" == 1 ]]; then echo "DRY_RUN=1: nothing sent."; exit 0; fi
read -r -p "Send them? [y/N] " yn
[[ "$yn" == [yY]* ]] || { echo "Nothing sent."; exit 0; }

set_secret() { gh secret set "$1" --repo "$REPO" >/dev/null && ok "Set $1"; }
printf '%s' "$TEAM_ID"   | set_secret APPLE_TEAM_ID
base64 -i "$APP_PROFILE" | set_secret MAC_APP_PROFILE
base64 -i "$EXT_PROFILE" | set_secret MAC_EXT_PROFILE
base64 -i "$P8"          | set_secret NOTARY_KEY
printf '%s' "$KEY_ID"    | set_secret NOTARY_KEY_ID
printf '%s' "$ISSUER"    | set_secret NOTARY_ISSUER
printf '%s' "$P12_PW"    | set_secret MAC_CERT_PASSWORD
base64 -i "$P12"         | set_secret MAC_CERT_P12   # last: this one turns signing on

echo
gh secret list --repo "$REPO"
echo
echo "Done. The .p8 (and cert.p12, if you made one) are copies of private keys: delete them from $DIR."
