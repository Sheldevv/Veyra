import { createVeyraEditor } from '/assets/playground-editor.js';

const EXAMPLES = [
  {
    id: 'hello',
    label: 'Hello World',
    code: `import std

fn main() {
    print("Hello, Veyra!")
    print("Write Veyra. Access .NET. Ship everywhere.")
}
`,
  },
  {
    id: 'input',
    label: 'Interactive input',
    note: 'std.io.input() pauses the program and shows an input field below the output. The same source works unchanged with veyra run.',
    code: `using std
using std.io

fn main() {
    name = input("Name: ")
    age = input<uint>("Age: ")

    print(\`Hello, \${name}!\`)
    print(\`You are \${age} years old.\`)
}
`,
  },
  {
    id: 'functions',
    label: 'Variables & functions',
    code: `import std

fn greet(name: string) -> string {
    return "Hello, " + name + "!"
}

fn sum(a: int, b: int) -> int {
    return a + b
}

fn main() {
    language = "Veyra"
    version = 1.2
    print(greet(language))
    print("2 + 3 = " + toString(sum(2, 3)))
    print("version " + toString(version))
}
`,
  },
  {
    id: 'collections',
    label: 'Collections & lambdas',
    code: `import std

fn main() {
    numbers = [1, 2, 3, 4, 5, 6]
    evens = numbers.filter((n) => n % 2 == 0)
    doubled = evens.map((n) => n * 10)
    print("evens: " + toString(evens))
    print("doubled: " + toString(doubled))
    print("sum: " + toString(doubled.reduce(0, (a, b) => a + b)))

    scores = {"Ada": 98, "Linus": 91}
    scores["Grace"] = 100
    for name in scores.keys() {
        print(name + " -> " + toString(scores[name]))
    }

    unique = {"veyra", "dotnet", "veyra"}
    print("unique tags: " + toString(unique.length))
}
`,
  },
  {
    id: 'classes',
    label: 'Classes & structs',
    code: `import std

class Animal(name: string) {
    health = 100
    fn speak() -> string {
        return self.name + " makes a sound"
    }
}

class Dog(name: string) extends Animal(name) {
    override fn speak() -> string {
        return self.name + " says woof"
    }
}

struct Point {
    x: int
    y: int
}

fn main() {
    dog = Dog("Rex")
    print(dog.speak())
    print("health: " + toString(dog.health))

    p = Point(3, 4)
    print("point: " + toString(p.x) + ", " + toString(p.y))

    label = match 2 {
        1 => "one",
        2 => "two",
        _ => "many"
    }
    print("match: " + label)
}
`,
  },
  {
    id: 'dotnet',
    label: '.NET interop',
    code: `import std
import System
using System

fn main() {
    Console.WriteLine("Hello from .NET interop")
    print("max(10, 42) = " + toString(Math.Max(10, 42)))
    print("sqrt(144) = " + toString(Math.Sqrt(144)))

    builder = new StringBuilder()
    builder.Append("Veyra ")
    builder.AppendLine("runs on .NET")
    Console.Write(builder.ToString())
}
`,
  },
  {
    id: 'browser',
    label: 'Browser-ready app',
    note: 'Pure Veyra program that also compiles for browser-wasm. Publish it with veyra publish --runtime browser-wasm and serve it with veyra serve.',
    code: `import std
import std.math

fn temperatureLabel(celsius: double) -> string {
    if celsius < 0.0 {
        return "freezing"
    }
    if celsius < 18.0 {
        return "cool"
    }
    if celsius < 28.0 {
        return "comfortable"
    }
    return "hot"
}

fn main() {
    samples = [-4.0, 14.5, 22.0, 31.0]
    for (c in samples) {
        print(toString(c) + " C -> " + temperatureLabel(c))
    }
    print("sqrt(2) = " + toString(math.sqrt(2.0)))
}
`,
  },
];

