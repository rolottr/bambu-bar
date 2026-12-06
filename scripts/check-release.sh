#!/bin/zsh
# Pre-latest release guard for Bambu Bar (v3.1.2+ Polar-only Mac/Windows distribution):
# - Verifies the v<version> GitHub Release carries the 5 native Linux packages + SHA256SUMS
#   (unless NO_LINUX=1) and rainmeter-<ver>-source.zip (GPL-2.0 source offer).
# - Fails if any forbidden macOS zip, Windows installer, their .sha256 files, or appcast.xml
#   is attached to the GitHub Release (those belong exclusively on Polar / bambubar.app).
# - Verifies the live website feed (APPCAST_URL, default https://bambubar.app/appcast.xml;
#   skip with SKIP_APPCAST=1 before website deploy) is valid XML with signed macos,
#   windows-x64, and windows-arm64 items pointing to https://bambubar.app/api/updates/download.
#
# Usage:
#   scripts/check-release.sh v3.1.3                    check a release before marking it latest
#   scripts/check-release.sh                           check the release GitHub marks latest now
#   SKIP_APPCAST=1 scripts/check-release.sh v3.1.3     check GitHub Linux assets before website deploy
#   NO_LINUX=1 scripts/check-release.sh v3.1.3         skip Linux package checks
#   APPCAST_URL=https://... scripts/check-release.sh   override feed URL (e.g. staging)
set -euo pipefail

REPO=rolottr/bambu-bar
TAG=${1:-$(gh release view --repo "$REPO" --json tagName --jq .tagName)}
VERSION=${TAG#v}
APPCAST_URL=${APPCAST_URL:-https://bambubar.app/appcast.xml}
ASSETS=$(gh release view "$TAG" --repo "$REPO" --json assets --jq '.assets[].name')
problems=()

has() {
  print -r -- "$ASSETS" | grep -qx -- "$1" || problems+=("GitHub release $TAG is missing $1")
}

if [[ -z "${NO_LINUX:-}" ]]; then
  has "bambu-bar-gnome_${VERSION}-1_amd64.deb"
  has "bambu-bar-plasma_${VERSION}-1_amd64.deb"
  has "bambu-bar-bin-${VERSION}-1-x86_64.pkg.tar.zst"
  has "Bambu-Bar-${VERSION}-omarchy-x86_64.tar.zst"
  has "bambu-bar-bin-${VERSION}-1-aur.tar.gz"
  has "SHA256SUMS"
fi

if ! print -r -- "$ASSETS" | grep -qE '^rainmeter-.*-source\.zip$'; then
  problems+=("GitHub release $TAG is missing rainmeter-<ver>-source.zip (GPL-2.0 source offer)")
fi

# Guardrail: macOS/Windows prebuilt binaries, their checksums, and appcast.xml must never be attached to GitHub Releases.
while IFS= read -r asset; do
  [[ -n "$asset" ]] || continue
  case "$asset" in
    *-macos.zip|*-macos.zip.*|*-windows-*.exe|*-windows-*.exe.*|appcast.xml)
      problems+=("forbidden GitHub Release asset on $TAG: $asset (macOS/Windows binaries and appcast.xml are distributed exclusively via Polar and https://bambubar.app/appcast.xml)")
      ;;
  esac
done <<< "$ASSETS"

if [[ "${SKIP_APPCAST:-0}" != 1 ]]; then
  WORK=$(mktemp -d)
  trap 'rm -rf "$WORK"' EXIT
  if ! curl -fsSL "$APPCAST_URL" -o "$WORK/appcast.xml"; then
    problems+=("failed to fetch $APPCAST_URL")
  elif ! xmllint --noout "$WORK/appcast.xml" 2>/dev/null; then
    problems+=("$APPCAST_URL isn't well-formed XML")
  else
    # Items as "os<TAB>version<TAB>signed|unsigned<TAB>url": the Mac item has no sparkle:os (or "macos").
    ITEMS=$(python3 - "$WORK/appcast.xml" <<'PY'
import sys, xml.etree.ElementTree as ET
S = "{http://www.andymatuschak.org/xml-namespaces/sparkle}"
for item in ET.parse(sys.argv[1]).getroot().iter("item"):
    enc = item.find("enclosure")
    os_ = (enc.get(S + "os") if enc is not None else None) or "macos"
    ver = item.findtext(S + "shortVersionString") or ""
    sig = "signed" if enc is not None and enc.get(S + "edSignature") else "unsigned"
    url = enc.get("url") if enc is not None else ""
    print(f"{os_}\t{ver}\t{sig}\t{url}")
PY
)
    check_item() {
      local os=$1 expected_url=$2
      local line=$(print -r -- "$ITEMS" | awk -F'\t' -v o="$os" -v v="$VERSION" '$1 == o && $2 == v { print; exit }')
      if [[ -z "$line" ]]; then
        problems+=("$APPCAST_URL has no $os item for $VERSION")
      else
        local sig url
        sig=$(print -r -- "$line" | awk -F'\t' '{print $3}')
        url=$(print -r -- "$line" | awk -F'\t' '{print $4}')
        [[ "$sig" == "signed" ]] || problems+=("the $os item for $VERSION in $APPCAST_URL isn't EdDSA-signed")
        [[ "$url" == "$expected_url" ]] || problems+=("the $os item for $VERSION in $APPCAST_URL points at '$url' (expected '$expected_url')")
      fi
    }
    check_item macos "https://bambubar.app/api/updates/download?version=$VERSION"
    check_item windows-x64 "https://bambubar.app/api/updates/download?version=$VERSION&os=windows-x64"
    check_item windows-arm64 "https://bambubar.app/api/updates/download?version=$VERSION&os=windows-arm64"
  fi
fi

if (( ${#problems} )); then
  echo "$TAG failed release checks:" >&2
  printf '  - %s\n' "${problems[@]}" >&2
  exit 1
fi

if [[ "${SKIP_APPCAST:-0}" == 1 ]]; then
  echo "==> $TAG GitHub Release checks passed (Linux packages, Rainmeter source, zero forbidden Mac/Win/appcast assets; appcast check skipped)"
else
  echo "==> $TAG passed: GitHub Release has Linux packages + Rainmeter source with zero forbidden Mac/Win/appcast assets, and $APPCAST_URL has signed macOS, windows-x64, and windows-arm64 items"
fi
