import * as vscode from 'vscode';
import * as fs from 'fs';
import * as path from 'path';
import * as cp from 'child_process';
import { LanguageClient, LanguageClientOptions, ServerOptions, TransportKind } from 'vscode-languageclient/node';

let client: LanguageClient | undefined;
let outputChannel: vscode.OutputChannel;
let terminal: vscode.Terminal | undefined;
let restartTimer: NodeJS.Timeout | undefined;
let stopping = false;
let restarts = 0;

interface ResolvedCommand {
    command: string;
    args: string[];
    description: string;
}

export function activate(context: vscode.ExtensionContext): void {
    outputChannel = vscode.window.createOutputChannel('Veyra');
    context.subscriptions.push(outputChannel);

    context.subscriptions.push(
        vscode.commands.registerCommand('veyra.runProject', () => runCliInTerminal(['run'], 'Veyra: Run')),
        vscode.commands.registerCommand('veyra.buildDebug', () => runCliInTerminal(['build'], 'Veyra: Build Debug')),
        vscode.commands.registerCommand('veyra.buildRelease', () => runCliInTerminal(['build', '--release'], 'Veyra: Build Release')),
        vscode.commands.registerCommand('veyra.checkProject', () => runCliInTerminal(['check'], 'Veyra: Check Project')),
        vscode.commands.registerCommand('veyra.formatDocument', () => formatActiveDocument()),
        vscode.commands.registerCommand('veyra.restartLanguageServer', () => restartLanguageServer(true)),
        vscode.commands.registerCommand('veyra.showGeneratedCSharp', () => showGeneratedCSharp()),
        vscode.workspace.onDidChangeConfiguration((e) => {
            if (e.affectsConfiguration('veyra.server.path') || e.affectsConfiguration('veyra.dotnet.path')) {
                restartLanguageServer(false);
            }
        })
    );

    void startLanguageServer(context);
}

export async function deactivate(): Promise<void> {
    stopping = true;
    if (restartTimer) {
        clearTimeout(restartTimer);
        restartTimer = undefined;
    }
    if (client) {
        const current = client;
        client = undefined;
        await current.stop().catch(() => undefined);
    }
}

function getConfig(): vscode.WorkspaceConfiguration {
    return vscode.workspace.getConfiguration('veyra');
}

function workspaceRoot(): string | undefined {
    const folders = vscode.workspace.workspaceFolders;
    if (!folders || folders.length === 0) return undefined;
    return folders[0].uri.fsPath;
}

function findOnPath(name: string): string | undefined {
    const isWindows = process.platform === 'win32';
    const locator = isWindows ? 'where' : 'which';
    try {
        const result = cp.spawnSync(locator, [name], { encoding: 'utf8' });
        if (result.status === 0 && result.stdout) {
            const first = result.stdout.split(/\r?\n/).map((l) => l.trim()).find((l) => l.length > 0);
            if (first && fs.existsSync(first)) return first;
        }
    } catch {
        // ignore
    }
    const pathVar = process.env.PATH || '';
    for (const dir of pathVar.split(path.delimiter)) {
        if (!dir) continue;
        const candidate = path.join(dir, isWindows ? name + '.exe' : name);
        if (fs.existsSync(candidate)) return candidate;
    }
    return undefined;
}

function resolveDotnet(): string {
    const configured = (getConfig().get<string>('dotnet.path') || '').trim();
    if (configured && fs.existsSync(configured)) return configured;
    const exe = process.platform === 'win32' ? 'dotnet.exe' : 'dotnet';
    const roots = [process.env.DOTNET_ROOT, process.env.DOTNET_ROOT_X64, path.join(process.env.HOME || process.env.USERPROFILE || '', '.dotnet')];
    for (const root of roots) {
        if (!root) continue;
        const candidate = path.join(root, exe);
        if (fs.existsSync(candidate)) return candidate;
    }
    const onPath = findOnPath('dotnet');
    if (onPath) return onPath;
    return 'dotnet';
}

function currentRuntimeIdentifier(): string | undefined {
    const arch = process.arch === 'arm64' ? 'arm64' : process.arch === 'x64' ? 'x64' : undefined;
    if (!arch) return undefined;
    if (process.platform === 'win32') return `win-${arch}`;
    if (process.platform === 'linux') return `linux-${arch}`;
    if (process.platform === 'darwin') return `osx-${arch}`;
    return undefined;
}

