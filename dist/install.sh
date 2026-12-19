#!/usr/bin/env bash
# Downloads a release from GitHub and installs (or upgrades) it on Linux or macOS.
#
# One of the standard distribution files (dist/README.md). The copy attached to a release is bound to one product by
# dist/dist.py, from <Product>/dist.json; this is the template, and it refuses to run unbound.
#
# Every product's releases are in one repository, so a release is this product's only if its tag starts with <product>/v.
# 'latest' means the newest of those that is not a prerelease.
#
#   curl -fsSL https://github.com/DbDataSync/DbDataKit/releases/download/<product>/dist/install.sh | bash
#   curl -fsSL .../install.sh | bash -s -- --version 2026.10.19.1200
#   ./install.sh --dry-run --prerelease
#
# Needs: curl or wget, awk, sha256sum or shasum, and one of unzip / python3 / bsdtar; the host service's release also openssl and base64.
set -euo pipefail

# >>> bound by dist/dist.py when a release is published: edit <Product>/dist.json, not this block <<<
PRODUCT=''
# <<< end bound >>>

[ -n "$PRODUCT" ] || { echo "This copy of install.sh is not bound to a product. Use the one attached to a release." >&2; exit 1; }

VERSION=latest
PRERELEASE=0
DRY_RUN=0
SYSTEM=0
NO_LINK=0
ANNOUNCE_URL=
BUNDLE_TOKEN_FILE=
WITH_PDF_EXPORT=0
EXPORT_SOURCE=''
SYSTEMD_DIR=''
INSTALL_DIR=''
STATE_DATABASE=postgres
STATE_DATABASE_GIVEN=0
TRUSTED_COMMITS=''
ATTESTED_COMMIT=''
ATTESTED_BY_LIST=0
REPO="$DEFAULT_REPO"
API_BASE='https://api.github.com'

die() { echo "error: $*" >&2; exit 1; }

usage() {
  cat <<USAGE
Usage: install.sh [options]
  --version <v>       install this version instead of the latest stable one
  --prerelease        let 'latest' pick a prerelease
  --dry-run           show what would be installed, change nothing
  --system            install for all users (/opt, /usr/local/bin); needs root. For a service on Linux it also makes the system user the service runs as
                      (named as the program, in the group dbdatakit) and writes its systemd unit (/etc/systemd/system/<program>.service), which runs as that
                      user; start it with 'systemctl enable --now <program>'. Running it again changes nothing that is already in place.
                      For the host service (dbdatakit) it writes /etc/dbdatakit/host.yaml from the release's images.json when there is none, and the unit
                      /etc/systemd/system/dbdatakit.service, which runs as root; with the state database postgres it then starts the unit
  --state-database <d>  for the host service, with --system: where the services keep their state. postgres (the default): a PostgreSQL container the
                      host starts from the release's image, making each service's login itself, so the install starts the suite with nothing more to do.
                      none: host.yaml names no state database and the unit is not started; name your own database server in host.yaml first
  --trust-release-commit <commit>  for the host service: also trust a release the suite's release workflow built at this commit (a full commit id)
                      on any branch, such as a snapshot of a feature branch on a test machine. Repeat it for several; a new host.yaml lists them as
                      trusted_release_commits, so the host trusts the release's images too
  --install-dir <d>   install into <d>
  --no-link           do not put the program on the PATH
  --announce-url <u>  the console's announce address (http://console:7801). With --system (root) it writes the systemd drop-in that sets DBDATAKIT_ANNOUNCE_URL for the
                      unit named for the program (/etc/systemd/system/<program>.service.d/announce.conf); otherwise it prints the line the service needs
  --bundle-token-file <f>  with --announce-url, for a console on this machine: the bundle token file (made by `dbdatakit-console bundle init`); the drop-in also sets
                      DBDATAKIT_BUNDLE_TOKEN_FILE, and the console pairs with this server by itself when it announces. Give the service's account read access to the file (it is mode 600)
  --with-pdf-export   also install the PDF export component (the pinned Chromium, fonts and print page, about 420 MB, a release asset of its own; only for a product that has
                      one): runs '<program> export install' for this release after the install. Without it, run that command later, or use the console's button
  --export-source <s> with --with-pdf-export: where the release's files are, a folder (an offline copy) or an https address, instead of the release on GitHub
  --systemd-dir <d>   where the drop-in goes instead of /etc/systemd/system (writes it without --system; systemd is not asked to reload)
  --sandbox-gvisor    for a product that runs author code (the Runner, the Workspace), with --system: also install gVisor's pinned release and register it
                      with Docker as the runtime runsc, which the sandbox launcher then uses. Restarts Docker, which stops the containers it runs
  --repo <owner/repo> --api-base <url>
USAGE
}

while [ $# -gt 0 ]; do
  case "$1" in
    --version) [ $# -ge 2 ] || die "--version needs a value"; VERSION="$2"; shift 2 ;;
    --prerelease) PRERELEASE=1; shift ;;
    --dry-run) DRY_RUN=1; shift ;;
    --system) SYSTEM=1; shift ;;
    --install-dir) [ $# -ge 2 ] || die "--install-dir needs a value"; INSTALL_DIR="$2"; shift 2 ;;
    --no-link) NO_LINK=1; shift ;;
    --announce-url) [ $# -ge 2 ] || die "--announce-url needs a value"; ANNOUNCE_URL="$2"; shift 2 ;;
    --bundle-token-file) [ $# -ge 2 ] || die "--bundle-token-file needs a value"; BUNDLE_TOKEN_FILE="$2"; shift 2 ;;
    --with-pdf-export) WITH_PDF_EXPORT=1; shift ;;
    --export-source) [ $# -ge 2 ] || die "--export-source needs a value"; EXPORT_SOURCE="$2"; shift 2 ;;
    --systemd-dir) [ $# -ge 2 ] || die "--systemd-dir needs a value"; SYSTEMD_DIR="$2"; shift 2 ;;
    --state-database) [ $# -ge 2 ] || die "--state-database needs a value"; STATE_DATABASE="$2"; STATE_DATABASE_GIVEN=1; shift 2 ;;
    --trust-release-commit) [ $# -ge 2 ] || die "--trust-release-commit needs a value"
      case "$2" in *[!0-9a-fA-F]*|'') die "--trust-release-commit is a full commit id (40 hex digits), not '$2'." ;; esac
      [ "${#2}" = 40 ] || die "--trust-release-commit is a full commit id (40 hex digits), not '$2'."
      TRUSTED_COMMITS="$TRUSTED_COMMITS $(printf '%s' "$2" | tr 'A-F' 'a-f')"; shift 2 ;;
    --sandbox-gvisor) SANDBOX_GVISOR=1; shift ;;
    --repo) [ $# -ge 2 ] || die "--repo needs a value"; REPO="$2"; shift 2 ;;
    --api-base) [ $# -ge 2 ] || die "--api-base needs a value"; API_BASE="$2"; shift 2 ;;
    -h|--help) usage; exit 0 ;;
    *) usage >&2; die "unknown option $1" ;;
  esac
