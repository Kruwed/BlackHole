using System.Globalization;
using BlackHole.Fluent.Extensions;
using BlackHole.Fluent.Infrastructure;
using BlackHole.Fluent.Validation;
using BlackHole.Fluent.ViewModels.Navigation;
using BlackHole.Helpers;

namespace BlackHole.Fluent.ViewModels.Settings;

[AppLifetime]
[NavigationMetaData(
	Title = "Coordinator",
	Caption = "Manage coordinator settings",
	Order = 2,
	Category = "Settings",
	Keywords =
	[
		"Settings", "Coordinator", "URI", "Max", "Coinjoin", "Mining", "Fee", "Rate", "Min", "Input", "Count"
	],
	IconName = "settings_bitcoin_regular")]
public partial class CoordinatorTabSettingsViewModel : RoutableViewModel
{
	[AutoNotify] private string _coordinatorUri;
	[AutoNotify] private string _maxCoinJoinMiningFeeRate;
	[AutoNotify] private string _absoluteMinInputCount;
	[AutoNotify] private string _dustForfeitLimit;

	public CoordinatorTabSettingsViewModel(UiContext uiContext, ApplicationSettings settings) : base(uiContext)
	{
		Settings = settings;

		this.ValidateProperty(x => x.CoordinatorUri, ValidateCoordinatorUri);
		this.ValidateProperty(x => x.MaxCoinJoinMiningFeeRate, ValidateMaxCoinJoinMiningFeeRate);
		this.ValidateProperty(x => x.AbsoluteMinInputCount, ValidateAbsoluteMinInputCount);
		this.ValidateProperty(x => x.DustForfeitLimit, ValidateDustForfeitLimit);

		_coordinatorUri = settings.CoordinatorUri;
		_maxCoinJoinMiningFeeRate = settings.MaxCoinJoinMiningFeeRate;
		_absoluteMinInputCount = settings.AbsoluteMinInputCount;
		_dustForfeitLimit = settings.DustForfeitLimit;

		this.WhenAnyValue(
				x => x.Settings.CoordinatorUri,
				x => x.Settings.Network)
			.ToSignal()
			.Subscribe(x => CoordinatorUri = Settings.CoordinatorUri);

		this.WhenAnyValue(x => x.Settings.MaxCoinJoinMiningFeeRate)
			.ToSignal()
			.Subscribe(x => MaxCoinJoinMiningFeeRate = Settings.MaxCoinJoinMiningFeeRate);

		this.WhenAnyValue(x => x.Settings.AbsoluteMinInputCount)
			.ToSignal()
			.Subscribe(x => AbsoluteMinInputCount = Settings.AbsoluteMinInputCount);
	}

	public bool IsReadOnly => Settings.IsOverridden;

	private void ValidateDustForfeitLimit(IValidationErrors errors)
	{
		var dustForfeitLimit = DustForfeitLimit;

		if (string.IsNullOrWhiteSpace(dustForfeitLimit))
		{
			return;
		}

		// The entry box may group the digits with spaces.
		if (!decimal.TryParse(dustForfeitLimit.Replace(" ", ""), NumberStyles.Number, CultureInfo.InvariantCulture, out var dustForfeitLimitDecimal))
		{
			errors.Add(ErrorSeverity.Error, "Invalid number.");
			return;
		}

		if (dustForfeitLimitDecimal is < Constants.MinDustForfeitLimit or > Constants.MaxDustForfeitLimit)
		{
			errors.Add(ErrorSeverity.Error, $"Must be between {Constants.MinDustForfeitLimit:0.00000000} and {Constants.MaxDustForfeitLimit:0.00000000} BTC.");
			return;
		}

		Settings.DustForfeitLimit = dustForfeitLimitDecimal.ToString("0.00000000", CultureInfo.InvariantCulture);
	}

	public ApplicationSettings Settings { get; }

	private void ValidateCoordinatorUri(IValidationErrors errors)
	{
		var coordinatorUri = CoordinatorUri;

		if (string.IsNullOrWhiteSpace(coordinatorUri))
		{
			Settings.CoordinatorUri = "";
			return;
		}

		if (!Uri.TryCreate(coordinatorUri, UriKind.Absolute, out _))
		{
			errors.Add(ErrorSeverity.Error, "Invalid URI.");
			return;
		}

		Settings.CoordinatorUri = coordinatorUri;
	}

	private void ValidateMaxCoinJoinMiningFeeRate(IValidationErrors errors)
	{
		var maxCoinJoinMiningFeeRate = MaxCoinJoinMiningFeeRate;

		if (string.IsNullOrEmpty(maxCoinJoinMiningFeeRate))
		{
			return;
		}

		if (!decimal.TryParse(maxCoinJoinMiningFeeRate, out var maxCoinJoinMiningFeeRateDecimal))
		{
			errors.Add(ErrorSeverity.Error, "Invalid number.");
			return;
		}

		if (maxCoinJoinMiningFeeRateDecimal < Constants.MinRelayFeeRate.SatoshiPerByte)
		{
			errors.Add(ErrorSeverity.Error, $"Mining fee rate must be at least {Constants.MinRelayFeeRate.SatoshiPerByte} sat/vB");
			return;
		}

		Settings.MaxCoinJoinMiningFeeRate = maxCoinJoinMiningFeeRateDecimal.ToString(CultureInfo.InvariantCulture);
	}

	private void ValidateAbsoluteMinInputCount(IValidationErrors errors)
	{
		var absoluteMinInputCount = AbsoluteMinInputCount;

		if (string.IsNullOrEmpty(absoluteMinInputCount))
		{
			return;
		}

		if (!int.TryParse(absoluteMinInputCount, out var absoluteMinInputCountInt))
		{
			errors.Add(ErrorSeverity.Error, "Invalid number.");
			return;
		}

		if (absoluteMinInputCountInt < Constants.AbsoluteMinInputCount)
		{
			errors.Add(ErrorSeverity.Error, $"Absolute min input count should be at least {Constants.AbsoluteMinInputCount}");
			return;
		}

		Settings.AbsoluteMinInputCount = absoluteMinInputCountInt.ToString(CultureInfo.InvariantCulture);
	}
}
