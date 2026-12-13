# Bundled binaries

- `<platform>/Tor`: Tor. Update it with `Contrib/BundledApps/upgrade-tor.sh`.
- `<platform>/bitcoind`: Bitcoin Core, the built-in full node. Update it with `Contrib/BundledApps/upgrade-bitcoin.sh <version>`.

The Bitcoin Core binaries are the unmodified ones of the official release. The upgrade script installs them only if
`SHA256SUMS` is signed by a Bitcoin Core release signing key and the downloaded archives match it.

The binaries must stay executable in git (`git update-index --chmod=+x <file>`), the upgrade scripts take care of it.
