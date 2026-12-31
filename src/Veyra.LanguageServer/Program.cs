using Veyra.LanguageServer;

// Veyra Language Server: JSON-RPC over stdio. All logs go to stderr; stdout carries protocol messages only.
if (args.Contains("--version"))
{
    Console.WriteLine("Veyra Language Server 1.0.0");
    return 0;
}
if (args.Contains("--help") || args.Contains("-h"))
{
    Console.WriteLine("Usage: Veyra.LanguageServer [--stdio]");
    Console.WriteLine("Runs the Veyra language server over stdin/stdout using the Language Server Protocol.");
    return 0;
}
var server = new LspServer(Console.OpenStandardInput(), Console.OpenStandardOutput(), Console.Error);
var exitCode = await server.RunAsync();
return exitCode;
