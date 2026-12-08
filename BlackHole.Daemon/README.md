Black Hole Daemon
=============

Black Hole daemon is a _headless_ Black Hole wallet designed to minimize the usage of resources (CPU, GPU, Memory, Bandwidth) with the goal of
making it more suitable for running all the time in the background.

## Configuration

All configuration options available via `Config.json` file are also available as command line arguments and environment variables:

### Command Line and Environment variables

* Command line switches have the form `--switch_name=value` where _switch_name_ is the same name that is used in the config file (case insensitive).
* Environment variables have the form `BLACKHOLE_SWITCHNAME` where _SWITCHNAME_ is the same name that is used in the config file.

A few examples:

| Config file                | Command line                | Environment variable             |
|----------------------------|-----------------------------|----------------------------------|
| Network: "RegTest"         | --network=regtest           | BLACKHOLE_NETWORK=regtest           |
| JsonRpcServerEnabled: true | --jsonrpcserverenabled=true | BLACKHOLE_JSONRPCSERVERENABLED=true |
| UseTor: true               | --usetor=true               | BLACKHOLE_USETOR=true               |

### Values precedence

* **Values passed by command line arguments** have the highest precedence and override values in environment variables and those specified in config files.
* **Values stored in environment variables** have higher precedence than those in config file and lower precedence than the ones pass by command line.
* **Values stored in config file** have the lower precedence.

### Special values

There are a few special switches that are not present in the `Config.json` file and are only available using command line and/or variable environment:

* **LogLevel** to specify the level of detail used during logging
* **DataDir** to specify the path to the directory used during runtime.
* **LoadWallet** to instruct blackhole to load the wallet automatically after started.

### Examples

Run Black Hole on the regtest Bitcoin network with Tor disabled and accept JSON RPC calls. Store everything in `$HOME/temp/blackhole-1`.
The wallet learns everything about the blockchain from the RPC interface of your Bitcoin full node, so it has to be configured.

```bash
$ blackhole.daemon --usetor=false --datadir="$HOME/temp/blackhole-1" --network=regtest --jsonrpcserverenabled=true --bitcoinrpcendpoint=http://127.0.0.1:18443 --bitcoinrpccredentialstring=user:password
```

Run Black Hole Daemon on the regtest Bitcoin network.

```bash
$ BLACKHOLE_NETWORK=regtest blackhole.daemon
```

Run Black Hole and load the wallet:

```bash
$ blackhole.daemon --loadwallet
```

### Version

```bash
$ blackhole.daemon --version
Black Hole Daemon 2.0.3.0
```

### Usage

To interact with the daemon, use the RPC server through the [wcli script](../Contrib/CLI), its README lists the commands.
