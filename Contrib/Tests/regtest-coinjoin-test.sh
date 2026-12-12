#!/usr/bin/env bash

# End-to-end coinjoin test on regtest.
#
# It starts a Bitcoin full node, a coordinator and several wallet daemons (every daemon has a single wallet),
# funds the wallets and makes them take part in a single round coinjoin with the coins that are selected here.
#
# Requirements: bitcoind, curl, jq and the .NET SDK. Run it from the root of the repository.

set -e

# Configuration (can be overridden with environment variables)
BITCOIND="${BITCOIND:-bitcoind}"
BASE_DIR="${BASE_DIR:-/tmp/blackhole-regtest-coinjoin}"
BITCOIN_RPC_PORT="${BITCOIN_RPC_PORT:-18443}"
BITCOIN_P2P_PORT="${BITCOIN_P2P_PORT:-18444}"
COORDINATOR_PORT="${COORDINATOR_PORT:-37126}"
FIRST_WALLET_RPC_PORT="${FIRST_WALLET_RPC_PORT:-37130}"
NUM_WALLETS="${NUM_WALLETS:-5}"
COINS_PER_WALLET="${COINS_PER_WALLET:-2}"
TEST_TIMEOUT="${TEST_TIMEOUT:-600}"
BUILD="${BUILD:-yes}"

BITCOIN_DATADIR="$BASE_DIR/bitcoin"
COORDINATOR_DATADIR="$BASE_DIR/coordinator"
COORDINATOR_LOGFILE="$COORDINATOR_DATADIR/Logs.txt"
BLACKHOLE_JSONRPC_USER="blackhole_rpc_user"
BLACKHOLE_JSONRPC_PASSWORD="blackhole_rpc_password"
WALLET_PASSWORD="regtest wallet password"

# Colors for output
RED='\033[0;31m'
GREEN='\033[0;32m'
YELLOW='\033[1;33m'
NC='\033[0m' # No Color

PIDS=()

cleanup() {
  for pid in "${PIDS[@]}"; do
    kill "$pid" 2>/dev/null || true
  done
  bitcoin_rpc stop > /dev/null 2>&1 || true
}
trap cleanup EXIT

# Calls the RPC interface of the Bitcoin full node: bitcoin_rpc <method> [<params as JSON array>] [<wallet>]
bitcoin_rpc() {
  local method="$1"
  local params="${2:-[]}"
  local wallet="${3:-}"
  local url="http://127.0.0.1:$BITCOIN_RPC_PORT/"
  if [[ -n "$wallet" ]]; then
    url="${url}wallet/$wallet"
  fi

  local response
  response=$(curl -s -u regtest:regtest -H "Content-Type: text/plain" \
    -d "{\"jsonrpc\":\"1.0\",\"id\":\"test\",\"method\":\"$method\",\"params\":$params}" "$url") || return 1

  # The node is not listening yet, it is still warming up or the call failed.
  if [[ "$(echo "$response" | jq -r 'if type == "object" then .error else "invalid" end' 2>/dev/null)" != "null" ]]; then
    echo -e "${RED}Bitcoin node: '$method' failed: $(echo "$response" | jq -r '.error.message' 2>/dev/null)${NC}" >&2
    return 1
  fi

  echo "$response" | jq -c '.result'
}

mine_blocks() {
  local address
  address=$(bitcoin_rpc getnewaddress '[]' default | jq -r '.')
  bitcoin_rpc generatetoaddress "[$1, \"$address\"]" > /dev/null
}

# Calls the RPC interface of a wallet daemon: blackhole_rpc <wallet index> <method> [<params as JSON array>]
blackhole_rpc() {
  local index="$1"
  local method="$2"
  local params="${3:-[]}"
  local port=$((FIRST_WALLET_RPC_PORT + index))

  local response
  response=$(curl -s -u "${BLACKHOLE_JSONRPC_USER}:${BLACKHOLE_JSONRPC_PASSWORD}" -H "Content-Type: application/json" \
    -d "{\"jsonrpc\":\"2.0\",\"id\":\"1\",\"method\":\"$method\",\"params\":$params}" "http://127.0.0.1:${port}/") || return 1

  # The daemon is not listening yet or it did not answer with JSON.
  if ! echo "$response" | jq -e 'type == "object"' > /dev/null 2>&1; then
    return 1
  fi

  local error
  error=$(echo "$response" | jq -r '.error.message // empty' 2>/dev/null)
  if [[ -n "$error" ]]; then
    echo -e "${RED}Wallet $index: '$method' failed: $error${NC}" >&2
    return 1
  fi

  echo "$response" | jq -c '.result'
}

