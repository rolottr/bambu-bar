#!/bin/zsh
# Generates Windows Sparkle EdDSA release metadata (build/Bambu-Bar-$VERSION-windows.release.txt)
# and an optional local preview build/appcast.xml with https://bambubar.app/api/updates/download enclosures.
#
# Standing distribution policy (v3.1.2+):
# - macOS & Windows prebuilt binaries are distributed exclusively via Polar (https://bambubar.app/download).
# - The live Sparkle feed is served exclusively by https://bambubar.app/appcast.xml (from the website's
#   releases.ts) and downloads are served by https://bambubar.app/api/updates/download.
# - Never attach appcast.xml or macOS/Windows binaries to GitHub Releases.
#
# Usage:
#   scripts/appcast.sh                     uses version from build/App.noindex (or project.yml)
#   VERSION=3.1.3 scripts/appcast.sh       explicit version
#   NOTES=notes.md scripts/appcast.sh      release notes Markdown for local preview build/appcast.xml
#   DOWNLOAD_URL=http://...                override macOS enclosure URL in local preview build/appcast.xml
#   WINDOWS_DOWNLOAD_URL=http://...        override Windows base URL in local preview build/appcast.xml
#
# Windows: when build/Bambu-Bar-$VERSION-windows-x64.exe and -arm64.exe are present (downloaded from CI
# via scripts/windows-artifacts.sh), both are signed with the shared Sparkle EdDSA key in the login
# keychain and recorded in build/Bambu-Bar-$VERSION-windows.release.txt without needing a GitHub release.
# Both architectures must be present, or neither.
set -euo pipefail

if [[ -n "${UPLOAD:-}" && "${UPLOAD}" != "0" ]]; then
  echo "Refusing UPLOAD=1: appcast.xml is served exclusively by https://bambubar.app/appcast.xml and must never be attached to GitHub Releases." >&2
  exit 2
fi

ROOT=${0:A:h:h}
REPO=rolottr/bambu-bar

SPARKLE_BIN=""
for candidate in \
  "$ROOT/build/DerivedData.noindex/SourcePackages/artifacts/sparkle/Sparkle/bin" \
  "$ROOT/.build/artifacts/sparkle/Sparkle/bin"; do
  if [[ -x "$candidate/sign_update" ]]; then
    SPARKLE_BIN="$candidate"
    break
  fi
done
[[ -n "$SPARKLE_BIN" ]] || { echo "Sparkle's tools are missing: run scripts/build.sh first" >&2; exit 2; }

if [[ -z "${VERSION:-}" ]]; then
  APP_PLIST="$ROOT/build/App.noindex/Bambu Bar.app/Contents/Info.plist"
  if [[ -f "$APP_PLIST" ]]; then
    VERSION=$(plutil -extract CFBundleShortVersionString raw "$APP_PLIST")
  else
    VERSION=$(sed -nE 's/^[[:space:]]*MARKETING_VERSION:[[:space:]]*"?([0-9.]+)"?.*/\1/p' "$ROOT/project.yml" | head -1)
  fi
fi
[[ -n "${VERSION:-}" ]] || { echo "Could not determine VERSION (pass VERSION=X.Y.Z)" >&2; exit 2; }

