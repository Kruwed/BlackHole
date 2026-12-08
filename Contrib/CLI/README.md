# Black Hole CLI

A bash script for effortless interaction with the RPC server of the wallet.

USAGE:

```bash
$ ./wcli.sh command [ARGS,...]
```

There is a single wallet, so no wallet has to be selected.

## Commands

| Command | Parameters | Description |
| --- | --- | --- |
| `getstatus` | | Status of Tor, of the Bitcoin full node and of the wallet synchronization. |
| `createwallet` | `password` `[threshold]` `[shares]` | Creates the wallet and returns its SLIP39 backup shares. The password only encrypts the wallet file, it is not part of the backup. |
| `recoverwallet` | `[shares]` `[password]` | Recovers the wallet from its SLIP39 shares. |
| `loadwallet` | | Loads the wallet and synchronizes it with the Bitcoin full node. |
| `getwalletinfo` | | Information about the wallet. |
| `getnewaddress` | | Returns a Taproot address that was never handed out before. |
| `listunspentcoins` | | Lists the unspent coins. |
| `listcoins` | | Lists all the coins. |
| `listkeys` | | Lists the keys of the wallet. |
| `gethistory` | | Lists the transactions of the wallet. |
| `getfeerates` | | Fee rate estimations. |
| `build` | `payments` `coins` `[feeTarget]` `[feeRate]` `[password]` | Builds a transaction that spends exactly the given coins. |
| `send` | `payments` `coins` `[feeTarget]` `[feeRate]` `[password]` | Builds and broadcasts a transaction that spends exactly the given coins. |
| `broadcast` | `txHex` | Broadcasts a transaction. |
| `speeduptransaction` | `txId` `[password]` | Builds a transaction that speeds up an unconfirmed one. |
| `canceltransaction` | `txId` `[password]` | Builds a transaction that cancels an unconfirmed one. |
| `startcoinjoin` | `coins` `[password]` | Starts a single round coinjoin with the given coins. It stops after one coinjoin transaction. |
| `stopcoinjoin` | | Stops the coinjoin. |
| `payincoinjoin` | `address` `amount` `[password]` | Queues a payment that is made in a coinjoin. |
| `listpaymentsincoinjoin` | | Lists the payments queued for coinjoins. |
| `cancelpaymentincoinjoin` | `paymentId` | Cancels a queued payment. |
| `stop` | | Stops the application. |

Coins are never selected automatically: `build`, `send` and `startcoinjoin` need the list of coins to use.
A coin is given as `{"transactionid": "<txid>", "index": <n>}`.

## Examples

```bash
$ ./wcli.sh getstatus

{
  "torStatus": "Running",
  "onionService": "Unavailable",
  "bestBlockchainHeight": "931204",
  "walletHeight": "931204",
  "network": "Main"
}
```

```bash
$ ./wcli.sh createwallet "my password"

[
  "academic acid academic acne ... (20 words)"
]
```

Write the 20 words down: they are the backup of the wallet and they are not shown again.

To split the backup into several shares, give a threshold and a number of shares. With `createwallet "my password" 2 3` three sets of 20 words are returned and any 2 of them recover the wallet.

```bash
$ ./wcli.sh getwalletinfo

{
  "walletName": "Wallet",
  "walletFile": "/home/user/.blackhole/client/Wallets/Wallet.json",
  "state": "Started",
  "masterKeyFingerprint": "d415c529",
  "isWatchOnly": false,
  "accounts": [
    {
      "name": "taproot",
      "publicKey": "xpub6CVGimU14EWpRjZnbLGDp6uH5St5HWZTcMapVkhb8tWuajRcg99HMbxtSQ9CpSnVHoNGMHMwx3FigonS85iuNmrNEbb2wecB15q1XHTs3br",
      "keyPath": "m/86'/0'/0'"
    }
  ],
  "balance": 198738301,
  "coinjoinStatus": "Idle"
}
```

```bash
$ ./wcli.sh getnewaddress

{
  "address": "bc1pe0n4c5k9lau5lpcdx2yutarjqm4agcm8zc35n46vktwfmvemmupqvjctkz",
  "keyPath": "86'/0'/0'/0/58",
  "publicKey": "0371795cd2353da445549c88e195964d143d0d127435ed834620a58963394d73f0",
  "scriptPubKey": "5120cbe75c52c5ff794f870d3289c5f47206ebd46367162349d74cb2dc9db33bdf02"
}
```

```bash
$ ./wcli.sh listunspentcoins

txid                                                              index  amount    confirmed  confirmations  keypath          address
b2cc6a4f437d915abfd7b851d382102037c3abe7932138fcfb92bc4b5eddd08c  0      1000000   true       120            86'/0'/0'/0/3    bc1p...
6144f487705096397a39d2f0e7e23dd3e9c13d71e9cfc74b04e633eaf2f32a7a  1      5000000   true       7              86'/0'/0'/1/12   bc1p...
```

Start a single round coinjoin with both coins:

```bash
$ ./wcli.sh startcoinjoin '[{"transactionid":"b2cc6a4f437d915abfd7b851d382102037c3abe7932138fcfb92bc4b5eddd08c","index":0},{"transactionid":"6144f487705096397a39d2f0e7e23dd3e9c13d71e9cfc74b04e633eaf2f32a7a","index":1}]' '"my password"'
```
