using System.Collections.Generic;
using System.Reactive.Disposables;
using System.Windows.Input;
using NBitcoin;
using ReactiveUI;
using BlackHole.Fluent.Models.Wallets;
using BlackHole.Fluent.TreeDataGrid;

namespace BlackHole.Fluent.ViewModels.Wallets.Coins;

public abstract partial class CoinListItem : ViewModelBase, ITreeDataGridExpanderItem, IDisposable
{
	protected readonly CompositeDisposable _disposables = new();

	private bool? _isSelected;

	[AutoNotify] private bool _isControlSelected;
	[AutoNotify] private bool _isControlPointerOver;
	[AutoNotify] private bool _isExpanded;
	[AutoNotify] private bool _isCoinjoining;
	[AutoNotify] private bool _canBeSelected;

	protected CoinListItem(UiContext uiContext) : base(uiContext)
	{
		CanBeSelected = true;

		ClipboardCopyCommand = ReactiveCommand.CreateFromTask<string>(text => UiContext.Clipboard.SetTextAsync(text));
	}

	/// <summary>
	/// Proxy property to prevent stack overflow due to internal bug in Avalonia where the OneWayToSource Binding
	/// is replaced by a TwoWay one.when
	/// </summary>
	public bool IsPointerOverProxy
	{
		get => IsControlPointerOver;
		set => IsControlPointerOver = value;
	}

	public bool IsSelectedProxy
	{
		get => IsControlSelected;
		set => IsControlSelected = value;
	}

	public ICommand? ClipboardCopyCommand { get; protected set; }
	public string? BtcAddress { get; protected set; }

	public IReadOnlyCollection<CoinViewModel> Children { get; protected set; } = new List<CoinViewModel>();

	public bool IsConfirmed { get; protected set; }

	public bool IsBanned { get; protected set; }

	public string ConfirmationStatus { get; protected set; } = "";

	public Amount Amount { get; protected set; } = new(Money.Zero);

	public string? BannedUntilUtcToolTip { get; protected set; }

	public DateTimeOffset? BannedUntilUtc { get; protected set; }

	public bool IsChild { get; set; }

	public bool IsLastChild { get; set; }

	public bool IsParentPointerOver { get; set; }

	public bool IsParentSelected { get; set; }

	public bool? IsSelected
	{
		get => _isSelected;
		set => this.RaiseAndSetIfChanged(ref _isSelected, value);
	}

	public virtual bool HasChildren() => Children.Count != 0;

	public void Dispose() => _disposables.Dispose();

	public abstract string Key { get; }
}
