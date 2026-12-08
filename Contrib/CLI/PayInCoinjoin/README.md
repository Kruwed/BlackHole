## wpay.sh - Queue Payments

Queue multiple payments with smart denomination suggestions:

```
$ ./wpay.sh
Loading the wallet (this may take a moment)...
Wallet ready.

=== Add Payments ===

Address: bc1pxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxx
Amount (sats): 75000

Standard denominations blend better in coinjoins.

Options:

[L] Send less:  65536 sats  (-9464 sats, -12.62%)
[M] Send more:  100000 sats  (+25000 sats, +33.33%)
[E] Exact amount: 75000 sats  (non-standard)

Choice [L/M/E]: m

Queued: 100000 sats -> bc1pxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxx
Payment ID: 65c21ec1-9865-4cd6-bd67-c2f058a45d24

Add another payment? [Y/n]: n

Done. Run wcj.sh to start coinjoin.
```

The script suggests rounding to standard denominations because they blend in with other coinjoin outputs. A payment of exactly 73,847 sats stands out. A payment of 65,536 sats looks like everyone else's change.


## wcancel.sh - Cancel Payments

Made a mistake? Cancel payments interactively:

```
$ ./wcancel.sh
Loading the wallet (this may take a moment)...
Wallet ready.

=== Pending Payments ===

[1] 100000 sats -> bc1pxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxx
[2] 50000 sats -> tb1qyyyyyyyyyyyyyyyyyyyyyyyyyyyyyyyyyyy

[A] Cancel all
[Q] Quit

Cancel which? 2
Cancelled: 50000 sats -> tb1qyyyyyyyyyyyyyyyyyyyyyyyyyyyyyyyyyyy

Select by number, cancel multiple with 1,3 or 1 3, or cancel all with A.
```

## wcj.sh - Run Coinjoin

Select the coins to coinjoin, start a single round coinjoin with them and see which payments were made:

```
$ ./wcj.sh
Loading the wallet (this may take a moment)...
Wallet ready.

Pending payments:
100000 sats -> bc1pxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxx
50000 sats -> bc1pyyyyyyyyyyyyyyyyyyyyyyyyyyyyyyyyyyyyyyyyyyyyyyyyyyyyyyyyyy

Coins:

  [1] 1000000 sats  b2cc6a4f437d915abfd7b851d382102037c3abe7932138fcfb92bc4b5eddd08c:0
  [2] 5000000 sats  6144f487705096397a39d2f0e7e23dd3e9c13d71e9cfc74b04e633eaf2f32a7a:1

Select the coins to coinjoin (comma-separated numbers, at most 10): 1,2
Wallet password:

=== CoinJoin started ===

[14:45:02] Sent: 50000 sats -> bc1pyyyyyyyyyyyyyyyyyyyyyyyyyyyyyyyyyyyyyyyyyyyyyyyyyyyyyyyyyy
[14:45:02] Sent: 100000 sats -> bc1pxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxx

=== CoinJoin finished ===

Payments still pending:
  (none)
```

The script: - Shows the pending payments - Lets you select the coins that take part in the coinjoin (coins are never selected automatically) - Starts a single round coinjoin - Reports the payments that were made in the coinjoin transaction - Handles Ctrl+C gracefully

A payment is made only if the coins you selected cover it, and its address has to be of a type the coordinator accepts (Taproot). Payments that were not made stay queued for the next coinjoin you start.

## Setup

#### Enable RPC in Black Hole's Config.json:

> "JsonRpcServerEnabled": true

#### Make scripts executable:

> chmod +x wpay.sh wcancel.sh wcj.sh

#### Requirements: curl, jq

#### Typical Workflow

```
./wpay.sh      # Queue your payments
./wcj.sh       # Select coins, start a single round coinjoin, wait for completion
```

That's it. Your payments disappear into the crowd.
