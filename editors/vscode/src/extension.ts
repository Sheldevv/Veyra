import * as vscode from 'vscode';
import * as fs from 'fs';
import * as path from 'path';
import * as cp from 'child_process';
import * as crypto from 'crypto';
import { LanguageClient, LanguageClientOptions, ServerOptions, TransportKind } from 'vscode-languageclient/node';

let client: LanguageClient | undefined;
let activeContext: vscode.ExtensionContext | undefined;
let outputChannel: vscode.OutputChannel;
let terminal: vscode.Terminal | undefined;
let restartTimer: NodeJS.Timeout | undefined;
let stopping = false;
let restarts = 0;

const REQUIRED_DOTNET_MAJOR = 10;
const DOTNET_DOWNLOAD_URL = 'https://dotnet.microsoft.com/download/dotnet/10.0';

interface ResolvedCommand {
    command: string;
    args: string[];
    description: string;
    source?: string;
}

export interface DotnetRuntime {
    host?: string;
    version?: string;
    error?: string;
}

export interface ServerResolution {
    command?: ResolvedCommand;
    error?: string;
}

export function activate(context: vscode.ExtensionContext): void {
    activeContext = context;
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
        const result = cp.spawnSync(locator, [name], { encoding: 'utf8', timeout: 5000 });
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

function findDotnetHost(): string | undefined {
    const exe = process.platform === 'win32' ? 'dotnet.exe' : 'dotnet';
    const home = process.env.HOME || process.env.USERPROFILE || '';
    const roots = [
        process.env.DOTNET_ROOT,
        process.env.DOTNET_ROOT_X64,
        process.env.DOTNET_ROOT_ARM64,
        process.env.DOTNET_ROOT_X86,
        home ? path.join(home, '.dotnet') : '',
        process.platform === 'win32' && process.env.ProgramFiles ? path.join(process.env.ProgramFiles, 'dotnet') : '',
        process.platform === 'win32' && process.env['ProgramFiles(x86)'] ? path.join(process.env['ProgramFiles(x86)']!, 'dotnet') : '',
        process.platform === 'win32' && process.env.LOCALAPPDATA ? path.join(process.env.LOCALAPPDATA, 'Microsoft', 'dotnet') : '',
        process.platform === 'darwin' ? '/usr/local/share/dotnet' : '',
        process.platform === 'darwin' ? '/opt/homebrew/share/dotnet' : '',
        process.platform === 'linux' ? '/usr/share/dotnet' : '',
        process.platform === 'linux' ? '/usr/lib/dotnet' : '',
    ];
    for (const root of roots) {
        if (!root) continue;
        const candidate = path.join(root, exe);
        if (fs.existsSync(candidate)) return candidate;
    }
    return findOnPath('dotnet');
}

function compareVersions(a: string, b: string): number {
    const parse = (value: string) => value.split(/[.+-]/).slice(0, 3).map((part) => parseInt(part, 10) || 0);
    const pa = parse(a);
    const pb = parse(b);
    for (let i = 0; i < 3; i++) {
        if ((pa[i] || 0) !== (pb[i] || 0)) return (pa[i] || 0) - (pb[i] || 0);
    }
    return 0;
}

function inspectDotnet(host: string): DotnetRuntime {
    let result: cp.SpawnSyncReturns<string>;
    try {
        result = cp.spawnSync(host, ['--list-runtimes'], { encoding: 'utf8', timeout: 10000 });
    } catch (error) {
        const detail = error instanceof Error ? error.message : String(error);
        return { error: `Could not run the .NET host "${host}": ${detail}. Install the .NET 10 runtime from ${DOTNET_DOWNLOAD_URL}, or set "veyra.dotnet.path" to a .NET 10+ dotnet executable.` };
    }
    if (result.error) {
        return { error: `Could not run the .NET host "${host}": ${result.error.message}. Install the .NET 10 runtime from ${DOTNET_DOWNLOAD_URL}, or set "veyra.dotnet.path" to a .NET 10+ dotnet executable.` };
    }
    if (result.status !== 0) {
        const detail = (result.stderr || result.stdout || '').trim();
        return { error: `The .NET host "${host}" failed to list runtimes${detail ? ': ' + detail : ''}. Install the .NET 10 runtime from ${DOTNET_DOWNLOAD_URL}, or set "veyra.dotnet.path" to a .NET 10+ dotnet executable.` };
    }
    const versions: string[] = [];
    for (const line of (result.stdout || '').split(/\r?\n/)) {
        const match = /^Microsoft\.NETCore\.App\s+([^\s]+)/.exec(line.trim());
        if (match) versions.push(match[1]);
    }
    const compatible = versions
        .filter((version) => parseInt(version.split('.')[0], 10) >= REQUIRED_DOTNET_MAJOR)
        .sort(compareVersions);
    if (compatible.length === 0) {
        const found = versions.length > 0 ? `Found Microsoft.NETCore.App: ${versions.join(', ')}.` : 'No Microsoft.NETCore.App runtime was reported.';
        return { error: `The Veyra language server needs the .NET ${REQUIRED_DOTNET_MAJOR} runtime or newer. ${found} Install the .NET ${REQUIRED_DOTNET_MAJOR} runtime from ${DOTNET_DOWNLOAD_URL} and reload VS Code, or set "veyra.dotnet.path" to a .NET ${REQUIRED_DOTNET_MAJOR}+ dotnet executable.` };
    }
    return { host, version: compatible[compatible.length - 1] };
}

export function resolveDotnetRuntime(): DotnetRuntime {
    const configured = (getConfig().get<string>('dotnet.path') || '').trim();
    if (configured) {
        if (!fs.existsSync(configured)) {
            return { error: `Configured "veyra.dotnet.path" does not exist: ${configured}. Set it to a .NET ${REQUIRED_DOTNET_MAJOR}+ "dotnet" executable, or clear it to detect the installed runtime automatically.` };
        }
        return inspectDotnet(configured);
    }
    const host = findDotnetHost();
    if (!host) {
        return { error: `The .NET ${REQUIRED_DOTNET_MAJOR} runtime was not found. The Veyra language server needs .NET ${REQUIRED_DOTNET_MAJOR} or newer (Microsoft.NETCore.App). Install the .NET ${REQUIRED_DOTNET_MAJOR} runtime from ${DOTNET_DOWNLOAD_URL} and reload VS Code, or set "veyra.dotnet.path" to a .NET ${REQUIRED_DOTNET_MAJOR}+ dotnet executable.` };
    }
    return inspectDotnet(host);
}

function resolveDotnet(): string {
    const runtime = resolveDotnetRuntime();
    return runtime.host || (process.platform === 'win32' ? 'dotnet.exe' : 'dotnet');
}

function currentRuntimeIdentifier(): string | undefined {
    const arch = process.arch === 'arm64' ? 'arm64' : process.arch === 'x64' ? 'x64' : undefined;
    if (!arch) return undefined;
    if (process.platform === 'win32') return `win-${arch}`;
    if (process.platform === 'linux') return `linux-${arch}`;
    if (process.platform === 'darwin') return `osx-${arch}`;
    return undefined;
}

function platformSupportError(): string | undefined {
    if (!currentRuntimeIdentifier()) {
        return `The Veyra extension supports Windows, Linux and macOS on x64 and ARM64. This platform (${process.platform}/${process.arch}) is not supported.`;
    }
    return undefined;
}

function candidateServerPaths(context: vscode.ExtensionContext): string[] {
    const results: string[] = [];
    // Framework-dependent server shared across Windows, Linux and macOS (x64 and ARM64).
    // The extension launches this with the installed .NET 10+ runtime.
    results.push(path.join(context.extensionPath, 'server', 'veyra.dll'));
    results.push(path.join(context.extensionPath, 'server', 'Veyra.LanguageServer.dll'));
    // Legacy/self-hosted layouts remain supported when someone supplies them.
    const rid = currentRuntimeIdentifier();
    const serverExe = process.platform === 'win32' ? 'veyra-lsp.exe' : 'veyra-lsp';
    if (rid) results.push(path.join(context.extensionPath, 'server', rid, serverExe));
    results.push(path.join(context.extensionPath, 'server', serverExe));
    return results;
}

function commandForServerPath(serverPath: string, runtime: DotnetRuntime): ResolvedCommand | undefined {
    if (!serverPath.toLowerCase().endsWith('.dll')) {
        return { command: serverPath, args: ['--stdio'], description: serverPath };
    }
    if (!runtime.host) return undefined;
    const isCliDll = path.basename(serverPath).toLowerCase() === 'veyra.dll';
    const args = isCliDll ? [serverPath, 'lsp', '--stdio'] : [serverPath, '--stdio'];
    const description = `${runtime.host} ${args.join(' ')}`;
    return { command: runtime.host, args, description };
}

export function resolveServer(context: vscode.ExtensionContext): ServerResolution {
    const platformError = platformSupportError();
    if (platformError) return { error: platformError };

    const configured = (getConfig().get<string>('server.path') || process.env.VEYRA_SERVER_PATH || '').trim();
    if (configured) {
        if (!fs.existsSync(configured)) {
            return { error: `Configured language server path does not exist: ${configured}. Set "veyra.server.path" to a valid Veyra language server DLL/executable, or clear it to use the bundled server.` };
        }
        if (configured.toLowerCase().endsWith('.dll')) {
            const runtime = resolveDotnetRuntime();
            if (!runtime.host) return { error: runtime.error };
            const command = commandForServerPath(configured, runtime);
            return command ? { command: { ...command, source: `configured (veyra.server.path/VEYRA_SERVER_PATH): ${configured}` } } : { error: runtime.error ?? `Could not launch language server: ${configured}` };
        }
        return { command: { command: configured, args: ['--stdio'], description: configured, source: `configured (veyra.server.path/VEYRA_SERVER_PATH): ${configured}` } };
    }

    // Only launch the server bundled with this installed extension. Do not scan the workspace
    // or parent folders for Veyra.sln build output: stale development binaries could silently
    // override the packaged server. A custom server must be selected explicitly via
    // veyra.server.path or VEYRA_SERVER_PATH.
    for (const candidate of candidateServerPaths(context)) {
        if (!fs.existsSync(candidate)) continue;
        if (candidate.toLowerCase().endsWith('.dll')) {
            const runtime = resolveDotnetRuntime();
            if (!runtime.host) return { error: runtime.error };
            const command = commandForServerPath(candidate, runtime);
            return command ? { command: { ...command, source: `bundled: ${candidate}` } } : { error: runtime.error ?? `Could not launch language server: ${candidate}` };
        }
        return { command: { command: candidate, args: ['--stdio'], description: candidate, source: `bundled: ${candidate}` } };
    }

    return { error: 'Veyra language server not found. Reinstall the Veyra VS Code extension, or set "veyra.server.path" explicitly to a language server DLL/executable.' };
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
    const server = resolveServer(context).command;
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

async function showServerError(message: string): Promise<void> {
    outputChannel.appendLine('[server] ' + message);
    let choice: string | undefined;
    try {
        choice = await Promise.resolve(vscode.window.showErrorMessage(message, 'Open .NET Download', 'Open Settings'));
    } catch {
        // UI errors must not break activation.
    }
    if (choice === 'Open .NET Download' && vscode.env?.openExternal) {
        void vscode.env.openExternal(vscode.Uri.parse(DOTNET_DOWNLOAD_URL));
    } else if (choice === 'Open Settings' && vscode.commands?.executeCommand) {
        void vscode.commands.executeCommand('workbench.action.openSettings', 'veyra.dotnet.path');
    }
}

function fileSha256(filePath: string): string | undefined {
    try {
        if (!filePath || !fs.existsSync(filePath) || !fs.statSync(filePath).isFile()) return undefined;
        return crypto.createHash('sha256').update(fs.readFileSync(filePath)).digest('hex');
    } catch {
        return undefined;
    }
}

function extensionVersion(context: vscode.ExtensionContext): string {
    try {
        const packaged = (context.extension as unknown as { packageJSON?: { version?: string } } | undefined)?.packageJSON?.version;
        if (packaged) return packaged;
        const packagePath = path.join(context.extensionPath, 'package.json');
        if (fs.existsSync(packagePath)) return JSON.parse(fs.readFileSync(packagePath, 'utf8')).version || 'unknown';
    } catch {
        // fall through
    }
    return 'unknown';
}

async function startLanguageServer(context: vscode.ExtensionContext): Promise<boolean> {
    const resolution = resolveServer(context);
    if (!resolution.command) {
        await showServerError(resolution.error ?? 'Veyra language server not found.');
        return false;
    }
    const server = resolution.command;
    outputChannel.appendLine(`[server] extension: veyra-language@${extensionVersion(context)} path=${context.extensionPath}`);
    outputChannel.appendLine(`[server] selected: ${server.description} (${server.source ?? 'unknown source'})`);
    const selectedFile = server.args.find((arg) => /\.(dll|exe)$/i.test(arg)) ?? server.command;
    const selectedHash = fileSha256(selectedFile);
    if (selectedHash) outputChannel.appendLine(`[server] file: ${selectedFile} sha256=${selectedHash}`);
    const bundledServer = path.join(context.extensionPath, 'server', 'veyra.dll');
    const bundledHash = fileSha256(bundledServer);
    if (bundledHash) outputChannel.appendLine(`[server] bundled: ${bundledServer} sha256=${bundledHash}`);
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
            fileEvents: [
                vscode.workspace.createFileSystemWatcher('**/*.vey'),
                vscode.workspace.createFileSystemWatcher('**/veyra.toml'),
                vscode.workspace.createFileSystemWatcher('**/veyra.lock.json'),
                vscode.workspace.createFileSystemWatcher('**/obj/project.assets.json'),
            ],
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
        return true;
    } catch (error) {
        if (client === newClient) client = undefined;
        const detail = error instanceof Error ? error.message : String(error);
        await showServerError(`Veyra language server failed to start (${detail}). Check that the .NET ${REQUIRED_DOTNET_MAJOR} runtime is installed and that "veyra.dotnet.path" points to a compatible dotnet executable.`);
        return false;
    }
}

function scheduleRestart(context: vscode.ExtensionContext): void {
    if (stopping || restartTimer) return;
    restarts++;
    if (restarts > 5) {
        outputChannel.appendLine('[server] too many crashes; not restarting automatically.');
        void showServerError('The Veyra language server stopped repeatedly. Use "Veyra: Restart Language Server" after checking the Veyra output channel.');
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
    const extContext = context ?? activeContext ?? ({ extensionPath: extensionPathFromClient() } as vscode.ExtensionContext);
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
    const started = await startLanguageServer(extContext);
    if (showMessage && started) void vscode.window.showInformationMessage('Veyra language server restarted.');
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
    const context = activeContext ?? ({ extensionPath: extensionPathFromClient() } as vscode.ExtensionContext);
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
    const context = activeContext ?? ({ extensionPath: extensionPathFromClient() } as vscode.ExtensionContext);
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
    const context = activeContext ?? ({ extensionPath: extensionPathFromClient() } as vscode.ExtensionContext);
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