wait_until() {
  local description="$1"
  local timeout="$2"
  shift 2

  for (( t = 0; t < timeout; t++ )); do
    if "$@" > /dev/null 2>&1; then
      return 0
    fi
    sleep 1
  done

  echo -e "${RED}Timeout: $description${NC}"
  exit 1
}

rm -rf "$BASE_DIR"
mkdir -p "$BITCOIN_DATADIR" "$COORDINATOR_DATADIR"

#---------------------------------------------------------------------------------
echo -e "${YELLOW}Starting Bitcoin node in regtest...${NC}"

"$BITCOIND" \
  -regtest \
  -datadir="$BITCOIN_DATADIR" \
  -rpcport="$BITCOIN_RPC_PORT" \
  -port="$BITCOIN_P2P_PORT" \
  -server \
  -rpcuser=regtest \
  -rpcpassword=regtest \
  -fallbackfee=0.0001 \
  -listen=0 \
  -daemon > /dev/null

wait_until "Bitcoin RPC is not ready." 60 bitcoin_rpc getblockchaininfo
echo -e "${GREEN}✓ Bitcoin node started${NC}"

bitcoin_rpc createwallet '["default"]' > /dev/null
echo -e "${YELLOW}Generating initial blocks...${NC}"
mine_blocks 150

#---------------------------------------------------------------------------------
if [[ "$BUILD" == "yes" ]]; then
  echo -e "${YELLOW}Building the coordinator and the daemon...${NC}"
  dotnet build BlackHole.Coordinator > /dev/null 2>&1 || { echo -e "${RED}Failed to build the coordinator.${NC}"; exit 1; }
  dotnet build BlackHole.Daemon > /dev/null 2>&1 || { echo -e "${RED}Failed to build the daemon.${NC}"; exit 1; }
fi

#---------------------------------------------------------------------------------
echo -e "${YELLOW}Starting the coordinator...${NC}"

cat > "$COORDINATOR_DATADIR/Config.json" << EOF
{
  "Network": "RegTest",
  "MainNetBitcoinRpcUri": "http://localhost:$BITCOIN_RPC_PORT",
  "SignetBitcoinRpcUri": "http://localhost:$BITCOIN_RPC_PORT",
  "RegTestBitcoinRpcUri": "http://localhost:$BITCOIN_RPC_PORT",
  "BitcoinRpcConnectionString": "regtest:regtest",
  "ConfirmationTarget": 108,
  "DoSSeverity": "0.10",
  "DoSMinTimeForFailedToVerify": "31d 0h 0m 0s",
  "DoSMinTimeForCheating": "1d 0h 0m 0s",
  "DoSPenaltyFactorForDisruptingConfirmation": 0.2,
  "DoSPenaltyFactorForDisruptingSigning": 1,
  "DoSPenaltyFactorForDisruptingByDoubleSpending": 3,
  "DoSMinTimeInPrison": "0d 0h 20m 0s",
  "MinRegistrableAmount": "0.00005",
  "MaxRegistrableAmount": "43000.00",
  "AllowNotedInputRegistration": true,
  "StandardInputRegistrationTimeout": "0d 0h 3m 0s",
  "BlameInputRegistrationTimeout": "0d 0h 3m 0s",
  "ConnectionConfirmationTimeout": "0d 0h 1m 0s",
  "OutputRegistrationTimeout": "0d 0h 0m 40s",
  "TransactionSigningTimeout": "0d 0h 1m 0s",
  "FailFastOutputRegistrationTimeout": "0d 0h 3m 0s",
  "RoundExpiryTimeout": "0d 0h 5m 0s",
  "MaxInputCountByRound": $((NUM_WALLETS * COINS_PER_WALLET)),
  "MinInputCountByRoundMultiplier": 0.5,
  "MinInputCountByBlameRoundMultiplier": 0.4,
  "RoundDestroyerThreshold": 375,
  "CoordinatorExtPubKey": "",
  "CoordinatorExtPubKeyCurrentDepth": 1,
  "RoundParallelization": 1,
  "CoordinatorIdentifier": "CoinJoinCoordinatorIdentifier",
  "AllowP2trInputs": true,
  "AllowP2trOutputs": true,
  "DelayTransactionSigning": false,
  "AnnouncerConfig": {
    "CoordinatorName": "Coordinator",
    "IsEnabled": false,
    "CoordinatorDescription": "WabiSabi Coinjoin Coordinator",
    "CoordinatorUri": "https://api.example.com/",
    "AbsoluteMinInputCount": 21,
    "ReadMoreUri": "https://api.example.com/",
    "RelayUris": [
      "wss://relay.primal.net"
    ],
    "Key": "nsec1wax9zrs4r8g57767760j3drg87hgm5mwqtecznxtarrt9zsl6fhqyfdh7l"
  },
  "PublishAsOnionService": false,
  "OnionServicePrivateKey": null
}
EOF

