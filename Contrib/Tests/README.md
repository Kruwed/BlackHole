# Regtest CoinJoin Testing Script

This bash script tests the coinjoin functionality end-to-end in a local Bitcoin regtest environment. It starts a Bitcoin full node, a coordinator and several wallet daemons that take part in the same coinjoin.

## Overview

The script performs the following operations:

1. Starts a Bitcoin Core node in regtest mode
2. Generates initial blocks to create spendable coins
3. Starts a coordinator
4. Starts several wallet daemons. Every daemon has a single wallet and learns everything about the blockchain from the RPC interface of the Bitcoin node
5. Creates the wallets (the backup is made of SLIP39 shares) and funds their Taproot addresses
6. Queues a payment to a P2WPKH address in one wallet and to a P2PKH address in another
7. Starts a single round coinjoin in every wallet with explicitly selected coins
8. Waits until the coordinator broadcasts the coinjoin transaction
9. Checks that every wallet stopped coinjoining after the transaction, that no address was reused and that both payments were made in the coinjoin

## Prerequisites

`bitcoind`, `curl`, `jq` and the .NET SDK. `bitcoin-cli` is not needed.

## Configuration

The script uses the following default configuration. All of them can be overridden with environment variables:

- `BITCOIND` - `bitcoind` - Bitcoin Core executable
- `BASE_DIR` - `/tmp/blackhole-regtest-coinjoin` - Directory of all the data of the test (it is deleted when the test starts)
- `BITCOIN_RPC_PORT` - `18443` - Bitcoin RPC port
- `BITCOIN_P2P_PORT` - `18444` - Bitcoin P2P port
- `COORDINATOR_PORT` - `37126` - Coordinator port
- `FIRST_WALLET_RPC_PORT` - `37130` - RPC port of the first wallet daemon, the next daemons use the next ports
- `NUM_WALLETS` - `5` - Number of wallet daemons
- `COINS_PER_WALLET` - `2` - Number of coins every wallet receives and coinjoins
- `TEST_TIMEOUT` - `600` - Timeout in seconds (10 minutes)
- `BUILD` - `yes` - Build the coordinator and the daemon before the test

## Usage

Run it from the root of the repository:

```bash
./Contrib/Tests/regtest-coinjoin-test.sh
```