done

[ -z "$EXPORT_SOURCE" ] || [ "$WITH_PDF_EXPORT" = 1 ] || die "--export-source goes with --with-pdf-export."

# the state database is named by the engine names connections use; the host starts a PostgreSQL container, and SQL Server only on a server of your own
case "$STATE_DATABASE" in
  postgres|none) ;;
  sqlserver) die "--state-database sqlserver is not one the host starts yet: choose postgres, or none and name your SQL Server in /etc/dbdatakit/host.yaml's state: section." ;;
  *) die "--state-database is postgres or none, not '$STATE_DATABASE'." ;;
esac
if [ "$STATE_DATABASE_GIVEN" = 1 ] && [ "${HOST_SERVICE:-0}" != 1 ]; then
  echo "Note: $DISPLAY_NAME keeps its state where its own settings say; --state-database is for the host service (dbdatakit) and is ignored." >&2
fi

if [ -n "$ANNOUNCE_URL" ]; then
  # the address goes into a unit file: an http(s) address with nothing that systemd would read as syntax (white space, quotes, backslash, % and $)
  case "$ANNOUNCE_URL" in http://?*|https://?*) ;; *) die "--announce-url is the console's http or https announce address, such as http://console:7801." ;; esac
  case "$ANNOUNCE_URL" in *[[:space:]\"\'\\%\$]*) die "--announce-url must not contain white space, quotes, backslash, % or \$." ;; esac
fi

if [ -n "$BUNDLE_TOKEN_FILE" ]; then
  [ -n "$ANNOUNCE_URL" ] || die "--bundle-token-file goes with --announce-url: the token is what the announcement carries to a console on this machine."
  case "$BUNDLE_TOKEN_FILE" in /?*) ;; *) die "--bundle-token-file is the absolute path of the token file." ;; esac
  case "$BUNDLE_TOKEN_FILE" in *[[:space:]\"\'\\%\$]*) die "--bundle-token-file must not contain white space, quotes, backslash, % or \$." ;; esac
fi

fetch() { # fetch <url> [outfile]
  if command -v curl >/dev/null 2>&1; then
    if [ $# -ge 2 ]; then curl -fsSL -H "User-Agent: $PRODUCT-installer" -o "$2" "$1"; else curl -fsSL -H "User-Agent: $PRODUCT-installer" -H 'Accept: application/vnd.github+json' "$1"; fi
  elif command -v wget >/dev/null 2>&1; then
    if [ $# -ge 2 ]; then wget -q -U "$PRODUCT-installer" -O "$2" "$1"; else wget -q -U "$PRODUCT-installer" -O - "$1"; fi
  else
    die "curl or wget is required"
  fi
}

# --- Which package ---
case "$(uname -s)-$(uname -m)" in
  Linux-x86_64) RID=linux-x64 ;;
  Linux-aarch64|Linux-arm64) RID=linux-arm64 ;;
  Darwin-x86_64) RID=osx-x64 ;;
  Darwin-arm64) RID=osx-arm64 ;;
  *) die "unsupported platform $(uname -s) $(uname -m)" ;;
esac
EXE=''
for p in $PLATFORMS; do [ "${p%%=*}" = "$RID" ] && EXE="${p#*=}"; done
[ -n "$EXE" ] || die "$DISPLAY_NAME has no $RID package"
# The service's systemd unit, its system user and its logs folder are named as its program (dbdatakit-gateway).
SERVICE_NAME="${EXE%.exe}"

# --- Find the release ---
TAG_PREFIX="$PRODUCT/v"
WANTED="${VERSION#"$PRODUCT"/}"; WANTED="${WANTED#v}"
LISTING=''
for page in 1 2 3 4 5; do
  # The API's JSON may or may not be pretty-printed, so start a line at every key (a quote inside a string is escaped, so `,"` and `{"` only
  # occur between tokens).
  json="$(fetch "$API_BASE/repos/$REPO/releases?per_page=100&page=$page" | sed 's/\([,{[]\)"/\1\n"/g')"
  # One "R<TAB>tag<TAB>prerelease<TAB>draft" line per release, then "A<TAB>url" per asset (newest first).
  part="$(printf '%s\n' "$json" | awk '
    function flush() { if (tag != "" && !done) print "R\t" tag "\t" pre "\t" draft; done=1 }
    /^ *"tag_name":/ { flush(); done=0; tag=$0; sub(/^[^:]*: *"/, "", tag); sub(/".*$/, "", tag); pre="false"; draft="false"; next }
    /^ *"draft":/ { draft = ($0 ~ /true/) ? "true" : "false"; next }
    /^ *"prerelease":/ { pre = ($0 ~ /true/) ? "true" : "false"; next }
    /^ *"browser_download_url":/ { flush(); u=$0; sub(/^[^:]*: *"/, "", u); sub(/".*$/, "", u); print "A\t" u; next }
    END { flush() }')"
  LISTING="$LISTING$part"$'\n'
  [ "$(printf '%s\n' "$json" | grep -c '^ *"tag_name":' || true)" -lt 100 ] && break