function candidateServerDlls(context: vscode.ExtensionContext): string[] {
    const results: string[] = [];
    const configurations = ['Debug', 'Release'];
    // Bundled self-contained language server in release VSIX packages.
    const rid = currentRuntimeIdentifier();
    const serverExe = process.platform === 'win32' ? 'veyra-lsp.exe' : 'veyra-lsp';
    if (rid) results.push(path.join(context.extensionPath, 'server', rid, serverExe));
    results.push(path.join(context.extensionPath, 'server', 'Veyra.LanguageServer.dll'));
    results.push(path.join(context.extensionPath, 'server', 'Veyra.LanguageServer'));
    results.push(path.join(context.extensionPath, 'server', serverExe));
    const addRepoCandidates = (start: string | undefined) => {
        if (!start) return;
        let dir = path.resolve(start);
        for (let depth = 0; depth < 6; depth++) {
            if (fs.existsSync(path.join(dir, 'Veyra.sln'))) {
                for (const configuration of configurations) {
                    results.push(path.join(dir, 'src', 'Veyra.LanguageServer', 'bin', configuration, 'net10.0', 'Veyra.LanguageServer.dll'));
                }
                break;
            }
            const parent = path.dirname(dir);
            if (parent === dir) break;
            dir = parent;
        }
    };
    addRepoCandidates(context.extensionPath);
    addRepoCandidates(workspaceRoot());
    for (const folder of vscode.workspace.workspaceFolders || []) addRepoCandidates(folder.uri.fsPath);
    return results;
}

function resolveServer(context: vscode.ExtensionContext): ResolvedCommand | undefined {
    const configured = (getConfig().get<string>('server.path') || process.env.VEYRA_SERVER_PATH || '').trim();
    const dotnet = resolveDotnet();
    if (configured) {
        if (!fs.existsSync(configured)) {
            outputChannel.appendLine(`[server] configured path does not exist: ${configured}`);
            return undefined;
        }
        if (configured.toLowerCase().endsWith('.dll')) {
            return { command: dotnet, args: [configured, '--stdio'], description: `dotnet ${configured}` };
        }
        return { command: configured, args: ['--stdio'], description: configured };
    }
    for (const candidate of candidateServerDlls(context)) {
        if (!fs.existsSync(candidate)) continue;
        if (candidate.toLowerCase().endsWith('.dll')) {
            return { command: dotnet, args: [candidate, '--stdio'], description: `dotnet ${candidate}` };
        }
        return { command: candidate, args: ['--stdio'], description: candidate };
    }
    return undefined;
}

function resolveCli(context: vscode.ExtensionContext): ResolvedCommand {
    const configured = (getConfig().get<string>('cli.path') || process.env.VEYRA_CLI_PATH || '').trim();
    const dotnet = resolveDotnet();
    if (configured && fs.existsSync(configured)) {
        if (configured.toLowerCase().endsWith('.dll')) return { command: dotnet, args: [configured], description: `dotnet ${configured}` };
        return { command: configured, args: [], description: configured };
    }
    const exeNames = process.platform === 'win32' ? ['veyra.exe', 'veyra.cmd', 'veyra.bat'] : ['veyra'];
    // Development layouts: repo build output next to the extension or inside the workspace.
    const roots = [path.resolve(context.extensionPath, '..', '..'), workspaceRoot()].filter((r): r is string => !!r);
    for (const root of roots) {
        for (const configuration of ['Debug', 'Release']) {
            const dir = path.join(root, 'src', 'Veyra.Cli', 'bin', configuration, 'net10.0');
            for (const name of exeNames) {
                const candidate = path.join(dir, name);
                if (fs.existsSync(candidate)) return { command: candidate, args: [], description: candidate };
            }
            const dll = path.join(dir, 'veyra.dll');
            if (fs.existsSync(dll)) return { command: dotnet, args: [dll], description: `dotnet ${dll}` };
        }
    }
    // Sibling of the language server (installed layouts place the CLI next to the server).
    const server = resolveServer(context);
    if (server) {
        const serverPath = server.args[0] || server.command;
        const dir = path.dirname(serverPath);
        for (const name of exeNames) {
            const candidate = path.join(dir, name);
            if (fs.existsSync(candidate)) return { command: candidate, args: [], description: candidate };
        }
        const dll = path.join(dir, 'veyra.dll');
        if (fs.existsSync(dll)) return { command: dotnet, args: [dll], description: `dotnet ${dll}` };
    }
    const onPath = findOnPath('veyra');
    if (onPath) return { command: onPath, args: [], description: onPath };
    return { command: 'veyra', args: [], description: 'veyra (PATH)' };
}