ASPNETCORE_HTTP_PORTS="$COORDINATOR_PORT" dotnet run --no-build --project BlackHole.Coordinator -- \
  --datadir="$COORDINATOR_DATADIR" &> "$COORDINATOR_DATADIR/stdout.log" &
PIDS+=($!)

# Any HTTP response means that the coordinator is listening.
wait_until "The coordinator did not start." 120 curl -s -o /dev/null "http://127.0.0.1:$COORDINATOR_PORT/"
echo -e "${GREEN}✓ Coordinator started (directory: $COORDINATOR_DATADIR)${NC}"

#---------------------------------------------------------------------------------
echo -e "${YELLOW}Starting $NUM_WALLETS wallet daemons...${NC}"

for (( i = 0; i < NUM_WALLETS; i++ )); do
  WALLET_DATADIR="$BASE_DIR/wallet$i"
  mkdir -p "$WALLET_DATADIR"

  # The wallet learns everything about the blockchain from the RPC interface of the Bitcoin full node.
  dotnet run --no-build --project BlackHole.Daemon -- \
    --loglevel=debug \
    --network=regtest \
    --coordinatoruri="http://127.0.0.1:$COORDINATOR_PORT" \
    --bitcoinrpcendpoint="http://127.0.0.1:$BITCOIN_RPC_PORT/" \
    --bitcoinrpccredentialstring="regtest:regtest" \
    --datadir="$WALLET_DATADIR" \
    --jsonrpcserverenabled=true \
    --jsonrpcserverprefixes="http://127.0.0.1:$((FIRST_WALLET_RPC_PORT + i))/" \
    --jsonrpcuser="$BLACKHOLE_JSONRPC_USER" \
    --jsonrpcpassword="$BLACKHOLE_JSONRPC_PASSWORD" \
    --maxcoinjoinminingfeerate=500 \
    --absolutemininputcount=4 \
    --usetor="disabled" &> "$WALLET_DATADIR/stdout.log" &
  PIDS+=($!)
done

for (( i = 0; i < NUM_WALLETS; i++ )); do
  wait_until "Wallet daemon $i did not start." 120 blackhole_rpc "$i" getstatus
done
echo -e "${GREEN}✓ Wallet daemons started${NC}"

#---------------------------------------------------------------------------------
echo -e "${YELLOW}Creating and funding the wallets...${NC}"

is_wallet_loaded() {
  [[ "$(blackhole_rpc "$1" getwalletinfo | jq -r '.loaded')" == "true" ]]
}

for (( i = 0; i < NUM_WALLETS; i++ )); do
  # The backup of the wallet is a single SLIP39 share by default. The password only encrypts the wallet file.
  shares=$(blackhole_rpc "$i" createwallet "[\"$WALLET_PASSWORD\"]")
  if [[ "$(echo "$shares" | jq 'length')" -ne 1 ]]; then
    echo -e "${RED}Wallet $i: a single backup share was expected.${NC}"
    exit 1
  fi

  # The daemon loads the wallet in the background, so the call returns before the wallet can hand out an address.
  blackhole_rpc "$i" loadwallet > /dev/null
  wait_until "Wallet $i was not loaded." 120 is_wallet_loaded "$i"

  for (( c = 0; c < COINS_PER_WALLET; c++ )); do
    address=$(blackhole_rpc "$i" getnewaddress | jq -r '.address')
    if [[ "$address" != bcrt1p* ]]; then
      echo -e "${RED}Wallet $i: '$address' is not a Taproot address.${NC}"
      exit 1
    fi
    bitcoin_rpc sendtoaddress "[\"$address\", 1.0]" default > /dev/null
  done
done

mine_blocks 1

has_confirmed_coins() {
  [[ "$(blackhole_rpc "$1" listunspentcoins | jq '[.[] | select(.confirmed == true)] | length')" -eq "$COINS_PER_WALLET" ]]
}

for (( i = 0; i < NUM_WALLETS; i++ )); do
  wait_until "Wallet $i did not find its coins." 120 has_confirmed_coins "$i"
done
echo -e "${GREEN}✓ Wallets created and funded${NC}"

#---------------------------------------------------------------------------------
echo -e "${YELLOW}Starting the coinjoins...${NC}"