done

RELEASE_TAG=''
RELEASE_PRE=false
ASSETS=''
current_ok=0
while IFS=$'\t' read -r kind a b c; do
  [ -n "${kind:-}" ] || continue
  if [ "$kind" = R ]; then
    [ -z "$RELEASE_TAG" ] || break          # the chosen release's assets are complete
    current_ok=0
    case "$a" in "$TAG_PREFIX"*) ;; *) continue ;; esac
    [ "$c" = true ] && continue
    if [ "$VERSION" = latest ]; then
      [ "$b" = true ] && [ "$PRERELEASE" = 0 ] && continue
    else
      [ "$a" = "$TAG_PREFIX$WANTED" ] || continue
    fi
    RELEASE_TAG="$a"; RELEASE_PRE="$b"; current_ok=1
  elif [ "$current_ok" = 1 ]; then
    ASSETS="$ASSETS$a"$'\n'
  fi
done <<< "$LISTING"

if [ -z "$RELEASE_TAG" ]; then
  if [ "$VERSION" = latest ]; then die "No $DISPLAY_NAME release was found in $REPO (prereleases need --prerelease)."; fi
  die "No $DISPLAY_NAME release $WANTED was found in $REPO."
fi
RELEASE_VERSION="${RELEASE_TAG#"$TAG_PREFIX"}"
ZIP_NAME="$PRODUCT-v$RELEASE_VERSION-$RID.zip"
ZIP_URL="$(printf '%s' "$ASSETS" | awk -v n="/$ZIP_NAME" 'index($0, n) && substr($0, length($0) - length(n) + 1) == n { print; exit }')"
SUMS_URL="$(printf '%s' "$ASSETS" | awk '/\/SHA256SUMS$/ { print; exit }')"
[ -n "$ZIP_URL" ] && [ -n "$SUMS_URL" ] || die "Release $RELEASE_TAG has no $RID package ($ZIP_NAME)."
# the host service's release lists the images of the same release, each by its digest, and carries its attestation
IMAGES_URL=''
ATTESTATION_URL=''
if [ "${HOST_SERVICE:-0}" = 1 ]; then
  IMAGES_URL="$(printf '%s' "$ASSETS" | awk '/\/images\.json$/ { print; exit }')"
  [ -n "$IMAGES_URL" ] || die "Release $RELEASE_TAG has no images.json, the list of the images released with it."
  ATTESTATION_URL="$(printf '%s' "$ASSETS" | awk '/\/release\.sigstore\.json$/ { print; exit }')"
  [ -n "$ATTESTATION_URL" ] || die "Release $RELEASE_TAG has no attestation (release.sigstore.json), so nothing shows that $TRUST_SIGNER made it; it is not installed."
fi

if [ "$DRY_RUN" = 1 ]; then
  suffix=''; [ "$RELEASE_PRE" = true ] && suffix=' [prerelease]'
  echo "$DISPLAY_NAME $RELEASE_VERSION ($RELEASE_TAG)$suffix"
  echo "  package   $ZIP_URL"
  echo "  checksums $SUMS_URL"
  [ -z "$IMAGES_URL" ] || echo "  images    $IMAGES_URL"
  [ -z "$ATTESTATION_URL" ] || echo "  attested  $ATTESTATION_URL (by $TRUST_SIGNER)"
  if [ -n "$IMAGES_URL" ] && [ "$STATE_DATABASE" = postgres ]; then echo "  state     postgres, a container the host starts from the image images.json names"
  elif [ -n "$IMAGES_URL" ]; then echo "  state     none: name your database server in host.yaml before the first start"; fi
  [ "$WITH_PDF_EXPORT" = 1 ] && [ "$EXPORT_COMPONENT" = 1 ] && echo "  then      $EXE export install --version $RELEASE_VERSION${EXPORT_SOURCE:+ --source $EXPORT_SOURCE}"
  exit 0
fi

# --- Where ---
if [ "$SYSTEM" = 1 ]; then
  [ "$(id -u)" = 0 ] || die "--system needs root (try sudo)."
  [ -n "$INSTALL_DIR" ] || INSTALL_DIR="/opt/$PRODUCT"
  LINK_DIR=/usr/local/bin
else
  [ -n "$INSTALL_DIR" ] || INSTALL_DIR="${XDG_DATA_HOME:-$HOME/.local/share}/$PRODUCT"
  LINK_DIR="$HOME/.local/bin"
fi
echo "Installing $DISPLAY_NAME $RELEASE_VERSION to $INSTALL_DIR"

# --- Download and verify ---
WORK="$(mktemp -d)"
trap 'rm -rf "$WORK"' EXIT
fetch "$ZIP_URL" "$WORK/$ZIP_NAME"
fetch "$SUMS_URL" "$WORK/SHA256SUMS"
verify() { # verify <file name in $WORK>: its hash must be the one SHA256SUMS lists
  local expected actual
  expected="$(awk -v n="$1" '{ f=$2; sub(/\r$/, "", f); sub(/^\*/, "", f); if (f == n) { print tolower($1); exit } }' "$WORK/SHA256SUMS")"
  [ -n "$expected" ] || die "SHA256SUMS does not list $1."
  if command -v sha256sum >/dev/null 2>&1; then actual="$(sha256sum "$WORK/$1" | awk '{ print $1 }')"
  elif command -v shasum >/dev/null 2>&1; then actual="$(shasum -a 256 "$WORK/$1" | awk '{ print $1 }')"
  else die "sha256sum or shasum is required"; fi
  [ "$actual" = "$expected" ] || die "Checksum mismatch for $1: expected $expected, got $actual."
}
verify "$ZIP_NAME"
if [ -n "$IMAGES_URL" ]; then
  fetch "$IMAGES_URL" "$WORK/images.json"
  verify images.json
fi

