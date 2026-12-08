#!/usr/bin/env bash

# CoinJoin Payment Runner
# Lets you select the coins to coinjoin, starts a single round coinjoin with them and reports the payments made in it

function config_extract() {
  jq -r "$1" ~/.blackhole/client/Config.json
}

RPC_CREDENTIALS=$(config_extract '.JsonRpcUser + ":" + .JsonRpcPassword')
RPC_ENDPOINT=$(config_extract '.JsonRpcServerPrefixes[0]')
BASIC_AUTH=$([ "$RPC_CREDENTIALS" == ":" ] && echo "" || echo "--user ${RPC_CREDENTIALS}")

# Check RPC connection
status=$(curl -s $BASIC_AUTH --connect-timeout 3 -d '{"jsonrpc":"2.0","id":"1","method":"getstatus"}' "$RPC_ENDPOINT" 2>/dev/null)
if [ -z "$status" ]; then
    echo "Error: Cannot connect to Black Hole RPC at $RPC_ENDPOINT"
    echo "Make sure Black Hole is running and RPC is enabled in Config.json"
    exit 1
fi

# Load the wallet if not already loaded
echo ""
echo "Loading the wallet (this may take a moment)..."
load_result=$(curl -s $BASIC_AUTH -d '{"jsonrpc":"2.0","id":"1","method":"loadwallet","params":[]}' "$RPC_ENDPOINT")
load_error=$(echo "$load_result" | jq -r '.error.message // empty')

if [ -n "$load_error" ] && [[ "$load_error" != *"already"* ]]; then
    echo "Error loading wallet: $load_error"
    exit 1
fi
echo "Wallet ready."

# Handle Ctrl+C gracefully
cleanup() {
    echo ""
    echo "Stopping coinjoin..."
    curl -s $BASIC_AUTH -d '{"jsonrpc":"2.0","id":"1","method":"stopcoinjoin"}' "$RPC_ENDPOINT" > /dev/null
    echo "CoinJoin stopped."
    exit 0
}
trap cleanup SIGINT

get_pending() {
    curl -s $BASIC_AUTH -d '{"jsonrpc":"2.0","id":"1","method":"listpaymentsincoinjoin"}' "$RPC_ENDPOINT" \
        | jq '[.result[] | select(.state[0].status == "Pending")] | sort_by(.address)'
}

show_pending() {
    local payments="$1"
    local count=$(echo "$payments" | jq 'length')
    if [ "$count" -eq 0 ]; then
        echo "  (none)"
    else
        echo "$payments" | jq -r '.[] | "  \(.amount) sats -> \(.address)"'
    fi
}

# Show initial state
echo ""
echo ""
echo "Pending payments:"
prev=$(get_pending)
show_pending "$prev"
prev_count=$(echo "$prev" | jq 'length')

if [ "$prev_count" -eq 0 ]; then
    echo ""
    read -p "No pending payments. Start coinjoin anyway? [y/N]: " confirm
    if [[ "${confirm^^}" != "Y" ]]; then
        exit 0
    fi
fi

# Coins are never selected automatically: the user selects the coins to coinjoin.
coins=$(curl -s $BASIC_AUTH -d '{"jsonrpc":"2.0","id":"1","method":"listunspentcoins"}' "$RPC_ENDPOINT" | jq '[.result[] | select(.confirmed == true)]')
coin_count=$(echo "$coins" | jq 'length')

if [ "$coin_count" -eq 0 ]; then
    echo "There is no confirmed coin to coinjoin."
    exit 1
fi

echo ""
echo "Coins:"
echo ""
for i in $(seq 0 $((coin_count - 1))); do
    echo "$coins" | jq -r ".[$i] | \"  [$((i + 1))] \(.amount) sats  \(.txid):\(.index)\""
done
echo ""
read -p "Select the coins to coinjoin (comma-separated numbers, at most 10): " coin_choice

selected="[]"
for sel in $(echo "$coin_choice" | tr ',' ' '); do
    idx=$((sel - 1))
    if ! [[ "$sel" =~ ^[0-9]+$ ]] || [ "$idx" -lt 0 ] || [ "$idx" -ge "$coin_count" ]; then
        echo "Invalid selection: $sel"
        exit 1
    fi
    selected=$(echo "$selected" | jq -c --argjson coin "$(echo "$coins" | jq -c ".[$idx] | {transactionid: .txid, index: .index}")" '. + [$coin]')
done

if [ "$(echo "$selected" | jq 'length')" -eq 0 ]; then
    echo "No coin was selected."
    exit 1
fi

read -s -p "Wallet password: " wallet_password
echo ""

# Start the single round coinjoin
start_request=$(jq -c -n --argjson coins "$selected" --arg password "$wallet_password" '{jsonrpc: "2.0", id: "1", method: "startcoinjoin", params: [$coins, $password]}')
start_error=$(curl -s $BASIC_AUTH -d "$start_request" "$RPC_ENDPOINT" | jq -r '.error.message // empty')
if [ -n "$start_error" ]; then
    echo "Error starting coinjoin: $start_error"
    exit 1
fi
echo ""
echo "=== CoinJoin started ==="
echo ""

get_coinjoin_status() {
    curl -s $BASIC_AUTH -d '{"jsonrpc":"2.0","id":"1","method":"getwalletinfo"}' "$RPC_ENDPOINT" | jq -r '.result.coinjoinStatus'
}

prev_addrs=$(echo "$prev" | jq -r '.[].address' | sort)

# The coinjoin is over after a single coinjoin transaction: wait until the wallet is idle again.
sleep 10
while [ "$(get_coinjoin_status)" != "Idle" ]; do
    sleep 30
done

curr=$(get_pending)
curr_addrs=$(echo "$curr" | jq -r '.[].address' | sort)

for addr in $prev_addrs; do
    if ! echo "$curr_addrs" | grep -q "^${addr}$"; then
        amount=$(echo "$prev" | jq -r ".[] | select(.address == \"$addr\") | .amount")
        echo "[$(date +%H:%M:%S)] Sent: $amount sats -> $addr"
    fi
done

echo ""
echo "=== CoinJoin finished ==="
echo ""
echo "Payments still pending:"
show_pending "$curr"