const engine = {
  worker: null,
  ready: false,
  starting: null,
  nextId: 1,
  pending: new Map(),
  bootError: null,
  async start() {
    if (this.ready && this.worker) return;
    if (this.starting) return this.starting;
    this.terminate('Engine restarted.');
    this.bootError = null;
    this.starting = new Promise((resolve, reject) => {
      let worker;
      try {
        worker = new Worker('/playground/playground-worker.js', { type: 'module' });
      } catch (error) {
        this.starting = null;
        reject(error);
        return;
      }
      this.worker = worker;
      const bootTimer = setTimeout(() => {
        if (this.worker === worker && !this.ready) {
          this.terminate('Engine start timed out.');
          reject(new Error('The Veyra WebAssembly engine did not start in time.'));
        }
      }, 60000);
      worker.onmessage = (event) => {
        const message = event.data || {};
        if (message.type === 'ready') {
          clearTimeout(bootTimer);
          this.ready = true;
          this.starting = null;
          resolve();
          return;
        }
        if (message.type === 'boot-error') {
          clearTimeout(bootTimer);
          this.bootError = message.error;
          this.terminate('Engine failed to start.');
          reject(new Error(message.error || 'The Veyra WebAssembly engine failed to start.'));
          return;
        }
        const pending = this.pending.get(message.id);
        if (!pending) return;
        this.pending.delete(message.id);
        clearTimeout(pending.timer);
        if (message.type === 'error') pending.reject(new Error(message.error || 'Playground worker error.'));
        else pending.resolve(message.raw);
      };
      worker.onerror = (event) => {
        const error = new Error(event.message || 'Playground worker crashed.');
        this.failAll(error);
        if (this.worker === worker) {
          this.ready = false;
          this.starting = null;
        }
        reject(error);
      };
    }).catch((error) => {
      this.starting = null;
      throw error;
    });
    return this.starting;
  },
  call(cmd, source, timeoutMs = 0, inputs = null) {
    this.ready = this.ready && !!this.worker;
    return this.start().then(() => new Promise((resolve, reject) => {
      const worker = this.worker;
      if (!worker) { reject(new Error('The Veyra engine is not available.')); return; }
      const id = this.nextId++;
      let timer = null;
      if (timeoutMs > 0) {
        timer = setTimeout(() => {
          if (!this.pending.has(id)) return;
          this.pending.delete(id);
          this.terminate('Execution timed out.');
          reject(Object.assign(new Error('Execution timed out.'), { timeout: true }));
        }, timeoutMs);
      }
      this.pending.set(id, { resolve, reject, timer });
      worker.postMessage({ id, cmd, source, inputs });
    }));
  },
  terminate(reason) {
    this.ready = false;
    this.starting = null;
    if (this.worker) {
      try { this.worker.terminate(); } catch (_) { /* ignore */ }
      this.worker = null;
    }
    this.failAll(new Error(reason || 'Engine stopped.'));
  },
  failAll(error) {
    for (const pending of this.pending.values()) {
      if (pending.timer) clearTimeout(pending.timer);
      pending.reject(error);
    }
    this.pending.clear();
  },
  stop() {
    this.terminate('Execution stopped by user.');
  },
};

