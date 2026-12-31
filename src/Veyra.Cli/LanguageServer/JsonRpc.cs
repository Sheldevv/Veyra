using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace Veyra.LanguageServer;

/// <summary>A JSON-RPC protocol error that should be returned as an error response.</summary>
public sealed class JsonRpcException : Exception
{
    public int Code { get; }
    public JsonRpcException(int code, string message) : base(message) => Code = code;
}

/// <summary>Minimal JSON-RPC 2.0 transport using the LSP base-protocol framing (Content-Length headers).</summary>
public sealed class JsonRpcConnection
{
    private readonly Stream _input;
    private readonly Stream _output;
    private readonly object _writeLock = new();

    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = false,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public JsonRpcConnection(Stream input, Stream output)
    {
        _input = input;
        _output = output;
    }

    public async Task<JsonObject?> ReadMessageAsync(CancellationToken cancellationToken)
    {
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var line = await ReadHeaderLineAsync(cancellationToken).ConfigureAwait(false);
        if (line is null) return null;
        while (line.Length > 0)
        {
            var colon = line.IndexOf(':');
            if (colon > 0) headers[line[..colon].Trim()] = line[(colon + 1)..].Trim();
            line = await ReadHeaderLineAsync(cancellationToken).ConfigureAwait(false);
            if (line is null) return null;
        }
        if (!headers.TryGetValue("Content-Length", out var lengthText) || !int.TryParse(lengthText, out var length) || length < 0)
            throw new JsonRpcException(-32700, "Parse error: missing or invalid Content-Length header.");
        var buffer = new byte[length];
        var read = 0;
        while (read < length)
        {
            var n = await _input.ReadAsync(buffer.AsMemory(read, length - read), cancellationToken).ConfigureAwait(false);
            if (n <= 0) return null;
            read += n;
        }
        try
        {
            var node = JsonNode.Parse(buffer);
            if (node is JsonObject obj) return obj;
            throw new JsonRpcException(-32600, "Invalid Request: message must be a JSON object.");
        }
        catch (JsonException)
        {
            throw new JsonRpcException(-32700, "Parse error: invalid JSON payload.");
        }
    }

    private async Task<string?> ReadHeaderLineAsync(CancellationToken cancellationToken)
    {
        var bytes = new List<byte>();
        var single = new byte[1];
        while (true)
        {
            var n = await _input.ReadAsync(single.AsMemory(0, 1), cancellationToken).ConfigureAwait(false);
            if (n == 0) return bytes.Count == 0 ? null : Encoding.ASCII.GetString(bytes.ToArray());
            var b = single[0];
            if (b == (byte)'\n') break;
            if (b != (byte)'\r') bytes.Add(b);
        }
        return Encoding.ASCII.GetString(bytes.ToArray());
    }

    public void Send(JsonObject message)
    {
        var payload = JsonSerializer.SerializeToUtf8Bytes(message, JsonOptions);
        var header = Encoding.ASCII.GetBytes($"Content-Length: {payload.Length}\r\n\r\n");
        lock (_writeLock)
        {
            _output.Write(header, 0, header.Length);
            _output.Write(payload, 0, payload.Length);
            _output.Flush();
        }
    }

    public void Respond(JsonNode? id, object? result)
    {
        var message = new JsonObject
        {
            ["jsonrpc"] = "2.0",
            ["id"] = id?.DeepClone(),
        };
        message["result"] = result is null ? null : JsonSerializer.SerializeToNode(result, JsonOptions);
        Send(message);
    }

    public void RespondError(JsonNode? id, int code, string message, JsonNode? data = null)
    {
        var error = new JsonObject { ["code"] = code, ["message"] = message };
        if (data is not null) error["data"] = data.DeepClone();
        Send(new JsonObject
        {
            ["jsonrpc"] = "2.0",
            ["id"] = id?.DeepClone(),
            ["error"] = error,
        });
    }

    public void Notify(string method, object? parameters)
    {
        var message = new JsonObject { ["jsonrpc"] = "2.0", ["method"] = method };
        if (parameters is not null) message["params"] = JsonSerializer.SerializeToNode(parameters, JsonOptions);
        Send(message);
    }
}
