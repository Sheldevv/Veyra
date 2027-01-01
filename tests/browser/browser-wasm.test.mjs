// Real browser test for a Veyra browser-wasm publish.
// Usage:
//   veyra publish --project examples/browser-greeter --runtime browser-wasm
//   veyra serve --project examples/browser-greeter --port 8091
//   BROWSER_APP_URL=http://127.0.0.1:8091/ npm run test:browser-app
import { chromium } from 'playwright';

const base = process.env.BROWSER_APP_URL || 'http://127.0.0.1:8091/';
const browser = await chromium.launch({ args: ['--disable-gpu'] });
const page = await browser.newPage();
const pageErrors = [];
page.on('pageerror', error => pageErrors.push(error.message));

await page.goto(base, { waitUntil: 'domcontentloaded' });
await page.waitForFunction(() => document.body.innerText.includes('asset:'), null, { timeout: 90000 });
const bodyText = await page.locator('body').innerText();
const checks = [
  ['WebAssembly app boots and runs main()', bodyText.includes('Hello from Veyra browser WebAssembly!')],
  ['Embedded asset is readable through Assets.readText', bodyText.includes('asset: This text asset is embedded')],
  ['Synchronous JavaScript interop returns a JSON string result', bodyText.includes('Hello, Veyra!')],
  ['Generated _framework runtime is served', (await page.request.get(base + '_framework/dotnet.js')).status() === 200],
  ['Host CSS is served', (await page.request.get(base + 'app.css')).status() === 200],
  ['Published asset keeps its relative path', (await page.request.get(base + 'assets/note.txt')).status() === 200],
];
let jsCallResult = null;
for (let attempt = 0; attempt < 30 && jsCallResult === null; attempt++) {
  jsCallResult = await page.evaluate(async () => {
    try { return await window.VeyraApp.call('add', 10, 32); }
    catch (error) { return { pendingError: String(error) }; }
  }).catch(error => ({ pendingError: String(error) }));
  if (jsCallResult && typeof jsCallResult.pendingError === 'string') { jsCallResult = null; await page.waitForTimeout(200); }
}
checks.push(['JavaScript can call an exported Veyra function (add(10, 32) === 42)', jsCallResult === 42]);
checks.push(['No uncaught page errors', pageErrors.length === 0]);

let failed = 0;
for (const [name, ok] of checks) {
  console.log(`${ok ? 'PASS' : 'FAIL'} ${name}`);
  if (!ok) failed++;
}
if (jsCallResult !== 42) console.log('window.VeyraApp.call result:', jsCallResult);
if (pageErrors.length) console.log('Page errors:', pageErrors);
await browser.close();
if (failed > 0) process.exit(1);
