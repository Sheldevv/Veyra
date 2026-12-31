using System.Text.Json.Nodes;
using Veyra.Core;

namespace Veyra.LanguageServer;

/// <summary>Editor-independent Language Server Protocol implementation over stdio JSON-RPC.</summary>
public sealed class LspServer
{
    private readonly JsonRpcConnection _rpc;
    private readonly TextWriter _log;
    private readonly VeyraWorkspace _workspace;
    private readonly LanguageFeatures _features;
    private readonly object _diagnosticsLock = new();
    private readonly Dictionary<string, CancellationTokenSource> _pendingDiagnostics = new(StringComparer.Ordinal);
    private readonly string _rootPath = "";
    private bool _shutdownRequested;

    public LspServer(Stream input, Stream output, TextWriter? log = null)
    {
        _log = log ?? TextWriter.Null;
        _rpc = new JsonRpcConnection(input, output);
        _workspace = new VeyraWorkspace(_log);
        _features = new LanguageFeatures(_workspace);
    }

    public VeyraWorkspace Workspace => _workspace;

    public LanguageFeatures Features => _features;

    private static void Log(TextWriter log, string message)
    {
        try { log.WriteLine("[veyra-lsp] " + message); log.Flush(); } catch { /* logging must never crash the server */ }
    }