# --- The release's attestation (the host service) ---
# The host service's release is signed by GitHub's artifact attestations: one Sigstore bundle whose in-toto statement names the zip, images.json,
# SHA256SUMS and every image by its SHA-256, signed with a short-lived certificate of Sigstore's Fulcio that names the release workflow, and logged in
# Sigstore's Rekor. Before anything is copied, the bundle is checked against the trust bound above (dist/release-trust.json): the certificate chains
# to Fulcio's root at the time the log or a timestamp authority gives, names the workflow and GitHub's token service, ran on a ref the trust names
# (or at a commit --trust-release-commit lists), the statement's signature checks, the log entry is of that signature, the statement names the
# zip's and images.json's hashes, and images.json records the commit the certificate names. It needs openssl and base64.
# Design: docs/host-service.md#signed-releases
attest_field() { # attest_field <name> <file>: the first string or number value of "<name>" in the JSON file, or nothing
  { tr -d '\n' < "$2" | grep -o "\"$1\" *: *\"\{0,1\}[^\",}]*" || true; } | head -n 1 | sed 's/^[^:]*: *"\{0,1\}//'
}
attest_refuse() { die "the release's attestation does not check: $*. It is not installed; the host service installs only a release $TRUST_SIGNER made."; }
cert_ext() { # cert_ext <oid> <certificate text>: the value of one of Fulcio's extensions, a DER UTF8String openssl prints after its two header bytes
  awk -v oid="$1:" '{ l = $0; gsub(/^ +| +$/, "", l) } l == oid { getline; sub(/^ +/, ""); print substr($0, 3); exit }' "$2"
}
check_attestation() { # check_attestation <bundle> <file>...: each file must be a subject of the bundle, which must check against the trust
  local bundle="$1" a="$WORK/attest" payload_type sig_b64 time set key_id kind key line found entry body_ok hex tsa identity cert_ref ref_ok pattern
  shift
  command -v openssl >/dev/null 2>&1 || die "openssl is required to check the release's attestation."
  mkdir -p "$a"
  # the certificate, the envelope and the statement
  attest_field rawBytes "$bundle" | base64 -d > "$a/leaf.der" 2>/dev/null || attest_refuse "it has no signing certificate"
  openssl x509 -inform der -in "$a/leaf.der" -out "$a/leaf.pem" 2>/dev/null || attest_refuse "its signing certificate cannot be read"
  payload_type="$(attest_field payloadType "$bundle")"
  [ "$payload_type" = 'application/vnd.in-toto+json' ] || attest_refuse "its envelope does not hold an in-toto statement"
  attest_field payload "$bundle" | base64 -d > "$a/payload" 2>/dev/null || attest_refuse "its statement cannot be read"
  sig_b64="$(attest_field sig "$bundle")"
  printf '%s' "$sig_b64" | base64 -d > "$a/sig" 2>/dev/null || attest_refuse "its signature cannot be read"
  { printf 'DSSEv1 %s %s %s ' "${#payload_type}" "$payload_type" "$(wc -c < "$a/payload" | tr -d ' ')"; cat "$a/payload"; } > "$a/pae"
  openssl x509 -in "$a/leaf.pem" -pubkey -noout > "$a/leaf.pub"
  openssl dgst -sha256 -verify "$a/leaf.pub" -signature "$a/sig" "$a/pae" >/dev/null 2>&1 ||
    attest_refuse "its signature does not match its statement: the statement was changed after it was signed"
  # the signer: the workflow at a ref as the certificate's URI, issued for a token of GitHub's token service, for code signing; the certificate's
  # ref is that ref, and the ref is one the trust names, or the commit the certificate names is one --trust-release-commit lists
  identity="$(openssl x509 -in "$a/leaf.pem" -noout -ext subjectAltName 2>/dev/null | sed -n 's/^ *URI://p' | awk -v w="$TRUST_WORKFLOW@" 'index($0, w) == 1 { print; exit }')"
  [ -n "$identity" ] ||
    attest_refuse "it was signed by $(openssl x509 -in "$a/leaf.pem" -noout -ext subjectAltName 2>/dev/null | sed -n 's/^ *URI://p' | head -n 1), another repository or workflow than $TRUST_WORKFLOW"
  openssl x509 -in "$a/leaf.pem" -noout -text > "$a/leaf.txt"
  line="$(cert_ext "$TRUST_OID_ISSUER" "$a/leaf.txt")"
  [ "$line" = "$TRUST_ISSUER" ] || attest_refuse "its certificate was issued for a token of '${line:-no issuer}', not of $TRUST_ISSUER"
  cert_ref="$(cert_ext "$TRUST_OID_REF" "$a/leaf.txt")"
  [ -n "$cert_ref" ] || attest_refuse "its certificate names no ref (the extension $TRUST_OID_REF), so nothing shows where $identity ran"
  [ "$cert_ref" = "${identity#"$TRUST_WORKFLOW@"}" ] || attest_refuse "its certificate's ref $cert_ref is not the ref of the workflow it names, ${identity#"$TRUST_WORKFLOW@"}"
  ATTESTED_COMMIT="$(cert_ext "$TRUST_OID_COMMIT" "$a/leaf.txt" | tr 'A-F' 'a-f')"
  case "$ATTESTED_COMMIT" in *[!0-9a-f]*|'') attest_refuse "its certificate names no commit (the extension $TRUST_OID_COMMIT), so nothing shows what $identity built" ;; esac
  [ "${#ATTESTED_COMMIT}" = 40 ] || attest_refuse "its certificate names no commit (the extension $TRUST_OID_COMMIT), so nothing shows what $identity built"
  ref_ok=0
  while IFS= read -r pattern; do
    [ -n "$pattern" ] || continue
    # shellcheck disable=SC2254 # a pattern of the trust: a ref, or a prefix ending in *
    case "$cert_ref" in $pattern) ref_ok=1 ;; esac
  done <<< "$TRUST_REFS"
  ATTESTED_BY_LIST=0
  if [ "$ref_ok" = 0 ]; then
    case " $TRUSTED_COMMITS " in
      *" $ATTESTED_COMMIT "*) ATTESTED_BY_LIST=1 ;;
      *) attest_refuse "it was signed by $identity at the commit $ATTESTED_COMMIT, and the host trusts that workflow only on $(printf '%s\n' "$TRUST_REFS" | awk 'NR > 1 { printf " or " } { printf "%s", $0 }')$([ -z "$TRUSTED_COMMITS" ] || printf ' and at the commits%s' "$TRUSTED_COMMITS"). A machine meant to run this release is installed with --trust-release-commit $ATTESTED_COMMIT" ;;
    esac
  fi
  grep -q 'Code Signing' "$a/leaf.txt" || attest_refuse "its certificate is not for code signing"
  # the log entry: of this signature and statement, in a log the trust holds; its signed entry timestamp gives the time
  body="$(attest_field canonicalizedBody "$bundle")"
  [ -n "$body" ] || attest_refuse "it has no transparency log entry"
  printf '%s' "$body" | base64 -d > "$a/body" 2>/dev/null
  body_ok=0
  if grep -qF "$sig_b64" "$a/body" || grep -qF "$(printf '%s' "$sig_b64" | base64 -w0)" "$a/body"; then
    for hex in "$(openssl dgst -sha256 -r "$a/payload" | cut -d' ' -f1)" "$(openssl dgst -sha256 -r "$a/pae" | cut -d' ' -f1)" \
      "$(openssl dgst -sha256 -binary "$a/payload" | base64 -w0)" "$(openssl dgst -sha256 -binary "$a/pae" | base64 -w0)"; do
      grep -qF "$hex" "$a/body" && body_ok=1
    done
  fi
  [ "$body_ok" = 1 ] || attest_refuse "its log entry is not of its signature and statement"
  key_id="$(attest_field keyId "$bundle" | base64 -d 2>/dev/null | od -An -v -tx1 | tr -d ' \n')"
  entry="$(printf '%s\n' "$TRUST_LOGS" | awk -v id="$key_id" '$1 == id { print; exit }')"
  [ -n "$entry" ] || attest_refuse "its log entry is in a log the trust does not hold (key $key_id)"
  kind="$(printf '%s' "$entry" | cut -d' ' -f2)"; key="$(printf '%s' "$entry" | cut -d' ' -f3)"
  { echo '-----BEGIN PUBLIC KEY-----'; printf '%s\n' "$key" | fold -w 64; echo '-----END PUBLIC KEY-----'; } > "$a/log.pem"
  time=''
  set="$(attest_field signedEntryTimestamp "$bundle")"
  if [ -n "$set" ] && [ "$kind" = ecdsa ]; then
    printf '{"body":"%s","integratedTime":%s,"logID":"%s","logIndex":%s}' "$body" "$(attest_field integratedTime "$bundle")" "$key_id" "$(attest_field logIndex "$bundle")" > "$a/set.json"
    printf '%s' "$set" | base64 -d > "$a/set.sig"
    openssl dgst -sha256 -verify "$a/log.pem" -signature "$a/set.sig" "$a/set.json" >/dev/null 2>&1 || attest_refuse "its log entry's signed timestamp does not check with the log's key"
    time="$(attest_field integratedTime "$bundle")"
  fi
  tsa="$(attest_field signedTimestamp "$bundle")"
  if [ -n "$tsa" ]; then
    # a timestamp authority's answer over the signature: its time, once the answer checks against the authorities of the trust
    printf '%s' "$tsa" | base64 -d > "$a/tsr"
    printf '%s\n' "$TRUST_TSA_ROOTS" > "$a/tsa-roots.pem"; printf '%s\n' "$TRUST_TSA_INTERMEDIATES" > "$a/tsa-between.pem"
    openssl ts -verify -data "$a/sig" -in "$a/tsr" -CAfile "$a/tsa-roots.pem" -untrusted "$a/tsa-between.pem" >/dev/null 2>&1 ||
      attest_refuse "its timestamp authority's answer does not check"
    [ -n "$time" ] || time="$(date -u -d "$(openssl ts -reply -in "$a/tsr" -text 2>/dev/null | sed -n 's/^Time stamp: //p')" +%s)"
  fi
  [ -n "$time" ] || attest_refuse "nothing in it shows when it was signed: no signed log timestamp and no timestamp authority's answer"
  # the certificate, at the time it was signed, chains to a Fulcio root of the trust
  printf '%s\n' "$TRUST_CA_ROOTS" > "$a/ca-roots.pem"; printf '%s\n' "$TRUST_CA_INTERMEDIATES" > "$a/ca-between.pem"
  between=(); [ -s "$a/ca-between.pem" ] && [ -n "$TRUST_CA_INTERMEDIATES" ] && between=(-untrusted "$a/ca-between.pem")
  openssl verify -attime "$time" -CAfile "$a/ca-roots.pem" "${between[@]}" "$a/leaf.pem" >/dev/null 2>&1 ||
    attest_refuse "its certificate does not chain to a Fulcio authority the trust holds, or was not valid when it was signed"
  # each file: its SHA-256 is a subject of the statement
  tr -d ' \n' < "$a/payload" > "$a/statement"
  for found in "$@"; do
    hex="$(openssl dgst -sha256 -r "$WORK/$found" | cut -d' ' -f1)"
    grep -qF "\"sha256\":\"$hex\"" "$a/statement" || attest_refuse "it does not name $found, whose SHA-256 is $hex: the file is not the one $TRUST_SIGNER made"
  done
}
if [ -n "$TRUSTED_COMMITS" ] && [ "${HOST_SERVICE:-0}" != 1 ]; then
  echo "Note: --trust-release-commit is for the host service (dbdatakit) and is ignored." >&2
