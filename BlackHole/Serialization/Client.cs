using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using NBitcoin;
using BlackHole.Blockchain.Keys;
using BlackHole.Helpers;
using BlackHole.Models;
using BlackHole.WabiSabi.Client.Banning;
using BlackHole.WabiSabi.Client.CoinJoin.Client;

namespace BlackHole.Serialization;

public static partial class Encode
{
	public static JsonNode KeyPath(KeyPath kp) =>
		String(kp.ToString());

	public static JsonNode ByteArray(byte[] bytes) =>
		String(Convert.ToBase64String(bytes));

	public static JsonNode ChainCode(byte[] bytes) =>
		ByteArray(bytes);

	public static JsonNode PubKey(PubKey pk) =>
		String(pk.ToHex());

	public static JsonNode HdPubKey(HdPubKey hd) =>
		Object([
			("PubKey", PubKey(hd.PubKey)),
			("FullKeyPath", KeyPath(hd.FullKeyPath) ),
			("KeyState", Int((int)hd.KeyState) ),
		]);

	public static JsonNode HDFingerprint(HDFingerprint? fp)
	{
		if (fp is null)
		{
			throw new ArgumentNullException(nameof(fp));
		}

		return String(fp.Value.ToString());
	}

	public static JsonNode BitcoinEncryptedSecretNoEC(BitcoinEncryptedSecretNoEC s) =>
		String(s.ToWif());

	public static JsonNode WalletHeight(ChainHeight height) =>
		String(Math.Max(0L, (long)height.Height - Constants.ResyncHeightMargin).ToString());

	public static JsonNode BlockchainState(BlockchainState s) =>
		Object(s.BirthHeight is not {} nonNullBirthHeight
		? [
			("Network", Network(s.Network)),
			("Height", WalletHeight(s.Height)),
		]
		: [
			("Network", Network(s.Network)),
			("Height", WalletHeight(s.Height)),
			("BirthHeight", UInt(nonNullBirthHeight.Height)),
		]);

	public static JsonNode SerializableException(SerializableException e) =>
		Object([
			("ExceptionType", Optional(e.ExceptionType, String)),
			("Message", String(e.Message)),
			("StackTrace", Optional(e.StackTrace, String)),
			("InnerException", Optional(e.InnerException, SerializableException))
		]);

	public static JsonNode PrisonedCoinRecord(PrisonedCoinRecord r) =>
		Object([
			("Outpoint", Outpoint(r.Outpoint)),
			("BannedUntil", DatetimeOffset(r.BannedUntil))
		]);

	public static JsonNode CoinjoinCosts(KeyValuePair<uint256, CoinjoinCosts> costs) =>
		Object([
			("TransactionId", UInt256(costs.Key)),
			("MiningFee", MoneySatoshis(costs.Value.MiningFee)),
			("WastedDust", MoneySatoshis(costs.Value.WastedDust)),
			("PaymentsTotal", MoneySatoshis(costs.Value.PaymentsTotal))
		]);

	public static JsonNode TransactionPoints(KeyValuePair<uint256, decimal> points) =>
		Object([
			("TransactionId", UInt256(points.Key)),
			("Points", Decimal(points.Value))
		]);

	public static JsonNode MakerSettings(JoinMarket.MakerSettings settings) =>
		Object([
			("Enabled", Bool(settings.Enabled)),
			("BuyRateVBytesFirstPoint", Decimal(settings.BuyRate)),
			("SellRateVBytesFirstPoint", Decimal(settings.SellRate)),
			("FeeRate", Decimal(settings.FeeRate)),
			("OfferEntry", Bool(settings.OfferEntry)),
			("OfferSplit", Bool(settings.OfferSplit)),
			("OfferMerge", Bool(settings.OfferMerge)),
			("OfferClone", Bool(settings.OfferClone)),
			("Payment", Optional(settings.Payment, ExitPayment))
		]);

	public static JsonNode ExitPayment(JoinMarket.ExitPayment payment) =>
		Object([
			("Address", String(payment.Address)),
			("Amount", MoneySatoshis(payment.Amount)),
			("Coin", Optional(payment.Coin, Outpoint))
		]);

	public static JsonNode ClientPrison(IEnumerable<PrisonedCoinRecord> p) =>
		Array(p.Select(PrisonedCoinRecord));
}


public static partial class Decode
{
	public static Decoder<byte[]> ByteArray =>
		String.Map(Convert.FromBase64String);

	public static Decoder<HDFingerprint> HDFingerprint =>
		String.Map(NBitcoin.HDFingerprint.Parse);

