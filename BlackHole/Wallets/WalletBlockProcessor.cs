using Microsoft.Extensions.Hosting;
using NBitcoin.RPC;
using BlackHole.BitcoinRpc;
using BlackHole.Blockchain.TransactionProcessing;
using BlackHole.Blockchain.Transactions;
using BlackHole.Services;
using BlackHole.Services.Terminate;

namespace BlackHole.Wallets;

/// <summary>
/// Synchronizes the wallet by downloading every block from the Bitcoin full node and looking for the wallet's transactions in it.
/// </summary>
public class WalletBlockProcessor : BackgroundService
{
	/// <summary>Number of the most recently processed blocks whose hashes are remembered in order to detect reorgs.</summary>
	private const int MaxRememberedBlocks = 300;

	private static readonly TimeSpan PollingPeriod = TimeSpan.FromSeconds(5);
	private static readonly TimeSpan RetryPeriod = TimeSpan.FromSeconds(15);

	public WalletBlockProcessor(
		KeyManager keyManager,
		AllTransactionStore transactionStore,
		TransactionProcessor transactionProcessor,
		IRPCClient? rpcClient,
		ChainTip chainTip,
		EventBus eventBus)
	{
		_keyManager = keyManager;
		_transactionStore = transactionStore;
		_transactionProcessor = transactionProcessor;
		_rpcClient = rpcClient;
		_chainTip = chainTip;
		_eventBus = eventBus;
	}

	private readonly KeyManager _keyManager;
	private readonly AllTransactionStore _transactionStore;
	private readonly TransactionProcessor _transactionProcessor;
	private readonly IRPCClient? _rpcClient;
	private readonly ChainTip _chainTip;
	private readonly EventBus _eventBus;
	private readonly TaskCompletionSource _initialSynchronizationFinished = new(TaskCreationOptions.RunContinuationsAsynchronously);

	/// <summary>Hashes of the blocks that were processed since the application started.</summary>
	private readonly SortedDictionary<uint, uint256> _processedBlocks = new();

	public Task InitialSynchronizationFinished => _initialSynchronizationFinished.Task;

	/// <inheritdoc />
	protected override async Task ExecuteAsync(CancellationToken cancellationToken)
	{
		try
		{
			if (_rpcClient is null)
			{
				Logger.LogError("No Bitcoin full node is configured. The wallet cannot be synchronized until the Bitcoin RPC endpoint is set in the settings.");
				await Task.Delay(Timeout.Infinite, cancellationToken).ConfigureAwait(false);
				return;
			}

			var storedBlocksChecked = false;

			while (!cancellationToken.IsCancellationRequested)
			{
				try
				{
					if (!storedBlocksChecked)
					{
						await UndoStoredBlocksThatWereReorgedAsync(_rpcClient, cancellationToken).ConfigureAwait(false);
						storedBlocksChecked = true;
					}

					var isSynchronized = await ProcessNextBlockAsync(_rpcClient, cancellationToken).ConfigureAwait(false);
					if (isSynchronized)
					{
						if (_keyManager.SkipKeysAfterRecovery())
						{
							Logger.LogInfo($"Wallet was recovered: {KeyManager.RecoverySkippedKeyCount} keys after the last used one were skipped.");
						}

						_initialSynchronizationFinished.TrySetResult();
						await Task.Delay(PollingPeriod, cancellationToken).ConfigureAwait(false);
					}
				}
				catch (Exception ex) when (ex is not OperationCanceledException)
				{
					Logger.LogWarning($"Failed to synchronize with the Bitcoin full node: {ex.Message} Retrying in {RetryPeriod.TotalSeconds} seconds...");
					Logger.LogDebug(ex);
					await Task.Delay(RetryPeriod, cancellationToken).ConfigureAwait(false);
				}
			}
		}
		catch (OperationCanceledException)
		{
			Logger.LogDebug("Block processor's execution was stopped.");
		}
		catch (Exception ex)
		{
			Logger.LogError(ex);
			TerminateService.Instance?.SignalGracefulCrash(ex);
			throw;
		}
	}