fi
if [ -n "$ATTESTATION_URL" ]; then
  fetch "$ATTESTATION_URL" "$WORK/release.sigstore.json"
  check_attestation "$WORK/release.sigstore.json" "$ZIP_NAME" images.json SHA256SUMS
  # the release is the one that run built: images.json records the commit the certificate names
  recorded="$(attest_field commit "$WORK/images.json" | tr 'A-F' 'a-f')"
  [ "$recorded" = "$ATTESTED_COMMIT" ] ||
    attest_refuse "images.json records the commit ${recorded:-none}, and the attestation was signed at the commit $ATTESTED_COMMIT: the release is not the one that run built"
  if [ "$ATTESTED_BY_LIST" = 1 ]; then
    echo "The release's attestation names $ZIP_NAME, images.json and SHA256SUMS, signed by $TRUST_WORKFLOW at the commit $ATTESTED_COMMIT ($TRUST_COMMIT_URL$ATTESTED_COMMIT), which --trust-release-commit lists."
  else
    echo "The release's attestation names $ZIP_NAME, images.json and SHA256SUMS, signed by $TRUST_SIGNER at the commit $ATTESTED_COMMIT ($TRUST_COMMIT_URL$ATTESTED_COMMIT)."
  fi
fi

mkdir "$WORK/files"
if command -v unzip >/dev/null 2>&1; then unzip -q "$WORK/$ZIP_NAME" -d "$WORK/files"
elif command -v bsdtar >/dev/null 2>&1; then bsdtar -xf "$WORK/$ZIP_NAME" -C "$WORK/files"
# Python's zipfile drops the file modes the zip records, so the executable bit of a program the package carries (the Workspace's bun/bun) is put back
elif command -v python3 >/dev/null 2>&1; then python3 -I -c 'import os, sys, zipfile
z = zipfile.ZipFile(sys.argv[1])
for i in z.infolist():
    path = z.extract(i, sys.argv[2]); mode = (i.external_attr >> 16) & 0o777
    if mode and not i.is_dir(): os.chmod(path, mode)' "$WORK/$ZIP_NAME" "$WORK/files"