async function startLanguageServer(context: vscode.ExtensionContext): Promise<void> {
    const server = resolveServer(context);
    if (!server) {
        const message = 'Veyra language server not found. Build it with "dotnet build src/Veyra.LanguageServer/Veyra.LanguageServer.csproj" or set "veyra.server.path".';
        outputChannel.appendLine('[server] ' + message);
        void vscode.window.showErrorMessage(message);
        return;
    }
    outputChannel.appendLine(`[server] starting: ${server.description}`);
    const serverOptions: ServerOptions = {
        command: server.command,
        args: server.args,
        transport: TransportKind.stdio,
    };
    const clientOptions: LanguageClientOptions = {
        documentSelector: [
            { scheme: 'file', language: 'veyra' },
            { scheme: 'untitled', language: 'veyra' },
        ],
        outputChannel,
        traceOutputChannel: outputChannel,
        synchronize: {
            fileEvents: vscode.workspace.createFileSystemWatcher('**/*.vey'),
        },
    };
    const newClient = new LanguageClient('veyra', 'Veyra Language Server', serverOptions, clientOptions);
    client = newClient;
    newClient.onDidChangeState((event) => {
        outputChannel.appendLine(`[server] state: ${event.oldState} -> ${event.newState}`);
        // State 1 is Stopped. Restart after an unexpected crash.
        if (!stopping && client === newClient && ((event.newState as unknown as number) === 1 || (event.newState as unknown as string) === 'Stopped')) {
            scheduleRestart(context);
        }
    });
    try {
        await newClient.start();
        restarts = 0;
        outputChannel.appendLine('[server] running');
    } catch (error) {
        const detail = error instanceof Error ? error.message : String(error);
        outputChannel.appendLine(`[server] failed to start: ${detail}`);
        const message = `Veyra language server failed to start (${detail}). Check that the .NET SDK is installed or set "veyra.dotnet.path"/"veyra.server.path".`;
        void vscode.window.showErrorMessage(message);
    }
}

function scheduleRestart(context: vscode.ExtensionContext): void {
    if (stopping || restartTimer) return;
    restarts++;
    if (restarts > 5) {
        outputChannel.appendLine('[server] too many crashes; not restarting automatically.');
        void vscode.window.showErrorMessage('The Veyra language server stopped repeatedly. Use "Veyra: Restart Language Server" after checking the output channel.');
        return;
    }
    const delay = Math.min(1000 * restarts, 5000);
    outputChannel.appendLine(`[server] restarting in ${delay} ms`);
    restartTimer = setTimeout(() => {
        restartTimer = undefined;
        void restartLanguageServer(false, context);
    }, delay);
}

async function restartLanguageServer(showMessage: boolean, context?: vscode.ExtensionContext): Promise<void> {
    const extContext = context ?? { extensionPath: extensionPathFromClient() } as vscode.ExtensionContext;
    stopping = true;
    if (restartTimer) {
        clearTimeout(restartTimer);
        restartTimer = undefined;
    }
    if (client) {
        const current = client;
        client = undefined;
        try {
            await current.stop();
        } catch {
            // ignore stop errors; the process is gone
        }
    }
    stopping = false;
    await startLanguageServer(extContext);
    if (showMessage) void vscode.window.showInformationMessage('Veyra language server restarted.');
}

function extensionPathFromClient(): string {
    // The extension path is stable for the lifetime of the process; fall back to the module location when needed.
    return path.resolve(__dirname, '..');
}

