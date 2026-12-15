using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Hosting;

namespace BlackHole.JoinMarket;

/// <summary>
/// Where takers reach a maker: a small HTTP server on this computer only, published as an onion service.
/// A request is a POST with a JSON object that names a method, the answer is a JSON object.
/// </summary>
/// <remarks>
/// The server reads HTTP by itself. The listener of the framework compares the host name of a request with its own address,
/// and a request that arrives through an onion service carries the onion address.
/// </remarks>
public class MakerServer : BackgroundService
{
	/// <summary>
	/// The version of the requests and answers, the same number as in <see cref="MakerOffer.OfferType"/>:
	/// 3 since makers name their prices for points in virtual bytes.
	/// </summary>
	public const int ProtocolVersion = 3;

	/// <summary>A request carries the coinjoin and the transactions that created its inputs, which can be large coinjoins themselves.</summary>
	private const int MaxRequestSize = 16_000_000;

	private const int MaxHeaderSize = 8_192;
	private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(60);

	private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
	private readonly Func<string, JsonObject, CancellationToken, Task<JsonObject>> _handler;

	/// <param name="handler">Answers a request: the method, the whole request. An exception becomes an error answer.</param>
	public MakerServer(Func<string, JsonObject, CancellationToken, Task<JsonObject>> handler)
	{
		_handler = handler;
		_listener.Start();
		Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
	}

	/// <summary>The port on this computer. The operating system chose a free one.</summary>
	public int Port { get; }

	protected override async Task ExecuteAsync(CancellationToken stoppingToken)
	{
		try
		{
			while (!stoppingToken.IsCancellationRequested)
			{
				var client = await _listener.AcceptTcpClientAsync(stoppingToken).ConfigureAwait(false);
				_ = ServeAsync(client, stoppingToken);
			}
		}
		catch (OperationCanceledException)
		{
			// The server is stopping.
		}
		finally
		{
			_listener.Stop();
		}
	}

	private async Task ServeAsync(TcpClient client, CancellationToken stoppingToken)
	{
		using var _ = client;
		using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
		timeoutCts.CancelAfter(RequestTimeout);

		try
		{
			var stream = client.GetStream();
			JsonObject answer;
			var status = "200 OK";
			try
			{
				var request = await ReadRequestAsync(stream, timeoutCts.Token).ConfigureAwait(false);
				var method = request["method"]?.GetValue<string>() ?? throw new FormatException("The request names no method.");
				answer = await _handler(method, request, timeoutCts.Token).ConfigureAwait(false);
			}
			catch (Exception ex) when (ex is FormatException or JsonException or InvalidOperationException or NotSupportedException)
			{
				status = "400 Bad Request";
				answer = new JsonObject { ["error"] = ex.Message };
			}

			var body = Encoding.UTF8.GetBytes(answer.ToJsonString());
			var head = Encoding.ASCII.GetBytes($"HTTP/1.1 {status}\r\nContent-Type: application/json\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n");
			await stream.WriteAsync(head, timeoutCts.Token).ConfigureAwait(false);
			await stream.WriteAsync(body, timeoutCts.Token).ConfigureAwait(false);
			await stream.FlushAsync(timeoutCts.Token).ConfigureAwait(false);
		}
		catch (Exception ex)
		{
			// A taker that goes away or sends nonsense is not the business of the maker.
			Logger.LogDebug($"A request to the maker was dropped: {ex.Message}");
		}
	}

	private static async Task<JsonObject> ReadRequestAsync(NetworkStream stream, CancellationToken cancellationToken)
	{
		// The head of the request ends with an empty line. It is read byte by byte so that nothing of the body is taken with it.
		var head = new List<byte>(512);
		var one = new byte[1];
		while (!EndsWithEmptyLine(head))
		{
			if (head.Count >= MaxHeaderSize || await stream.ReadAsync(one, cancellationToken).ConfigureAwait(false) == 0)
			{
				throw new FormatException("The request is not complete.");
			}

			head.Add(one[0]);
		}

		var lines = Encoding.ASCII.GetString(head.ToArray()).Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
		if (lines.Length == 0 || !lines[0].StartsWith("POST ", StringComparison.Ordinal))
		{
			throw new FormatException("Only POST requests are answered.");
		}

		var lengthLine = lines.Skip(1).FirstOrDefault(x => x.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase))
			?? throw new FormatException("The request does not tell its length.");
		if (!int.TryParse(lengthLine["Content-Length:".Length..].Trim(), out var length) || length <= 0 || length > MaxRequestSize)
		{
			throw new FormatException("The length of the request is not accepted.");
		}

		var body = new byte[length];
		await stream.ReadExactlyAsync(body, cancellationToken).ConfigureAwait(false);

		return JsonNode.Parse(body) as JsonObject ?? throw new FormatException("The request is not a JSON object.");
	}

	private static bool EndsWithEmptyLine(List<byte> bytes) =>
		bytes.Count >= 4 && bytes[^4] == '\r' && bytes[^3] == '\n' && bytes[^2] == '\r' && bytes[^1] == '\n';
}