else die "unzip, bsdtar or python3 is required to unpack the package"; fi

# --- Copy files, keeping the administrator's configuration ---
mkdir -p "$INSTALL_DIR"
( cd "$WORK/files" && find . -type f | sed 's|^\./||' ) | while IFS= read -r rel; do
  keep=0
  for k in $PRESERVE; do [ "$k" = "$rel" ] && [ -e "$INSTALL_DIR/$rel" ] && keep=1; done
  if [ "$keep" = 1 ]; then echo "Kept your existing $rel."; continue; fi
  mkdir -p "$INSTALL_DIR/$(dirname "$rel")"
  # a new file beside the old one, renamed over it: a program that runs from the old file keeps it until it ends, where writing into the old
  # file would change the code under it
  cp -f "$WORK/files/$rel" "$INSTALL_DIR/$rel.installing"
  mv -f "$INSTALL_DIR/$rel.installing" "$INSTALL_DIR/$rel"
done
chmod +x "$INSTALL_DIR/$EXE"

# --- On the PATH ---
if [ "$NO_LINK" = 0 ]; then
  mkdir -p "$LINK_DIR"
  ln -sf "$INSTALL_DIR/$EXE" "$LINK_DIR/$EXE"
  case ":$PATH:" in *":$LINK_DIR:"*) ;; *) echo "Note: $LINK_DIR is not on your PATH; add it to use '$EXE' directly." ;; esac
fi

echo
echo "Installed $DISPLAY_NAME $RELEASE_VERSION."
if [ -n "$REQUIRES_DOTNET" ]; then
  major="${REQUIRES_DOTNET%%.*}"
  if ! { command -v dotnet >/dev/null 2>&1 && dotnet --list-runtimes 2>/dev/null | grep -q "^Microsoft\.NETCore\.App $major\."; }; then
    echo "Warning: $DISPLAY_NAME needs the .NET $REQUIRES_DOTNET runtime, which was not found. Install it from https://dotnet.microsoft.com/download" >&2
  fi
fi
[ -z "$NOTES" ] || echo "$NOTES"
if [ "$WITH_PDF_EXPORT" = 1 ]; then
  if [ "$EXPORT_COMPONENT" != 1 ]; then
    echo "Note: $DISPLAY_NAME has no PDF export component; --with-pdf-export is ignored." >&2
  else
    # The product installs its own component: it downloads the release's asset for this platform, checks it against SHA256SUMS and its pins, and sets views.export.
    echo "Adding PDF export (the pinned Chromium, fonts and print page, about 420 MB) ..."
    export_args=(export install --version "$RELEASE_VERSION")
    [ -z "$EXPORT_SOURCE" ] || export_args+=(--source "$EXPORT_SOURCE")
    "$INSTALL_DIR/$EXE" "${export_args[@]}" || die "$DISPLAY_NAME is installed, but its PDF export was not (see the message above). Run '$EXE ${export_args[*]}' again when it can be reached, or use the console's Server settings."
  fi
