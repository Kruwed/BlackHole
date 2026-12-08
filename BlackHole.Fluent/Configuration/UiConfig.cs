using System.IO;
using System.Reactive.Linq;
using System.Text;
using System.Threading;
using BlackHole.Bases;
using BlackHole.Serialization;
using Unit = System.Reactive.Unit;

namespace BlackHole.Fluent.Configuration;

public class UiConfig : NotifyPropertyChangedBase
{
	private string _windowState;
	private bool _oobe;
	private int _feeTarget;
	private double? _windowWidth;
	private double? _windowHeight;
	private readonly Lock _fileLock = new();


	public UiConfig(
		string filePath,
		string windowState,
		bool oobe,
		int feeTarget,
		double? windowWidth,
		double? windowHeight)
	{
		FilePath = filePath;
		_windowState = windowState;
		_oobe = oobe;
		_feeTarget = feeTarget;
		_windowWidth = windowWidth;
		_windowHeight = windowHeight;
	}

	public void StartObserving()
	{
		this.WhenAnyValue(
				x => x.WindowState,
				x => x.Oobe,
				x => x.FeeTarget,
				(_, _, _) => Unit.Default)
			.Throttle(TimeSpan.FromMilliseconds(1000))
			.ObserveOn(RxApp.MainThreadScheduler)
			.Subscribe(_ => ToFile());

		this.WhenAnyValue(
				x => x.WindowWidth,
				x => x.WindowHeight)
			.Throttle(TimeSpan.FromMilliseconds(1000))
			.ObserveOn(RxApp.TaskpoolScheduler)
			.Subscribe(_ => ToFile());
	}

	public UiConfig(string filePath)
		: this(
			filePath,
			windowState: "Normal",
			oobe: true,
			feeTarget: 2,
			windowWidth: null,
			windowHeight: null)
	{
	}

	public string FilePath { get; }

	public bool Oobe
	{
		get => _oobe;
		set => RaiseAndSetIfChanged(ref _oobe, value);
	}

	public string WindowState
	{
		get => _windowState;
		internal set => RaiseAndSetIfChanged(ref _windowState, value);
	}

	public int FeeTarget
	{
		get => _feeTarget;
		internal set => RaiseAndSetIfChanged(ref _feeTarget, value);
	}

	public double? WindowWidth
	{
		get => _windowWidth;
		internal set => RaiseAndSetIfChanged(ref _windowWidth, value);
	}

	public double? WindowHeight
	{
		get => _windowHeight;
		internal set => RaiseAndSetIfChanged(ref _windowHeight, value);
	}

	public static UiConfig LoadFile(string filePath)
	{
		try
		{
			using var cfgFile = File.Open(filePath, FileMode.Open, FileAccess.Read);
			var decoder = JsonDecoder.FromStream(UiConfigDecode.UiConfig(filePath));
			var decodingResult = decoder(cfgFile);
			return decodingResult.Match(cfg => cfg, error => throw new InvalidOperationException(error));
		}
		catch (FileNotFoundException)
		{
			var config = new UiConfig(filePath);
			config.ToFile();
			Logging.Logger.LogInfo($"File did not exist. Created at path: '{filePath}'.");
			return config;
		}
		catch (Exception ex)
		{
			var config = new UiConfig(filePath);
			config.ToFile();
			Logging.Logger.LogInfo($"{nameof(UiConfig)} file has been deleted because it was corrupted. Recreated default version at path: `{filePath}`.");
			Logging.Logger.LogWarning(ex);
			return config;
		}
	}

	public void ToFile()
	{
		lock (_fileLock)
		{
			File.WriteAllText(FilePath, EncodeAsJson(), Encoding.UTF8);
		}
	}

	private string EncodeAsJson() =>
		JsonEncoder.ToReadableString(this, UiConfigEncode.UiConfig);
}
