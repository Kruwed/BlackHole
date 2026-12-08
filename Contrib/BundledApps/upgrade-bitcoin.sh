#!/usr/bin/env bash
#
# Downloads, verifies and installs the bitcoind binaries of a Bitcoin Core release.
#
# The binaries are installed in two places:
#   - BlackHole/BundledApps/Binaries/<platform>/bitcoind                   (the node shipped with Black Hole)
#   - BlackHole.IntegrationTests/BundledApps/Binaries/<platform>/bitcoind  (the node used by the integration tests)
#
# Requirements: bash, curl, gpg, sha256sum, tar, git

set -euo pipefail

show_help() {
    cat << 'EOF'
Downloads, verifies and installs the bitcoind binaries of a Bitcoin Core release.

Usage:
    ./upgrade-bitcoin.sh <version> [--force-download]

Example:
    ./upgrade-bitcoin.sh 32.1

The release is accepted only if SHA256SUMS carries a good signature of one of the
release signing keys below and the archives match SHA256SUMS.

See also:
    https://bitcoincore.org/en/download
EOF
    exit 0
}

case "${1:-}" in
    -h|--help|"") show_help ;;
esac

VERSION="$1"
FORCE_DOWNLOAD=false
[[ "${2:-}" == "--force-download" ]] && FORCE_DOWNLOAD=true

DIST_URI="https://bitcoincore.org/bin/bitcoin-core-${VERSION}"

declare -A FILES
FILES[linux-arm64]="bitcoin-${VERSION}-aarch64-linux-gnu.tar.gz"
FILES[linux-x64]="bitcoin-${VERSION}-x86_64-linux-gnu.tar.gz"
PLATFORMS=("linux-arm64" "linux-x64")

# Bitcoin Core release signing keys (Ava Chow and fanquake).
SIGNING_KEYS=("152812300785C96444D3334D17565732E08E5E41" "E777299FC265DD04793070EB944D35F9AC3DB76A")

info() { echo "[INFO]  $*"; }
error() { echo "[ERROR] $*" >&2; exit 1; }

for cmd in curl gpg sha256sum tar git; do
    command -v "$cmd" >/dev/null 2>&1 || error "Required command not found: $cmd"
done

ROOT_DIR=$(realpath "$(dirname "$0")/../..")
TARGET_DIRS=("$ROOT_DIR/BlackHole/BundledApps/Binaries" "$ROOT_DIR/BlackHole.IntegrationTests/BundledApps/Binaries")

WORK_DIR="${TMPDIR:-/tmp}/blackhole-bitcoin-core-${VERSION}"
mkdir -p "$WORK_DIR"
cd "$WORK_DIR"
info "Working in $WORK_DIR"

# ─── Download ────────────────────────────────────────────────────────────────
curl -fsSL -o SHA256SUMS "${DIST_URI}/SHA256SUMS" || error "Failed to download SHA256SUMS"
curl -fsSL -o SHA256SUMS.asc "${DIST_URI}/SHA256SUMS.asc" || error "Failed to download SHA256SUMS.asc"

for platform in "${PLATFORMS[@]}"; do
    fname="${FILES[$platform]}"
    if [[ "$FORCE_DOWNLOAD" == true || ! -f "$fname" ]]; then
        info "Downloading $fname ..."
        curl -fL --progress-bar -o "$fname" "${DIST_URI}/${fname}" || error "Download failed: $fname"
    else
        info "Already downloaded: $fname"
    fi
done

# ─── Verify ──────────────────────────────────────────────────────────────────
# A dedicated keyring is used, so only the release signing keys can produce a good signature.
export GNUPGHOME="$WORK_DIR/gnupg"
rm -rf "$GNUPGHOME"
mkdir -m 700 "$GNUPGHOME"

for key in "${SIGNING_KEYS[@]}"; do
    curl -fsSL -o "$key.gpg" "https://keys.openpgp.org/vks/v1/by-fingerprint/$key" || error "Failed to download the key $key"
    gpg --quiet --import "$key.gpg" 2>/dev/null || error "Failed to import the key $key"
done

good_signatures=$(gpg --status-fd 1 --verify SHA256SUMS.asc SHA256SUMS 2>/dev/null | grep -c "^\[GNUPG:\] VALIDSIG" || true)
if [[ "$good_signatures" -lt 1 ]]; then
    error "SHA256SUMS is not signed by any of the release signing keys."
fi
info "SHA256SUMS carries $good_signatures good signature(s) of the release signing keys"

for platform in "${PLATFORMS[@]}"; do
    grep " ${FILES[$platform]}\$" SHA256SUMS | sha256sum -c --quiet - || error "Checksum mismatch: ${FILES[$platform]}"
done
info "All checksums OK"

# ─── Install ─────────────────────────────────────────────────────────────────
for platform in "${PLATFORMS[@]}"; do
    rm -rf "extracted-$platform"
    mkdir "extracted-$platform"
    tar -xzf "${FILES[$platform]}" -C "extracted-$platform" "bitcoin-${VERSION}/bin/bitcoind"

    for target in "${TARGET_DIRS[@]}"; do
        mkdir -p "$target/$platform"
        cp "extracted-$platform/bitcoin-${VERSION}/bin/bitcoind" "$target/$platform/bitcoind"
        chmod +x "$target/$platform/bitcoind"
        git -C "$ROOT_DIR" update-index --chmod=+x "$target/$platform/bitcoind" 2>/dev/null || true
        info "Installed $target/$platform/bitcoind"
    done
done

echo ""
echo "Done. Bitcoin Core ${VERSION} is installed."