# Payments made in a coinjoin can go to addresses that are not Taproot: wallet 0 pays to a P2WPKH
# address and wallet 1 to a P2PKH address of the Bitcoin node's own wallet.
PAYMENT_SATS=5000000
PAYMENT_ADDRESSES=()
PAYMENT_ADDRESS_TYPES=("bech32" "legacy")
for (( i = 0; i < ${#PAYMENT_ADDRESS_TYPES[@]} && i < NUM_WALLETS; i++ )); do
  payment_address=$(bitcoin_rpc getnewaddress "[\"\", \"${PAYMENT_ADDRESS_TYPES[$i]}\"]" default | jq -r '.')
  PAYMENT_ADDRESSES+=("$payment_address")
  blackhole_rpc "$i" payincoinjoin "[\"$payment_address\", $PAYMENT_SATS, \"$WALLET_PASSWORD\"]" > /dev/null
done

for (( i = 0; i < NUM_WALLETS; i++ )); do
  # Coins are never selected automatically: the coins to coinjoin are given explicitly.
  coins=$(blackhole_rpc "$i" listunspentcoins | jq -c '[.[] | {transactionid: .txid, index: .index}]')
  echo "$coins" > "$BASE_DIR/wallet$i/coins-before.json"
  blackhole_rpc "$i" listunspentcoins | jq -r '.[].address' | sort > "$BASE_DIR/wallet$i/addresses-before.txt"
  blackhole_rpc "$i" startcoinjoin "[$coins, \"$WALLET_PASSWORD\"]" > /dev/null
done
echo -e "${GREEN}✓ Coinjoin started by all the wallets${NC}"

echo -e "${YELLOW}Waiting for the coinjoin transaction...${NC}"
wait_until "No coinjoin after $TEST_TIMEOUT seconds." "$TEST_TIMEOUT" grep -q "Successfully broadcast the coinjoin" "$COORDINATOR_LOGFILE"
echo -e "${GREEN}✓ WE HAVE A COINJOIN!!!!${NC}"

mine_blocks 1

#---------------------------------------------------------------------------------
echo -e "${YELLOW}Checking the wallets...${NC}"

is_coinjoin_over() {
  local index="$1"
  local spent
  spent=$(jq -r '.[].transactionid' "$BASE_DIR/wallet$index/coins-before.json" | sort -u)
  local unspent
  unspent=$(blackhole_rpc "$index" listunspentcoins | jq -r '.[] | select(.confirmed == true) | .txid' | sort -u)

  # The wallet has confirmed coins and none of them is one of the registered coins.
  [[ -n "$unspent" ]] && [[ -z "$(comm -12 <(echo "$spent") <(echo "$unspent"))" ]] \
    && [[ "$(blackhole_rpc "$index" getwalletinfo | jq -r '.coinjoinStatus')" == "Idle" ]]
}

for (( i = 0; i < NUM_WALLETS; i++ )); do
  # It is a single round coinjoin: the wallet stops coinjoining after the transaction.
  wait_until "Wallet $i did not finish its coinjoin." 180 is_coinjoin_over "$i"

  # Every output was registered with an address that was never used before.
  blackhole_rpc "$i" listunspentcoins | jq -r '.[].address' | sort > "$BASE_DIR/wallet$i/addresses-after.txt"
  if [[ -n "$(comm -12 "$BASE_DIR/wallet$i/addresses-before.txt" "$BASE_DIR/wallet$i/addresses-after.txt")" ]]; then
    echo -e "${RED}Wallet $i: an address was reused.${NC}"
    exit 1
  fi
  if [[ -n "$(uniq -d "$BASE_DIR/wallet$i/addresses-after.txt")" ]]; then
    echo -e "${RED}Wallet $i: two coinjoin outputs share an address.${NC}"
    exit 1
  fi

  echo -e "${GREEN}✓ Wallet $i: $(wc -l < "$BASE_DIR/wallet$i/addresses-after.txt") coins after the coinjoin, coinjoin stopped${NC}"
done

for (( i = 0; i < ${#PAYMENT_ADDRESSES[@]}; i++ )); do
  received=$(bitcoin_rpc getreceivedbyaddress "[\"${PAYMENT_ADDRESSES[$i]}\", 1]" default)
  if [[ "$(echo "$received" | jq "(. * 100000000 | round) == $PAYMENT_SATS")" != "true" ]]; then
    echo -e "${RED}The ${PAYMENT_ADDRESS_TYPES[$i]} payment of wallet $i was not made in the coinjoin (received: $received BTC).${NC}"
    exit 1
  fi
  echo -e "${GREEN}✓ Wallet $i paid a ${PAYMENT_ADDRESS_TYPES[$i]} address in the coinjoin${NC}"
done

echo -e "${GREEN}✓ Test passed.${NC}"