fi
# --- The host service's settings and unit (Linux, --system) ---
# The host service runs as root and starts the suite's services from the images its settings name. The first install writes those settings from the
# release's images.json, with the state database chosen: the state container the host starts (postgres), or none. A settings file that is there is
# the administrator's and is kept. With the state container the install starts the unit, since the host makes every service's login itself; with no
# state database the unit is written but not started, as the administrator names the database and makes the logins first.
# Design: docs/host-service.md#install-it-on-linux
if [ "${HOST_SERVICE:-0}" = 1 ] && [ "$SYSTEM" = 1 ] && [ "$(uname -s)" = Linux ]; then
  HOST_SETTINGS=/etc/dbdatakit/host.yaml
  SETTINGS_KEPT=0
  [ ! -e "$HOST_SETTINGS" ] || SETTINGS_KEPT=1
  # the release's image list and its hashes stay beside the program, where `dbdatakit upgrade --images` reads and checks them
  mkdir -p "$INSTALL_DIR/release"
  cp -f "$WORK/images.json" "$WORK/SHA256SUMS" "$WORK/release.sigstore.json" "$INSTALL_DIR/release/"
  trust_args=()
  for commit in $TRUSTED_COMMITS; do trust_args+=(--trusted-release-commit "$commit"); done
  "$INSTALL_DIR/$EXE" settings init --images "$INSTALL_DIR/release/images.json" --state-database "$STATE_DATABASE" "${trust_args[@]}" --settings "$HOST_SETTINGS" ||
    die "the host service's settings could not be written (see the message above)."
  # a kept host.yaml that does not trust this release: the host would refuse to pull its images
  if [ "$SETTINGS_KEPT" = 1 ] && [ "$ATTESTED_BY_LIST" = 1 ] && ! "$INSTALL_DIR/$EXE" release check "$INSTALL_DIR/release" --settings "$HOST_SETTINGS" >/dev/null 2>&1; then
    echo "Note: $HOST_SETTINGS was kept, and it does not list $ATTESTED_COMMIT in trusted_release_commits, so the host service refuses this release's images. Add it there:" >&2
    echo "  trusted_release_commits: [$ATTESTED_COMMIT]" >&2
  fi
  UNIT_DIR="${SYSTEMD_DIR:-/etc/systemd/system}"
  UNIT="$UNIT_DIR/$EXE.service"
  unit_text="$("$INSTALL_DIR/$EXE" service unit --settings "$HOST_SETTINGS")" || die "the host service's unit could not be made (see the message above)."
  if [ -f "$UNIT" ] && [ "$(cat "$UNIT")" = "$unit_text" ]; then
    echo "The unit $UNIT is up to date."
  else
    mkdir -p "$UNIT_DIR"
    printf '%s\n' "$unit_text" > "$UNIT"
    chmod 644 "$UNIT"
    echo "Wrote the unit $UNIT: the host service runs as root."
    if [ -z "$SYSTEMD_DIR" ] && [ -d /run/systemd/system ] && command -v systemctl >/dev/null 2>&1; then
      systemctl daemon-reload || echo "Note: systemctl daemon-reload failed; run it before starting the host service." >&2
    fi
  fi
  PLATFORM_ANSWERS=1
  if ! { command -v docker >/dev/null 2>&1 && docker info >/dev/null 2>&1; } && [ ! -S /run/podman/podman.sock ]; then
    PLATFORM_ANSWERS=0
    echo "Note: neither Docker nor rootful Podman answers on this machine; the host service starts the services on one of them. Install one before you start it." >&2
  fi
  if [ "$SETTINGS_KEPT" = 1 ]; then
    # the administrator's file: what it names and whether the host service runs are left as they are
    [ "$STATE_DATABASE_GIVEN" = 0 ] || echo "Note: --state-database is for a new host.yaml; the one that is there was kept as it is." >&2
    echo "The install started nothing. If the host service is not running, start it: systemctl enable --now --no-block $EXE"
  elif [ "$STATE_DATABASE" = none ]; then
    echo "Before the first start, name the state database in host.yaml (docs/host-service.md, \"Install it on Linux\")."
    echo "Then start the host service, which starts the services and joins them to the console: systemctl enable --now --no-block $EXE"
    echo "Then make each service's login through an administrator's login of that server (it asks for the login's password): $EXE state logins --admin <login>"
  elif [ -n "$SYSTEMD_DIR" ] || [ ! -d /run/systemd/system ] || ! command -v systemctl >/dev/null 2>&1 || [ "$PLATFORM_ANSWERS" = 0 ]; then
    echo "Start the host service, which starts the state database and the services and joins them to the console: systemctl enable --now --no-block $EXE"
  else
    # the start returns once the host has started the state database and the services and the console answers its health check
    echo "Starting the host service: its first start pulls the images, starts the state database and the services, and waits for the console; this takes some minutes."
    systemctl enable "$EXE" >/dev/null 2>&1 || die "the unit $EXE could not be enabled (systemctl enable $EXE)."
    systemctl start "$EXE" || die "the host service did not start; 'journalctl -u $EXE' says why. Run 'systemctl start $EXE' once it is fixed."
    "$INSTALL_DIR/$EXE" status --settings "$HOST_SETTINGS" || true
    echo "The host service runs and joins the Gateway, the Runner and the Workspace to the console; 'dbdatakit status' shows each service's health."
  fi
elif [ "${HOST_SERVICE:-0}" = 1 ]; then
  echo "Note: only a system install on Linux (--system, as root) sets up the host service; this one put the program in place only." >&2
