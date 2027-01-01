// Veyra Playground Web Worker: runs the real Veyra compiler and IR interpreter
// compiled to .NET WebAssembly. A stopped or timed-out run terminates this worker
// and creates a clean one, which isolates programs from the page and from each other.
import { dotnet } from './engine/_framework/dotnet.js';

let api = null;
let bootPromise = null;

async function boot() {
  if (api) return;
  if (!bootPromise) {
    bootPromise = (async () => {
      const runtime = await dotnet.create();
      const config = runtime.getConfig();
      const exports = await runtime.getAssemblyExports(config.mainAssemblyName);
      api = exports.VeyraPlayground?.VeyraPlayground ?? exports.VeyraPlayground;
      if (!api || typeof api.run !== 'function') throw new Error('Veyra Playground exports were not found.');
      self.postMessage({ type: 'ready' });
    })();
  }
  return bootPromise;
}

self.onmessage = async (event) => {
  const { id, cmd, source, inputs } = event.data || {};
  try {
    if (!api) await boot();
    const raw = cmd === 'compile'
      ? api.compile(source ?? '')
      : cmd === 'runWithInputs'
        ? api.runWithInputs(source ?? '', JSON.stringify(Array.isArray(inputs) ? inputs : []))
        : api.run(source ?? '');
    self.postMessage({ type: 'result', id, raw });
  } catch (error) {
    self.postMessage({ type: 'error', id, error: String(error?.stack ?? error) });
  }
};

boot().catch((error) => {
  self.postMessage({ type: 'boot-error', error: String(error?.stack ?? error) });
});