function quoteForShell(value: string): string {
    if (/^[A-Za-z0-9_./:@%+=,-]+$/.test(value)) return value;
    if (process.platform === 'win32') return '"' + value.replace(/"/g, '""') + '"';
    return "'" + value.replace(/'/g, "'\\''") + "'";
}

function cliCommandLine(cli: ResolvedCommand, args: string[]): string {
    return [cli.command, ...cli.args, ...args].map(quoteForShell).join(' ');
}

function runCliInTerminal(args: string[], title: string): void {
    const context = { extensionPath: extensionPathFromClient() } as vscode.ExtensionContext;
    const cli = resolveCli(context);
    const cwd = workspaceRoot() || (vscode.window.activeTextEditor ? path.dirname(vscode.window.activeTextEditor.document.uri.fsPath) : undefined);
    if (terminal) terminal.dispose();
    terminal = vscode.window.createTerminal({ name: 'Veyra', cwd });
    terminal.show(true);
    outputChannel.appendLine(`[cli] ${title}: ${cliCommandLine(cli, args)}`);
    terminal.sendText(cliCommandLine(cli, args), true);
}

async function formatActiveDocument(): Promise<void> {
    const editor = vscode.window.activeTextEditor;
    if (!editor) {
        void vscode.window.showWarningMessage('Open a Veyra file to format it.');
        return;
    }
    if (editor.document.languageId === 'veyra' && client) {
        try {
            await vscode.commands.executeCommand('editor.action.formatDocument');
            return;
        } catch {
            // fall through to the CLI formatter
        }
    }
    const context = { extensionPath: extensionPathFromClient() } as vscode.ExtensionContext;
    const cli = resolveCli(context);
    const file = editor.document.uri.fsPath;
    const cwd = workspaceRoot() || path.dirname(file);
    if (terminal) terminal.dispose();
    terminal = vscode.window.createTerminal({ name: 'Veyra', cwd });
    terminal.show(true);
    terminal.sendText(cliCommandLine(cli, ['format', file]), true);
}

function execCli(cli: ResolvedCommand, args: string[], cwd: string): Promise<{ code: number; stdout: string; stderr: string }> {
    return new Promise((resolve) => {
        const child = cp.spawn(cli.command, [...cli.args, ...args], { cwd, shell: false });
        let stdout = '';
        let stderr = '';
        child.stdout.on('data', (d) => (stdout += d.toString()));
        child.stderr.on('data', (d) => (stderr += d.toString()));
        child.on('error', (error) => resolve({ code: -1, stdout, stderr: stderr + error.message }));
        child.on('close', (code) => resolve({ code: code ?? -1, stdout, stderr }));
    });
}

async function showGeneratedCSharp(): Promise<void> {
    const editor = vscode.window.activeTextEditor;
    const cwd = workspaceRoot() || (editor ? path.dirname(editor.document.uri.fsPath) : undefined);
    if (!cwd) {
        void vscode.window.showWarningMessage('Open a Veyra project or file first.');
        return;
    }
    const context = { extensionPath: extensionPathFromClient() } as vscode.ExtensionContext;
    const cli = resolveCli(context);
    const outDir = path.join(cwd, '.veyra', 'generated');
    const args = ['transpile'];
    if (editor && editor.document.languageId === 'veyra' && editor.document.uri.scheme === 'file') {
        args.push(editor.document.uri.fsPath);
    }
    args.push('-o', outDir);
    outputChannel.appendLine(`[cli] ${cliCommandLine(cli, args)}`);
    const result = await execCli(cli, args, cwd);
    if (result.stdout) outputChannel.appendLine(result.stdout.trim());
    if (result.stderr) outputChannel.appendLine(result.stderr.trim());
    if (result.code !== 0) {
        const detail = (result.stderr || result.stdout).trim().split(/\r?\n/).slice(0, 3).join(' ');
        void vscode.window.showErrorMessage(`veyra transpile failed (exit ${result.code})${detail ? ': ' + detail : ''}. See the Veyra output channel.`);
        outputChannel.show(true);
        return;
    }
    if (!fs.existsSync(outDir)) {
        void vscode.window.showWarningMessage('No generated C# was produced.');
        return;
    }
    const files = fs.readdirSync(outDir).filter((f) => f.toLowerCase().endsWith('.cs')).map((f) => path.join(outDir, f));
    if (files.length === 0) {
        void vscode.window.showWarningMessage('No generated C# file was found in .veyra/generated.');
        return;
    }
    files.sort((a, b) => fs.statSync(b).mtimeMs - fs.statSync(a).mtimeMs);
    const content = fs.readFileSync(files[0], 'utf8');
    const doc = await vscode.workspace.openTextDocument({ language: 'csharp', content });
    await vscode.window.showTextDocument(doc, { preview: true });
}
