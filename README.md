# Black Hole

Black Hole is a Bitcoin wallet for Linux that does two things: WabiSabi coinjoins and Tor. It is a stripped-down fork of [Wasabi Wallet](https://github.com/WalletWasabi/WalletWasabi).

## What it does

- **Full node only.** The wallet reads blocks, the mempool, fee estimates and broadcasts transactions through the RPC interface of your own Bitcoin full node. No third-party service is contacted for blockchain data.
- **Taproot only.** The wallet receives on Taproot (BIP86) addresses. It can pay to any address type.
- **SLIP39 backups.** A new wallet is backed up as SLIP39 shares, and every word is confirmed at creation. A password encrypts the wallet file; it is not part of the backup.
- **Single-round coinjoin.** You pick the coins, the wallet joins one round and stops. Every output registration uses a new address, and addresses from failed rounds are never reused.
- **Manual coin selection.** You choose the coins for every send and every coinjoin.
- **One wallet** per data folder.

## Built-in Bitcoin Core node

Black Hole ships with Bitcoin Core 32.1. On the first start, before the wallet is set up, choose "Create a Node" and the node starts to synchronize right away ("Connect to Node" asks for the RPC interface of a node that you already run). Later, turn on "Run the built-in Bitcoin Core node" in the Bitcoin tab of the settings (or start with `--runbitcoinnode=true`) and the wallet starts the node and synchronizes with it, with nothing else to configure. The node runs while Black Hole or its daemon runs. The node, the coinjoin coordinator and the coinjoin settings can be changed in the settings while the application runs. Only the network and the Tor settings need a restart.

The node is not configurable on purpose:

- **Tor only.** It connects to onion peers through Black Hole's Tor and accepts connections on its own onion service only. Tor must be enabled.
- **Not pruned.** It keeps the whole blockchain. Plan for about 1 TB of disk space (Bitcoin Core estimates 897 GB before the indexes); the folder can be changed in the settings (`--bitcoinnodedatadir`).
- **Fully indexed.** Compact block filters, the transaction index, the coin statistics index and the output spender index are built.
- **Private broadcast.** Transactions are sent over short-lived Tor connections (`-privatebroadcast`, an experimental feature of Bitcoin Core).

The first synchronization takes days, especially over Tor.

## Requirements

- Linux
- [.NET 11.0 SDK](https://dotnet.microsoft.com/download)
- A Bitcoin full node with its RPC interface enabled, or the built-in one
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