function base64UrlEncode(text) {
  const bytes = new TextEncoder().encode(text);
  let binary = '';
  for (const byte of bytes) binary += String.fromCharCode(byte);
  return btoa(binary).replace(/\+/g, '-').replace(/\//g, '_').replace(/=+$/g, '');
}
function base64UrlDecode(encoded) {
  try {
    const normalized = encoded.replace(/-/g, '+').replace(/_/g, '/');
    const padded = normalized + '==='.slice((normalized.length + 3) % 4);
    const binary = atob(padded);
    const bytes = Uint8Array.from(binary, (char) => char.charCodeAt(0));
    return new TextDecoder().decode(bytes);
  } catch (_) {
    return null;
  }
}

async function initPlayground() {
  const editorHost = document.getElementById('pg-editor');
  if (!editorHost) return;
  const outputEl = document.getElementById('pg-output');
  const diagnosticsEl = document.getElementById('pg-diagnostics');
  const diagListEl = document.getElementById('pg-diag-list');
  const statusDot = document.getElementById('pg-engine-dot');
  const statusText = document.getElementById('pg-engine-text');
  const cursorEl = document.getElementById('pg-cursor');
  const timingEl = document.getElementById('pg-timing');
  const toastEl = document.getElementById('pg-toast');
  const runBtn = document.getElementById('pg-run');
  const stopBtn = document.getElementById('pg-stop');
  const clearBtn = document.getElementById('pg-clear');
  const resetBtn = document.getElementById('pg-reset');
  const copyBtn = document.getElementById('pg-copy');
  const shareBtn = document.getElementById('pg-share');
  const exampleSelect = document.getElementById('pg-example');
  const noteEl = document.getElementById('pg-example-note');
  const layoutBtn = document.getElementById('pg-layout');
  const splitRange = document.getElementById('pg-split');
  const workspace = document.getElementById('pg-workspace');
  const inputForm = document.getElementById('pg-input-form');
  const inputField = document.getElementById('pg-input-field');
  const inputPrompt = document.getElementById('pg-input-prompt');
  let currentExample = EXAMPLES[0];
  let running = false;
  let awaitingInput = false;
  let pendingSource = '';
  let pendingInputs = [];
  let runStartedAt = 0;
  let lintTimer = null;
  let lintSequence = 0;
  let toastTimer = null;

  const params = new URLSearchParams(location.search);
  const sharedCode = params.get('code') ? base64UrlDecode(params.get('code')) : null;
  const initialCode = sharedCode && sharedCode.trim() ? sharedCode : currentExample.code;
  if (sharedCode && sharedCode.trim()) {
    currentExample = { id: 'shared', label: 'Shared snippet', code: sharedCode };
    const option = document.createElement('option');
    option.value = 'shared';
    option.textContent = 'Shared snippet';
    exampleSelect.appendChild(option);
  }
  EXAMPLES.forEach((example) => {
    const option = document.createElement('option');
    option.value = example.id;
    option.textContent = example.label;
    exampleSelect.appendChild(option);
  });
  exampleSelect.value = currentExample.id;
  if (noteEl) {
    noteEl.textContent = currentExample.note || '';
    noteEl.hidden = !currentExample.note;
  }

  function showToast(message) {
    if (!toastEl) return;
    toastEl.textContent = message;
    toastEl.classList.add('show');
    clearTimeout(toastTimer);
    toastTimer = setTimeout(() => toastEl.classList.remove('show'), 2200);
  }
  function setEngineStatus(state, text) {
    if (statusDot) statusDot.className = 'dot ' + state;
    if (statusText) statusText.textContent = text;
  }
  function setRunning(value) {
    running = value;
    runBtn.disabled = value || engine.starting !== null || engine.bootError !== null;
    stopBtn.disabled = !value;
  }
  function hideInputRequest() {
    awaitingInput = false;
    if (inputForm) inputForm.hidden = true;
    if (inputField) inputField.value = '';
  }
  function showInputRequest(prompt) {
    awaitingInput = true;
    if (inputPrompt) inputPrompt.textContent = prompt && prompt.trim() ? prompt : 'Input: ';
    if (inputForm) inputForm.hidden = false;
    if (inputField) {
      inputField.value = '';
      inputField.setAttribute('placeholder', 'Type your answer and press Enter');
      inputField.focus();
    }
  }
  function parseResult(raw) {
    try { return JSON.parse(raw); }
    catch (error) { return { ok: false, output: '', error: 'Invalid engine response: ' + error.message, diagnostics: [] }; }
  }
  function renderOutput(text) {
    outputEl.textContent = '';
    const lines = (text || '').split('\n');
    lines.forEach((line, index) => {
      if (index === lines.length - 1 && line === '') return;
      const span = document.createElement('span');
      if (line.startsWith('[error]') || line.startsWith('[unhandled error]')) span.className = 'err';
      else if (line.startsWith('[system]') || line.startsWith('[stopped]')) span.className = 'sys';
      else if (line.startsWith('[done]')) span.className = 'ok';
      span.textContent = line + '\n';
      outputEl.appendChild(span);
    });
    outputEl.scrollTop = outputEl.scrollHeight;
  }
  function renderDiagnostics(diagnostics) {
    const list = diagnostics || [];
    editor.setDiagnostics(list);
    diagListEl.textContent = '';
    diagnosticsEl.classList.toggle('has-items', list.length > 0);
    if (list.length === 0) return;
    list.forEach((diagnostic) => {
      const button = document.createElement('button');
      button.type = 'button';
      button.className = 'pg-diag ' + (diagnostic.severity === 'warning' ? 'warning' : 'error');
      button.innerHTML = '';
      const loc = document.createElement('span');
      loc.className = 'loc';
      loc.textContent = `${diagnostic.line || 1}:${diagnostic.column || 1}`;
      const code = document.createElement('span');
      code.className = 'code';
      code.textContent = diagnostic.code || 'diagnostic';
      const msg = document.createElement('span');
      msg.className = 'msg';
      msg.textContent = diagnostic.message || '';
      button.append(loc, code, msg);
      button.addEventListener('click', () => editor.gotoLine(diagnostic.line || 1));
      diagListEl.appendChild(button);
    });
  }
  function syncShareUrl(replace = true) {
    const url = new URL(location.href);
    url.searchParams.delete('code');
    const code = editor.getValue();
    if (code !== currentExample.code || currentExample.id === 'shared') url.searchParams.set('code', base64UrlEncode(code));
    const next = url.toString();
    if (replace) history.replaceState(null, '', next);
    return next;
  }
  function selectExample(id) {
    const found = EXAMPLES.find((item) => item.id === id);
    if (!found) return;
    currentExample = found;
    editor.setValue(found.code);
    renderDiagnostics([]);
    outputEl.textContent = '';
    hideInputRequest();
    timingEl.textContent = '';
    if (noteEl) { noteEl.textContent = found.note || ''; noteEl.hidden = !found.note; }
    history.replaceState(null, '', location.pathname);
    scheduleLint(0);
    editor.focus();
  }

  const editor = createVeyraEditor({
    parent: editorHost,
    initialDoc: initialCode,
    onDocChange() {
      history.replaceState(null, '', syncShareUrl(true));
      scheduleLint();
    },
    onCursor(cursor) {
      cursorEl.textContent = `Ln ${cursor.line}, Col ${cursor.column}`;
    },
  });

  function scheduleLint(delay = 420) {
    clearTimeout(lintTimer);
    lintTimer = setTimeout(runLint, delay);
  }
  async function runLint() {
    if (!engine.ready) return;
    const sequence = ++lintSequence;
    const code = editor.getValue();
    try {
      const raw = await engine.call('compile', code, 20000);
      if (sequence !== lintSequence) return;
      const result = parseResult(raw);
      editor.setFunctions(result.functions || []);
      renderDiagnostics(result.diagnostics || []);
    } catch (error) {
      if (sequence === lintSequence) {
        setEngineStatus('error', 'Engine unavailable: ' + error.message);
      }
    }
  }

  async function executeRun(source, inputs, started) {
    try {
      const raw = await engine.call('runWithInputs', source, 6500, inputs);
      const result = parseResult(raw);
      if (result.inputRequested) {
        renderOutput(result.output || '');
        renderDiagnostics(result.diagnostics || []);
        showInputRequest(result.prompt || '');
        return;
      }
      hideInputRequest();
      const elapsed = Math.round(performance.now() - started);
      timingEl.textContent = `Run: ${elapsed} ms`;
      let text = result.output || '';
      if (result.ok) {
        text += (text && !text.endsWith('\n') ? '\n' : '') + '[done] Program finished with exit code 0.\n';
      } else if (result.error === 'The program has compiler errors.') {
        text += (text && !text.endsWith('\n') ? '\n' : '') + '[error] Compilation failed. See the diagnostics below.\n';
      } else if (result.error) {
        text += (text && !text.endsWith('\n') ? '\n' : '') + '[error] ' + result.error + '\n';
      }
      renderOutput(text);
      editor.setFunctions(parseResult(await engine.call('compile', source, 20000)).functions || []);
      renderDiagnostics(result.diagnostics || []);
    } catch (error) {
      hideInputRequest();
      const elapsed = Math.round(performance.now() - started);
      timingEl.textContent = `Run: ${elapsed} ms`;
      if (error.timeout) {
        renderOutput('[stopped] Execution timed out after 6.5 seconds and the worker was terminated.\n');
        renderDiagnostics([]);
        setEngineStatus('ready', 'Worker restarted · next run loads a clean engine');
      } else if (String(error.message).includes('stopped by user')) {
        renderOutput((outputEl.textContent || '').replace('Running Veyra program…\n', '') + '[stopped] Execution stopped by user.\n');
        setEngineStatus('ready', 'Worker restarted · next run loads a clean engine');
      } else {
        renderOutput('[error] ' + error.message + '\n');
        setEngineStatus('error', 'Engine error');
      }
    } finally {
      if (!awaitingInput) setRunning(false);
    }
  }

  async function runCode() {
    if (running) return;
    clearTimeout(lintTimer);
    hideInputRequest();
    const source = editor.getValue();
    syncShareUrl(true);
    setRunning(true);
    timingEl.textContent = '';
    outputEl.textContent = '';
    pendingSource = source;
    pendingInputs = [];
    runStartedAt = performance.now();
    const loading = document.createElement('span');
    loading.className = 'sys';
    loading.textContent = 'Running Veyra program…\n';
    outputEl.appendChild(loading);
    await executeRun(source, pendingInputs, runStartedAt);
  }

  if (inputForm) {
    inputForm.addEventListener('submit', (event) => {
      event.preventDefault();
      if (!awaitingInput) return;
      const value = inputField ? inputField.value : '';
      pendingInputs = pendingInputs.concat([value]);
      hideInputRequest();
      executeRun(pendingSource, pendingInputs, runStartedAt || performance.now());
    });
  }

  runBtn.addEventListener('click', runCode);
  stopBtn.addEventListener('click', () => {
    if (!running) return;
    hideInputRequest();
    engine.stop();
    setRunning(false);
  });
  clearBtn.addEventListener('click', () => {
    outputEl.textContent = '';
    timingEl.textContent = '';
    showToast('Output cleared');
    editor.focus();
  });
  resetBtn.addEventListener('click', () => {
    editor.setValue(currentExample.code);
    renderDiagnostics([]);
    outputEl.textContent = '';
    hideInputRequest();
    showToast('Editor reset');
    scheduleLint(0);
    editor.focus();
  });
  copyBtn.addEventListener('click', async () => {
    await window.veyraCopyText(editor.getValue());
    showToast('Code copied to clipboard');
  });
  shareBtn.addEventListener('click', async () => {
    const url = syncShareUrl(true);
    await window.veyraCopyText(url);
    showToast('Shareable link copied');
  });
  exampleSelect.addEventListener('change', () => selectExample(exampleSelect.value));
  layoutBtn.addEventListener('click', () => {
    const stacked = workspace.classList.toggle('stacked');
    layoutBtn.setAttribute('aria-pressed', stacked ? 'true' : 'false');
    layoutBtn.textContent = stacked ? 'Stacked' : 'Split';
    try { localStorage.setItem('veyra-playground-layout', stacked ? 'stacked' : 'split'); } catch (_) { /* ignore */ }
  });
  splitRange.addEventListener('input', () => {
    workspace.style.setProperty('--split', splitRange.value + '%');
    try { localStorage.setItem('veyra-playground-split', splitRange.value); } catch (_) { /* ignore */ }
  });
  try {
    if (localStorage.getItem('veyra-playground-layout') === 'stacked') {
      workspace.classList.add('stacked');
      layoutBtn.setAttribute('aria-pressed', 'true');
      layoutBtn.textContent = 'Stacked';
    }
    const savedSplit = localStorage.getItem('veyra-playground-split');
    if (savedSplit) { splitRange.value = savedSplit; workspace.style.setProperty('--split', savedSplit + '%'); }
  } catch (_) { /* ignore */ }

  document.addEventListener('keydown', (event) => {
    if ((event.ctrlKey || event.metaKey) && event.key === 'Enter') {
      event.preventDefault();
      if (!runBtn.disabled) runCode();
    }
  });

  setRunning(false);
  setEngineStatus('busy', 'Loading Veyra engine (WebAssembly)…');
  try {
    await engine.start();
    setEngineStatus('ready', 'Veyra engine ready · Veyra 1.2.1 WebAssembly');
    setRunning(false);
    await runLint();
    if (!sharedCode) await runCode();
  } catch (error) {
    setEngineStatus('error', 'Engine failed to load: ' + error.message);
    renderOutput('[error] The Veyra WebAssembly engine could not load.\n' + error.message + '\nReload the page or open the Playground in a modern browser with WebAssembly and module Worker support.\n');
    runBtn.disabled = true;
  }
  const initialCursor = { line: 1, column: 1 };
  cursorEl.textContent = `Ln ${initialCursor.line}, Col ${initialCursor.column}`;
}

if (document.readyState === 'loading') document.addEventListener('DOMContentLoaded', initPlayground);
else initPlayground();
