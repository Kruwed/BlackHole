using System.Globalization;
using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using ReactiveUI;
using BlackHole.Userfacing;

namespace BlackHole.Fluent.Controls;

/// <summary>
/// Entry box for a bitcoin amount.
/// </summary>
public class BtcEntryBox : CurrencyEntryBox
{
	public static readonly DirectProperty<BtcEntryBox, decimal?> AmountBtcProperty =
		AvaloniaProperty.RegisterDirect<BtcEntryBox, decimal?>(
			nameof(AmountBtc),
			o => o.AmountBtc,
			(o, v) => o.AmountBtc = v,
			enableDataValidation: true,
			defaultBindingMode: BindingMode.TwoWay);

	private bool _isUpdating;

	public BtcEntryBox()
	{
		SetCurrentValue(CurrencyCodeProperty, "BTC");

		this.GetObservable(TextProperty).Subscribe(OnTextChanged);
		this.GetObservable(AmountBtcProperty).Subscribe(OnAmountChanged);

		FocusCommand = ReactiveCommand.Create(() => { Focus(); });
	}

	protected override Type StyleKeyOverride => typeof(CurrencyEntryBox);

	public decimal? AmountBtc
	{
		get;
		set => SetAndRaise(AmountBtcProperty, ref field, value);
	}

	public ICommand FocusCommand { get; }

	private static decimal? Parse(string? text)
	{
		if (string.IsNullOrWhiteSpace(text))
		{
			return null;
		}

		return decimal.TryParse(text.Replace(" ", ""), NumberStyles.Number, CurrencyInput.InvariantNumberFormat, out var value)
			? value
			: null;
	}

	private void OnTextChanged(string? text)
	{
		if (_isUpdating)
		{
			return;
		}

		_isUpdating = true;
		SetCurrentValue(AmountBtcProperty, Parse(text));
		_isUpdating = false;
	}

	private void OnAmountChanged(decimal? amount)
	{
		// Do not rewrite what the user is typing if it already means the same amount.
		if (_isUpdating || Parse(Text) == amount)
		{
			return;
		}

		_isUpdating = true;
		SetCurrentValue(TextProperty, amount is > 0 ? amount.Value.ToString(CultureInfo.InvariantCulture) : "");
		_isUpdating = false;
	}

	protected override void UpdateDataValidation(AvaloniaProperty property, BindingValueType state, Exception? error)
	{
		if (property == AmountBtcProperty)
		{
			DataValidationErrors.SetError(this, error);
		}
		else
		{
			base.UpdateDataValidation(property, state, error);
		}
	}
}
