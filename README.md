# Black Hole

Black Hole is a Bitcoin wallet for Linux that does two things: WabiSabi coinjoins and Tor. It is a stripped-down fork of [Wasabi Wallet](https://github.com/WalletWasabi/WalletWasabi).

## What it does

- **Full node only.** The wallet reads blocks, the mempool, fee estimates and broadcasts transactions through the RPC interface of your own Bitcoin full node. No third-party service is contacted for blockchain data.
- **Taproot only.** The wallet receives on Taproot (BIP86) addresses. It can pay to any address type.
- **SLIP39 backups.** A new wallet is backed up as SLIP39 shares, and every word is confirmed at creation. A password encrypts the wallet file; it is not part of the backup.
- **Single-round coinjoin.** You pick the coins, the wallet joins one round and stops. Every output registration uses a new address, and addresses from failed rounds are never reused.
- **Manual coin selection.** You choose the coins for every send and every coinjoin.
- **One wallet** per data folder.

## Requirements

- Linux
- [.NET 11.0 SDK](https://dotnet.microsoft.com/download)
- A Bitcoin full node with its RPC interface enabled
- A WabiSabi coordinator to coinjoin with (`BlackHole.Coordinator` in this repository is one)

## Build and run

```sh
git clone https://github.com/Kruwed/BlackHole.git
cd BlackHole
dotnet build BlackHole.slnx
dotnet run --project BlackHole.Fluent.Desktop
```

Set the address and credentials of your node in the Bitcoin tab of the settings, and the coordinator in the Coordinator tab.

The data folder is `~/.blackhole/client`. Wallet files of Wasabi Wallet are not compatible.

To run without a user interface, see [BlackHole.Daemon](BlackHole.Daemon/README.md). To control the wallet from scripts, see [Contrib/CLI](Contrib/CLI/README.md).

## Tests

```sh
dotnet test --project BlackHole.Tests --filter-namespace "*UnitTests*"
dotnet test --project BlackHole.IntegrationTests
```

The integration tests start a regtest `bitcoind`. `Contrib/Tests/regtest-coinjoin-test.sh` runs a complete coinjoin between several wallets and a coordinator on regtest.

## License

MIT, see [LICENSE.md](LICENSE.md). Black Hole is built on the work of the Wasabi Wallet developers.