xml_escape() {
  local s=$1
  s=${s//&/&amp;}
  s=${s//</&lt;}
  s=${s//>/&gt;}
  s=${s//\"/&quot;}
  print -r -- "$s"
}

ZIP="$ROOT/build/Bambu-Bar-$VERSION-macos.zip"
X64="$ROOT/build/Bambu-Bar-$VERSION-windows-x64.exe"
ARM64="$ROOT/build/Bambu-Bar-$VERSION-windows-arm64.exe"
HAS_WINDOWS=0

if [[ -f "$X64" || -f "$ARM64" ]]; then
  [[ -f "$X64" && -f "$ARM64" ]] || { echo "Only one Windows installer in build/: both ship, or neither" >&2; exit 2; }
  HAS_WINDOWS=1
fi

if [[ ! -f "$ZIP" && "$HAS_WINDOWS" -eq 0 ]]; then
  echo "Nothing to sign in build/: expected $ZIP and/or Windows installers for $VERSION" >&2
  exit 2
fi

mkdir -p "$ROOT/build"

# Sign Windows installers and write build/Bambu-Bar-$VERSION-windows.release.txt first
# (never requires gh release view or an existing GitHub release).
WINDOWS_RELEASE_TXT="$ROOT/build/Bambu-Bar-$VERSION-windows.release.txt"
typeset -A WIN_SIG WIN_URL
if (( HAS_WINDOWS )); then
  {
    echo "version: $VERSION"
    echo "feedURL: https://bambubar.app/appcast.xml"
  } > "$WINDOWS_RELEASE_TXT"
  for arch in x64 arm64; do
    EXE="$ROOT/build/Bambu-Bar-$VERSION-windows-$arch.exe"
    EXE_SIGNATURE=$("$SPARKLE_BIN/sign_update" "$EXE")
    EXE_ED_SIG=$("$SPARKLE_BIN/sign_update" -p "$EXE")
    "$SPARKLE_BIN/sign_update" --verify "$EXE" "$EXE_ED_SIG" \
      || { echo "Sparkle EdDSA signature verification failed for $EXE" >&2; exit 1; }
    EXE_SIZE=$(stat -f%z "$EXE")
    EXE_SHA256=$(shasum -a 256 "$EXE" | awk '{print $1}')
    WIN_DOWNLOAD_URL="https://bambubar.app/api/updates/download?version=$VERSION&os=windows-${arch}"
    cat >> "$WINDOWS_RELEASE_TXT" <<WINEOF
windows-${arch}.path: $EXE
windows-${arch}.sizeBytes: $EXE_SIZE
windows-${arch}.sha256: $EXE_SHA256
windows-${arch}.edSignature: $EXE_ED_SIG
windows-${arch}.downloadURL: $WIN_DOWNLOAD_URL
WINEOF
    WIN_SIG[$arch]="$EXE_SIGNATURE"
    if [[ -n "${WINDOWS_DOWNLOAD_URL:-}" ]]; then
      WIN_URL[$arch]="${WINDOWS_DOWNLOAD_URL%/}/${EXE:t}"
    else
      WIN_URL[$arch]="$WIN_DOWNLOAD_URL"
    fi
  done
  echo "==> Wrote $WINDOWS_RELEASE_TXT"
  sed 's/^/    /' "$WINDOWS_RELEASE_TXT"
fi

if [[ ! -f "$ZIP" ]]; then
  echo "==> Skipping local preview build/appcast.xml ($ZIP not present; run scripts/package.sh to include macOS)"
  exit 0
fi

# Sparkle compares CFBundleVersion (the build timestamp), so read it from the zip that ships.
INFO=$(unzip -p "$ZIP" "Bambu Bar.app/Contents/Info.plist")
BUILD=$(plutil -extract CFBundleVersion raw -o - - <<< "$INFO")
MINIMUM_SYSTEM=$(plutil -extract LSMinimumSystemVersion raw -o - - <<< "$INFO")
SIGNATURE=$("$SPARKLE_BIN/sign_update" "$ZIP")
URL=${DOWNLOAD_URL:-https://bambubar.app/api/updates/download?version=$VERSION}
URL_XML=$(xml_escape "$URL")

# Release notes for the local preview appcast: NOTES file if provided, else GitHub release body if it
# already exists, else a plain fallback so local previews work without requiring a GitHub release.
HTML=""
if [[ -n "${NOTES:-}" ]]; then
  MARKDOWN=$(<"$NOTES")
  MARKDOWN=$(print -r -- "$MARKDOWN" | sed '/^\*\*Install:\*\*/,$d')
  HTML=$(gh api markdown -f mode=gfm -f context="$REPO" -f text="$MARKDOWN" 2>/dev/null || true)
elif MARKDOWN=$(gh release view "v$VERSION" --repo "$REPO" --json body --jq .body 2>/dev/null); then
  MARKDOWN=$(print -r -- "$MARKDOWN" | sed '/^\*\*Install:\*\*/,$d')
  HTML=$(gh api markdown -f mode=gfm -f context="$REPO" -f text="$MARKDOWN" 2>/dev/null || true)
else
  echo "note: no GitHub release v$VERSION found and NOTES not set; using placeholder description for local preview build/appcast.xml" >&2
fi
if [[ -z "$HTML" ]]; then
  HTML="<p>Bambu Bar $(xml_escape "$VERSION")</p>"
fi

DESCRIPTION="<description><![CDATA[
<style>
  :root { color-scheme: light dark; }
  body { font: 13px/1.45 -apple-system, \"Segoe UI Variable Text\", \"Segoe UI\", sans-serif; margin: 10px 14px; }
  ul { padding-left: 1.2em; } li { margin: 0.35em 0; }
  code { font: 12px ui-monospace, Consolas, monospace; }
  a { color: #2fae66; }
</style>
$HTML
      ]]></description>"
PUBDATE=$(LC_ALL=C date -u '+%a, %d %b %Y %H:%M:%S +0000')

WINDOWS_ITEMS=""
if (( HAS_WINDOWS )); then
  for arch in x64 arm64; do
    EXE_URL_XML=$(xml_escape "${WIN_URL[$arch]}")
    WINDOWS_ITEMS+="
    <item>
      <title>Bambu Bar $VERSION</title>
      <pubDate>$PUBDATE</pubDate>
      <sparkle:version>$VERSION</sparkle:version>
      <sparkle:shortVersionString>$VERSION</sparkle:shortVersionString>
      <sparkle:minimumSystemVersion>10.0.18362</sparkle:minimumSystemVersion>
      <sparkle:fullReleaseNotesLink>https://bambubar.app/changelog</sparkle:fullReleaseNotesLink>
      $DESCRIPTION
      <enclosure url=\"$EXE_URL_XML\" sparkle:os=\"windows-$arch\" type=\"application/octet-stream\" ${WIN_SIG[$arch]} />
    </item>"
  done
fi

cat > "$ROOT/build/appcast.xml" <<EOF
<?xml version="1.0" encoding="utf-8"?>
<rss version="2.0" xmlns:sparkle="http://www.andymatuschak.org/xml-namespaces/sparkle">
  <channel>
    <title>Bambu Bar</title>
    <link>https://bambubar.app/changelog</link>
    <item>
      <title>Bambu Bar $VERSION</title>
      <pubDate>$PUBDATE</pubDate>
      <sparkle:version>$BUILD</sparkle:version>
      <sparkle:shortVersionString>$VERSION</sparkle:shortVersionString>
      <sparkle:minimumSystemVersion>$MINIMUM_SYSTEM</sparkle:minimumSystemVersion>
      <sparkle:fullReleaseNotesLink>https://bambubar.app/changelog</sparkle:fullReleaseNotesLink>
      $DESCRIPTION
      <enclosure url="$URL_XML" type="application/octet-stream" $SIGNATURE />
    </item>$WINDOWS_ITEMS
  </channel>
</rss>
EOF
xmllint --noout "$ROOT/build/appcast.xml"
echo "==> Wrote local preview $ROOT/build/appcast.xml ($VERSION, build $BUILD${WINDOWS_ITEMS:+, with the Windows x64 and ARM64 items})"
