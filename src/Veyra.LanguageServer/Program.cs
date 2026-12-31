// Thin compatibility executable around the shared standalone server in Veyra.Cli.
// The implementation lives in Veyra.Cli/LanguageServer so 'veyra lsp' and this
// executable always run the exact same language server.
return Veyra.Cli.Program.CommandLsp(args, Console.Out, Console.Error);