fi
# --- The service's user and unit (Linux, --system) ---
# Each service runs as a system user of its own, named as the program, in the group dbdatakit; the unit names that user, and systemd makes the service's
# folders (/var/lib/dbdatakit/<folder>, /var/log/dbdatakit/<program>) for it at each start, so the service creates everything it keeps as itself.
# Design: docs/install.md#a-service-owns-its-data
if [ "${SERVICE:-0}" = 1 ] && [ "$SYSTEM" = 1 ] && [ "$(uname -s)" = Linux ]; then
  GROUP=dbdatakit
  if ! getent group "$GROUP" >/dev/null 2>&1; then
    groupadd --system "$GROUP" || die "the group $GROUP could not be made (groupadd)."
    echo "Made the system group $GROUP."
  fi
  if ! id -u "$SERVICE_NAME" >/dev/null 2>&1; then
    nologin=/usr/sbin/nologin; [ -x "$nologin" ] || nologin=/sbin/nologin; [ -x "$nologin" ] || nologin=/bin/false
    useradd --system --gid "$GROUP" --no-create-home --home-dir /nonexistent --shell "$nologin" "$SERVICE_NAME" || die "the system user $SERVICE_NAME could not be made (useradd)."
    echo "Made the system user $SERVICE_NAME in the group $GROUP."
  elif ! id -nG "$SERVICE_NAME" | tr ' ' '\n' | grep -qx "$GROUP"; then
    usermod -a -G "$GROUP" "$SERVICE_NAME" || die "the user $SERVICE_NAME could not be added to the group $GROUP (usermod)."
    echo "Added the user $SERVICE_NAME to the group $GROUP."
  fi
  UNIT_DIR="${SYSTEMD_DIR:-/etc/systemd/system}"
  UNIT="$UNIT_DIR/$SERVICE_NAME.service"
  if unit_text="$("$INSTALL_DIR/$EXE" service unit 2>/dev/null)" && [ -n "$unit_text" ]; then
    if [ -f "$UNIT" ] && [ "$(cat "$UNIT")" = "$unit_text" ]; then
      echo "The unit $UNIT is up to date."
    else
      mkdir -p "$UNIT_DIR"
      printf '%s\n' "$unit_text" > "$UNIT"
      chmod 644 "$UNIT"
      echo "Wrote the unit $UNIT: the service runs as $SERVICE_NAME."
      if [ -z "$SYSTEMD_DIR" ] && [ -d /run/systemd/system ] && command -v systemctl >/dev/null 2>&1; then
        systemctl daemon-reload || echo "Note: systemctl daemon-reload failed; run it before starting the service." >&2
      fi
    fi
    echo "Start the service with: systemctl enable --now $SERVICE_NAME"
  else
    echo "Note: '$INSTALL_DIR/$EXE service unit' did not run (is the .NET runtime installed?), so no unit was written. Write it later with: $EXE service unit > $UNIT" >&2
  fi
  # --- The sandbox launcher (a product that runs author code ships it in sandbox/) ---
  # It runs author code in containers on Docker or rootful Podman, as a service of its own (dbdatakit-sandbox) that serves this product's user.
  # Without a container platform it is not set up, and the product's runs of author code follow `sandbox.missing` in its server.yaml (refuse unless
  # an administrator sets allow). Design: docs/sandbox.md
  if [ -f "$INSTALL_DIR/sandbox/dbdatakit-sandbox.dll" ]; then
    if { command -v docker >/dev/null 2>&1 && docker info >/dev/null 2>&1; } || [ -S /run/podman/podman.sock ]; then
      sandbox_args=(install --serve "$SERVICE_NAME" --unit-dir "$UNIT_DIR")
      if [ "${SANDBOX_GVISOR:-0}" = 1 ]; then
        bash "$INSTALL_DIR/sandbox/install-gvisor.sh" || die "gVisor could not be installed (see the message above); the sandbox launcher was not set up."
        sandbox_args+=(--runtime runsc)
      fi
      dotnet "$INSTALL_DIR/sandbox/dbdatakit-sandbox.dll" "${sandbox_args[@]}" || die "the sandbox launcher could not be set up (see the message above)."
      if [ -z "$SYSTEMD_DIR" ] && [ -d /run/systemd/system ] && command -v systemctl >/dev/null 2>&1; then
        systemctl daemon-reload || true
        # restart, not only start: a new release replaces the program and its runtimes
        { systemctl enable dbdatakit-sandbox && systemctl restart dbdatakit-sandbox; } ||
          echo "Note: the sandbox launcher did not start; 'journalctl -u dbdatakit-sandbox' says why (its probe run names the runtime)." >&2
      fi
    else
      echo "Note: neither Docker nor Podman answers on this machine, so the sandbox launcher was not set up. $DISPLAY_NAME refuses to run author code until it is, or until an administrator sets 'sandbox.missing: allow' in its server.yaml. Install Docker or Podman and run this install again." >&2
    fi
  fi
fi
if [ -n "$ANNOUNCE_URL" ]; then
  if [ "$ANNOUNCES" != 1 ]; then
    echo "Note: $DISPLAY_NAME does not announce itself to a console; --announce-url is ignored." >&2
  elif [ "$SYSTEM" = 1 ] || [ -n "$SYSTEMD_DIR" ]; then
    # The unit is named for the program (`<program> service unit` prints it); a drop-in is read whether the unit exists yet or not, and survives a new unit file.
    DROPIN_ROOT="${SYSTEMD_DIR:-/etc/systemd/system}"
    DROPIN_DIR="$DROPIN_ROOT/$SERVICE_NAME.service.d"
    mkdir -p "$DROPIN_DIR"
    {
      echo "# Written by install.sh --announce-url: $DISPLAY_NAME announces itself to the console at this address and waits in 'dbdatakit-console instance pending' until an administrator confirms it."
      echo "[Service]"
      echo "Environment=\"DBDATAKIT_ANNOUNCE_URL=$ANNOUNCE_URL\""
      [ -z "$BUNDLE_TOKEN_FILE" ] || echo "Environment=\"DBDATAKIT_BUNDLE_TOKEN_FILE=$BUNDLE_TOKEN_FILE\""
    } > "$DROPIN_DIR/announce.conf"
    chmod 644 "$DROPIN_DIR/announce.conf"
    echo "Wrote $DROPIN_DIR/announce.conf: the $SERVICE_NAME service announces itself to the console at $ANNOUNCE_URL and then waits in 'dbdatakit-console instance pending'."
    [ -z "$BUNDLE_TOKEN_FILE" ] || echo "It also holds the bundle token file $BUNDLE_TOKEN_FILE: a console on this machine with a bundle pairs with the service by itself (the service's account must be able to read that file)."
    if [ -z "$SYSTEMD_DIR" ] && [ -d /run/systemd/system ] && command -v systemctl >/dev/null 2>&1; then
      systemctl daemon-reload || echo "Note: systemctl daemon-reload failed; run it before starting the service." >&2
      echo "Restart the service if it is running: systemctl restart $SERVICE_NAME"
    fi
  else
    echo "To announce to the console at $ANNOUNCE_URL (it then waits in 'dbdatakit-console instance pending'), run the server with DBDATAKIT_ANNOUNCE_URL=$ANNOUNCE_URL (in a systemd unit: Environment=DBDATAKIT_ANNOUNCE_URL=$ANNOUNCE_URL). A system install (--system, as root) writes that as a drop-in for the $SERVICE_NAME service."
  fi
fi
