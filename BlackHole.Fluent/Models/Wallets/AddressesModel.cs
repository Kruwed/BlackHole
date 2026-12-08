using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Reactive.Linq;
using System.Reactive.Subjects;
using BlackHole.Blockchain.Keys;
using BlackHole.Fluent.Extensions;
using BlackHole.Fluent.Infrastructure;
using BlackHole.Services;
using BlackHole.Wallets;

namespace BlackHole.Fluent.Models.Wallets;

[AppLifetime]
public class AddressesModel
{
	private readonly ISubject<HdPubKey> _newAddressGenerated = new Subject<HdPubKey>();
	private readonly Wallet _wallet;
	private readonly SourceList<HdPubKey> _source;

	public AddressesModel(IServices services, Wallet wallet)
	{
		_wallet = wallet;
		_source = new SourceList<HdPubKey>();
		_source.AddRange(GetUnusedKeys());

		services.EventBus.AsObservable<WalletRelevantTransactionProcessed>()
			.Do(_ => UpdateUnusedKeys())
			.Subscribe();

		_newAddressGenerated
			.Do(address => _source.Add(address))
			.Subscribe();

		_source.Connect()
			.Transform(key => (IAddress) new Address(_wallet.KeyManager, key, Hide))
			.Bind(out var unusedAddresses)
			.Subscribe();

		Unused = unusedAddresses;
	}

	/// <summary>Receive addresses that were handed out but did not receive anything yet.</summary>
	private IEnumerable<HdPubKey> GetUnusedKeys() => _wallet.KeyManager.GetKeys(x => x is { IsInternal: false, KeyState: KeyState.Locked });

	/// <summary>Generates a receive address that was never handed out before.</summary>
	public IAddress NextReceiveAddress()
	{
		var pubKey = _wallet.GetNextReceiveAddress();
		var nextReceiveAddress = new Address(_wallet.KeyManager, pubKey, Hide);
		_newAddressGenerated.OnNext(pubKey);

		return nextReceiveAddress;
	}

	public ReadOnlyObservableCollection<IAddress> Unused { get; }

	/// <summary>Removes the address from the list of the addresses that are waiting for a payment. It is never handed out again.</summary>
	public void Hide(Address address)
	{
		_wallet.KeyManager.SetKeyState(KeyState.Skipped, address.HdPubKey);
		_wallet.KeyManager.ToFile();
		_source.Remove(address.HdPubKey);
	}

	private void UpdateUnusedKeys()
	{
		var itemsToRemove = _source.Items
			.Where(item => item.KeyState != KeyState.Locked)
			.ToList();

		foreach (var item in itemsToRemove)
		{
			_source.Remove(item);
		}
	}
}