    public async Task<int> RunAsync(CancellationToken cancellationToken = default)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            JsonObject? message;
            try
            {
                message = await _rpc.ReadMessageAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (IOException)
            {
                break;
            }
            if (message is null) break;
            var method = message["method"]?.GetValue<string>();
            var hasId = message.TryGetPropertyValue("id", out var idNode);
            var @params = message["params"] as JsonObject;
            if (method is null)
            {
                // A response to a server-initiated request (none are sent yet).
                continue;
            }
            if (!hasId)
            {
                try
                {
                    var exit = HandleNotification(method, @params);
                    if (exit) break;
                }
                catch (Exception ex)
                {
                    Log(_log, $"notification {method} failed: {ex}");
                }
                continue;
            }
            try
            {
                var result = await HandleRequestAsync(method, @params).ConfigureAwait(false);
                _rpc.Respond(idNode, result);
            }
            catch (Exception ex)
            {
                Log(_log, $"request {method} failed: {ex}");
                _rpc.RespondError(idNode, -32603, ex.Message);
            }
        }
        return _shutdownRequested ? 0 : 0;
    }

    private bool HandleNotification(string method, JsonObject? @params)
    {
        switch (method)
        {
            case "initialized":
                PublishAllOpenDiagnostics();
                break;
            case "exit":
                return true;
            case "textDocument/didOpen":
            {
                var doc = @params?["textDocument"] as JsonObject;
                if (doc is null) break;
                var uri = doc["uri"]?.GetValue<string>() ?? "";
                var path = UriToPath(uri);
                var text = doc["text"]?.GetValue<string>() ?? "";
                var version = doc["version"]?.GetValue<int>() ?? 0;
                _workspace.Open(uri, path, text, version);
                _workspace.Invalidate();
                ScheduleDiagnosticsAll();
                break;
            }
            case "textDocument/didChange":
            {
                var doc = @params?["textDocument"] as JsonObject;
                if (doc is null) break;
                var uri = doc["uri"]?.GetValue<string>() ?? "";
                var path = UriToPath(uri);
                var version = doc["version"]?.GetValue<int>() ?? 0;
                var changes = new List<JsonContentChange>();
                if (@params?["contentChanges"] is JsonArray array)
                {
                    foreach (var changeNode in array)
                    {
                        if (changeNode is not JsonObject change) continue;
                        var item = new JsonContentChange { Text = change["text"]?.GetValue<string>() ?? "" };
                        if (change["range"] is JsonObject range) item.Range = ParseRange(range);
                        changes.Add(item);
                    }
                }
                _workspace.Change(uri, path, changes, version);
                _workspace.Invalidate();
                ScheduleDiagnosticsAll();
                break;
            }
            case "textDocument/didSave":
            {
                var doc = @params?["textDocument"] as JsonObject;
                if (doc is null) break;
                var uri = doc["uri"]?.GetValue<string>() ?? "";
                var path = UriToPath(uri);
                _workspace.Save(path, @params?["text"]?.GetValue<string>());
                _workspace.Invalidate();
                ScheduleDiagnosticsAll();
                break;
            }
            case "textDocument/didClose":
            {
                var doc = @params?["textDocument"] as JsonObject;
                if (doc is null) break;
                var uri = doc["uri"]?.GetValue<string>() ?? "";
                var path = UriToPath(uri);
                CancelPending(path);
                _workspace.Close(path);
                _workspace.Invalidate();
                _rpc.Notify("textDocument/publishDiagnostics", new { uri, diagnostics = Array.Empty<object>() });
                ScheduleDiagnosticsAll();
                break;
            }
            case "$/cancelRequest":
            case "$/setTrace":
            case "workspace/didChangeConfiguration":
            case "workspace/didChangeWatchedFiles":
                break;
        }
        return false;
    }

    private async Task<object?> HandleRequestAsync(string method, JsonObject? @params)
    {
        switch (method)
        {
            case "initialize":
            {
                var root = @params?["rootUri"]?.GetValue<string>() ?? @params?["rootPath"]?.GetValue<string>();
                Log(_log, $"initialize root={root}");
                return new
                {
                    capabilities = new
                    {
                        textDocumentSync = new { openClose = true, change = 2, save = new { includeText = true } },
                        completionProvider = new { triggerCharacters = new[] { ".", ":" }, resolveProvider = false },
                        hoverProvider = true,
                        definitionProvider = true,
                        referencesProvider = true,
                        renameProvider = new { prepareProvider = true },
                        signatureHelpProvider = new { triggerCharacters = new[] { "(", "," } },
                        documentSymbolProvider = true,
                        documentFormattingProvider = true,
                        documentRangeFormattingProvider = true,
                        semanticTokensProvider = new
                        {
                            legend = LanguageFeatures.SemanticTokensLegend,
                            full = true,
                            range = true,
                        },
                    },
                    serverInfo = new { name = "Veyra Language Server", version = "1.0.0" },
                };
            }
            case "shutdown":
                _shutdownRequested = true;
                return null;
            case "textDocument/completion":
                return WithPosition(@params, (path, map, pos) => _features.Complete(path, map.OffsetOf(pos)));
            case "textDocument/hover":
                return WithPosition(@params, (path, map, pos) => _features.Hover(path, map.OffsetOf(pos)));
            case "textDocument/definition":
                return WithPosition(@params, (path, map, pos) => _features.Definition(path, map.OffsetOf(pos)));
            case "textDocument/references":
            {
                var include = @params?["context"]?["includeDeclaration"]?.GetValue<bool>() ?? true;
                return WithPosition(@params, (path, map, pos) => _features.References(path, map.OffsetOf(pos), include));
            }
            case "textDocument/prepareRename":
                return WithPosition(@params, (path, map, pos) => _features.PrepareRename(path, map.OffsetOf(pos)));
            case "textDocument/rename":
            {
                var newName = @params?["newName"]?.GetValue<string>() ?? "";
                return WithPosition(@params, (path, map, pos) => _features.Rename(path, map.OffsetOf(pos), newName));
            }
            case "textDocument/signatureHelp":
                return WithPosition(@params, (path, map, pos) => _features.SignatureHelp(path, map.OffsetOf(pos)));
            case "textDocument/documentSymbol":
            {
                var path = DocumentPath(@params);
                return path is null ? Array.Empty<object>() : _features.DocumentSymbols(path);
            }
            case "textDocument/formatting":
            {
                var path = DocumentPath(@params);
                return path is null ? Array.Empty<object>() : _features.Format(path);
            }
            case "textDocument/rangeFormatting":
            case "textDocument/semanticTokens/full":
            {
                var path = DocumentPath(@params);
                return path is null ? new { data = Array.Empty<int>() } : _features.SemanticTokens(path);
            }
            case "textDocument/semanticTokens/range":
            {
                var path = DocumentPath(@params);
                if (path is null) return new { data = Array.Empty<int>() };
                var range = @params?["range"] is JsonObject r ? ParseRange(r) : new LspRange(new LspPosition(0, 0), new LspPosition(int.MaxValue, 0));
                return _features.SemanticTokensRange(path, range.Start, range.End);
            }
            default:
                throw new InvalidOperationException($"Unknown request method '{method}'.");
        }
    }

    private object? WithPosition(JsonObject? @params, Func<string, LineMap, LspPosition, object?> action)
    {
        var path = DocumentPath(@params);
        if (path is null) return null;
        var snapshot = _workspace.GetSnapshot();
        var text = TextFor(snapshot, path);
        var map = new LineMap(text);
        var position = @params?["position"] is JsonObject pos ? ParsePosition(pos) : new LspPosition(0, 0);
        return action(path, map, position);
    }

    private static string TextFor(AnalysisSnapshot snapshot, string path)
    {
        foreach (var file in snapshot.Files)
        {
            if (AnalysisSnapshot.PathsEqual(file, path) && snapshot.Parsed.TryGetValue(file, out var parsed))
                return parsed.Source.Text;
        }
        return "";
    }

    private string? DocumentPath(JsonObject? @params)
    {
        var uri = @params?["textDocument"]?["uri"]?.GetValue<string>();
        return string.IsNullOrEmpty(uri) ? null : UriToPath(uri!);
    }

    public static string UriToPath(string uri)
    {
        if (uri.StartsWith("file://", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                var local = new Uri(uri).LocalPath;
                return Path.GetFullPath(local);
            }
            catch
            {
                // fall through
            }
        }
        return uri;
    }

    private static LspPosition ParsePosition(JsonObject node) =>
        new(node["line"]?.GetValue<int>() ?? 0, node["character"]?.GetValue<int>() ?? 0);

    private static LspRange ParseRange(JsonObject node)
    {
        var start = node["start"] is JsonObject s ? ParsePosition(s) : new LspPosition(0, 0);
        var end = node["end"] is JsonObject e ? ParsePosition(e) : new LspPosition(0, 0);
        return new LspRange(start, end);
    }

    // -----------------------------------------------------------------------
    // Diagnostics publishing (debounced, version-checked)
    // -----------------------------------------------------------------------

    private void PublishAllOpenDiagnostics()
    {
        foreach (var doc in _workspace.OpenDocuments)
        {
            CancelPending(doc.Path);
            var cts = new CancellationTokenSource();
            lock (_diagnosticsLock) _pendingDiagnostics[doc.Path] = cts;
            _ = PublishAfterDelayAsync(doc.Uri, doc.Path, cts.Token);
        }
    }

    private void ScheduleDiagnosticsAll()
    {
        foreach (var doc in _workspace.OpenDocuments)
        {
            if (string.IsNullOrEmpty(doc.Uri)) continue;
            CancelPending(doc.Path);
            var cts = new CancellationTokenSource();
            lock (_diagnosticsLock) _pendingDiagnostics[doc.Path] = cts;
            _ = PublishAfterDelayAsync(doc.Uri, doc.Path, cts.Token);
        }
    }

    private void CancelPending(string path)
    {
        lock (_diagnosticsLock)
        {
            if (_pendingDiagnostics.TryGetValue(path, out var old))
            {
                try { old.Cancel(); } catch { /* ignore */ }
                _pendingDiagnostics.Remove(path);
            }
        }
    }

    private async Task PublishAfterDelayAsync(string uri, string path, CancellationToken cancellationToken)
    {
        try
        {
            await Task.Delay(120, cancellationToken).ConfigureAwait(false);
            if (cancellationToken.IsCancellationRequested) return;
            var open = _workspace.OpenDocuments.FirstOrDefault(d => AnalysisSnapshot.PathsEqual(d.Path, path));
            if (open is null) return;
            var diagnostics = _features.DiagnosticsFor(path);
            // Never publish stale diagnostics: make sure the document still has the version we analyzed.
            var current = _workspace.OpenDocuments.FirstOrDefault(d => AnalysisSnapshot.PathsEqual(d.Path, path));
            if (current is null || current.Version != open.Version) return;
            _rpc.Notify("textDocument/publishDiagnostics", new { uri, version = current.Version, diagnostics });
        }
        catch (OperationCanceledException)
        {
            // A newer change superseded this diagnostic run.
        }
        catch (Exception ex)
        {
            Log(_log, $"diagnostics failed for {path}: {ex}");
        }
    }
}