	private static Decoder<ChainHeight> WalletHeight =>
		UInt.Map(h => new ChainHeight(h));

	public static Decoder<KeyPath> KeyPath =>
		String.Map(NBitcoin.KeyPath.Parse);

	private static Decoder<PubKey> PubKey =>
		String.Map(s => new PubKey(s));

	public static Decoder<HdPubKey> HdPubKey =>
		Object(get => new HdPubKey(
			get.Required("PubKey", PubKey),
			get.Required("FullKeyPath", KeyPath),
			get.Required("KeyState", Int.Map(x => (KeyState)x))
		));

	public static Decoder<BlockchainState> BlockchainState =>
		Object(get => new BlockchainState(
			get.Required("Network", Network),
			get.Required("Height", WalletHeight),
			get.Optional("BirthHeight", WalletHeight)
			));

	public static Decoder<BitcoinEncryptedSecretNoEC> BitcoinEncryptedSecretNoEC =>
		String.Map(s => new BitcoinEncryptedSecretNoEC(s, NBitcoin.Network.Main));

	public static Decoder<SerializableException> SerializableException =>
		Object(get => new SerializableException(
			get.Required("ExceptionType", String),
			get.Required("Message", String),
			get.Required("StackTrace", String),
			get.Optional("InnerException", SerializableException)
		));

	public static Decoder<PrisonedCoinRecord> PrisonedCoinRecord =>
		Object(get => new PrisonedCoinRecord(
			get.Required("Outpoint", OutPoint),
			get.Required("BannedUntil", DateTimeOffset)
		));

	public static Decoder<KeyValuePair<uint256, CoinjoinCosts>> CoinjoinCosts =>
		Object(get => KeyValuePair.Create(
			get.Required("TransactionId", UInt256),
			new CoinjoinCosts(
				get.Required("MiningFee", MoneySatoshis),
				get.Required("WastedDust", MoneySatoshis),
				get.Required("PaymentsTotal", MoneySatoshis))
		));

	public static Decoder<KeyValuePair<uint256, decimal>> TransactionPoints =>
		Object(get => KeyValuePair.Create(
			get.Required("TransactionId", UInt256),
			get.Required("Points", Decimal)
		));

	public static Decoder<JoinMarket.MakerSettings> MakerSettings =>
		Object(get => new JoinMarket.MakerSettings(
			get.Required("Enabled", Bool),
			// A wallet that was saved when the two prices meant something else (sats for a point, then virtual bytes for
			// every point alike) starts again from what a wallet pays and asks unless its owner says otherwise:
			// the old numbers are no prices for the first point of a coin.
			ValidRate(get.Optional("BuyRateVBytesFirstPoint", Decimal, JoinMarket.MakerSettings.DefaultBuyRate), JoinMarket.MakerSettings.DefaultBuyRate),
			ValidRate(get.Optional("SellRateVBytesFirstPoint", Decimal, JoinMarket.MakerSettings.DefaultSellRate), JoinMarket.MakerSettings.DefaultSellRate),
			// A wallet that was saved when makers named a lowest and a highest fee rate keeps its lowest rate.
			get.Optional("FeeRate", Decimal, get.Optional("MinFeeRate", Decimal, JoinMarket.MakerSettings.DefaultFeeRate)),
			get.Optional("OfferEntry", Bool, true),
			get.Optional("OfferSplit", Bool, true),
			get.Optional("OfferMerge", Bool, false),
			// When an Exit offer could pay out a whole coin as its one output, a wallet marked the payment that it had
			// signed into such a coinjoin. Less than the amount arrives then, which would pass here for a payment that
			// was not made and would be made a second time. That coinjoin makes the payment, or the owner asks again.
			get.Optional("Payment", IsSignedWholeCoinPayment, false) ? null : get.Optional("Payment", ExitPayment),
			get.Optional("OfferClone", Bool, false)
		));

	private static Decoder<bool> IsSignedWholeCoinPayment =>
		Object(get => get.Optional("IsWholeCoin", Bool, false));

	/// <summary>A price for points that no offer can name, in a file that was changed by hand, is not taken over.</summary>
	private static decimal ValidRate(decimal rate, decimal otherwise) =>
		JoinMarket.MakerSettings.IsValidRate(rate) ? rate : otherwise;

	public static Decoder<JoinMarket.ExitPayment> ExitPayment =>
		Object(get => new JoinMarket.ExitPayment(
			get.Required("Address", String),
			get.Required("Amount", MoneySatoshis),
			get.Optional("Coin", OutPoint)
		));
}