	/// <returns><c>true</c> if the wallet is synchronized with the full node, <c>false</c> if there is more work to do.</returns>
	private async Task<bool> ProcessNextBlockAsync(IRPCClient rpcClient, CancellationToken cancellationToken)
	{
		var blockchainInfo = await rpcClient.GetBlockchainInfoAsync(cancellationToken).ConfigureAwait(false);
		if (blockchainInfo.InitialBlockDownload)
		{
			throw new InvalidOperationException($"The Bitcoin full node is still downloading the blockchain ({blockchainInfo.Blocks} of {blockchainInfo.Headers} blocks).");
		}

		var tipHeight = (uint)blockchainInfo.Blocks;
		if (_chainTip.Height != tipHeight)
		{
			_chainTip.Set(tipHeight);
			_eventBus.Publish(new NetworkTipHeightChanged(tipHeight));
		}

		// The height of the blockchain was not known when the wallet was created. There is nothing to look for in older blocks.
		if (_keyManager.GetBirthHeight() is null)
		{
			_keyManager.SetBirthHeight(new ChainHeight(tipHeight));
		}

		uint lastHeight = _keyManager.GetBestHeight();

		// Make sure that the last block we processed is still part of the best chain.
		if (_processedBlocks.TryGetValue(lastHeight, out var lastBlockHash))
		{
			var currentHash = lastHeight <= tipHeight
				? await rpcClient.GetBlockHashAsync((int)lastHeight, cancellationToken).ConfigureAwait(false)
				: null;

			if (currentHash != lastBlockHash)
			{
				UndoBlock(lastHeight, lastBlockHash);
				return false;
			}
		}
		else if (lastHeight > tipHeight)
		{
			// The full node is behind the wallet (e.g. it is another node). Continue from what the node knows.
			_keyManager.SetMaxBestHeight(new ChainHeight(tipHeight));
			return false;
		}

		if (lastHeight == tipHeight)
		{
			return true;
		}

		var height = lastHeight + 1;
		uint256 blockHash;
		try
		{
			// Blocks are requested by hash: which block is at a given height changes when the chain is reorganized,
			// so a block requested by its height could be served from the cache of the RPC client after it was replaced.
			blockHash = await rpcClient.GetBlockHashAsync((int)height, cancellationToken).ConfigureAwait(false);
		}
		catch (RPCException ex) when (ex.RPCCode == RPCErrorCode.RPC_INVALID_PARAMETER)
		{
			// Block height out of range: the chain got shorter meanwhile.
			return false;
		}

		var block = await rpcClient.GetBlockAsync(blockHash, cancellationToken).ConfigureAwait(false);

		if (_processedBlocks.TryGetValue(lastHeight, out var previousBlockHash) && block.Header.HashPrevBlock != previousBlockHash)
		{
			UndoBlock(lastHeight, previousBlockHash);
			return false;
		}

		var relevantTransactionFound = ProcessBlock(block, blockHash, new ChainHeight(height));

		_processedBlocks[height] = blockHash;
		while (_processedBlocks.Count > MaxRememberedBlocks)
		{
			_processedBlocks.Remove(_processedBlocks.Keys.First());
		}

		var reachedTip = height == tipHeight;
		var storeToDisk = relevantTransactionFound || reachedTip || height % 500 == 0;
		_keyManager.SetBestHeight(new ChainHeight(height), storeToDisk);
		_eventBus.Publish(new BlockProcessed(height));

		return false;
	}

	private bool ProcessBlock(Block block, uint256 blockHash, ChainHeight height)
	{
		var blockTime = block.Header.BlockTime;
		var blockTransactions = block.Transactions;
		var txsToProcess = new List<SmartTransaction>(capacity: blockTransactions.Count);

		for (int i = 0; i < blockTransactions.Count; i++)
		{
			txsToProcess.Add(new SmartTransaction(blockTransactions[i], height, blockHash, blockIndex: i, firstSeen: blockTime));
		}

		return _transactionProcessor.Process(txsToProcess).Any(x => x.IsNews);
	}

	private void UndoBlock(uint height, uint256 blockHash)
	{
		Logger.LogInfo($"REORG Invalid Block: {blockHash} Height {height}.");

		_keyManager.SetBestHeight(new ChainHeight(height - 1));
		_transactionProcessor.UndoBlock(new ChainHeight(height));
		_transactionStore.ReleaseToMempoolFromBlock(blockHash);
		_processedBlocks.Remove(height);
		_eventBus.Publish(new ChainReorganized(new ChainHeight(height), blockHash));
	}

	/// <summary>
	/// The hashes of the blocks processed before the application was closed are not remembered. The last blocks are always processed
	/// again after a restart, but the wallet's transactions of a block that was reorged in the meantime must be unconfirmed first.
	/// </summary>
	private async Task UndoStoredBlocksThatWereReorgedAsync(IRPCClient rpcClient, CancellationToken cancellationToken)
	{
		uint lastHeight = _keyManager.GetBestHeight();

		var storedBlocks = _transactionStore.ConfirmedStore.GetTransactions()
			.Where(tx => tx.BlockHash is not null && tx.Height is ChainHeight txHeight && txHeight.Height > lastHeight)
			.Select(tx => (Height: ((ChainHeight)tx.Height).Height, BlockHash: tx.BlockHash!))
			.Distinct()
			.OrderByDescending(x => x.Height)
			.ToArray();

		if (storedBlocks.Length == 0)
		{
			return;
		}

		var tipHeight = (uint)await rpcClient.GetBlockCountAsync(cancellationToken).ConfigureAwait(false);

		foreach (var (height, blockHash) in storedBlocks)
		{
			var currentHash = height <= tipHeight
				? await rpcClient.GetBlockHashAsync((int)height, cancellationToken).ConfigureAwait(false)
				: null;

			if (currentHash != blockHash)
			{
				Logger.LogInfo($"REORG Invalid Block: {blockHash} Height {height}.");
				_transactionProcessor.UndoBlock(new ChainHeight(height));
				_transactionStore.ReleaseToMempoolFromBlock(blockHash);
			}
		}
	}
}
