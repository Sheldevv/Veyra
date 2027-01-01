// Real Chromium tests for the official Veyra website and WebAssembly Playground.
// Usage:
//   bash scripts/build-website.sh
//   python3 -m http.server 8093 --bind 127.0.0.1 --directory website/dist
//   WEBSITE_URL=http://127.0.0.1:8093 npm run test:website
import { chromium } from 'playwright';

const base = process.env.WEBSITE_URL || 'http://127.0.0.1:8093';
const results = [];
const check = (name, ok, detail = '') => { results.push({ name, ok: !!ok, detail }); console.log(`${ok ? 'PASS' : 'FAIL'} ${name}${!ok && detail ? ' — ' + detail : ''}`); };

const browser = await chromium.launch({ args: ['--disable-gpu'] });
const page = await browser.newPage({ viewport: { width: 1440, height: 950 } });
const pageErrors = [];
page.on('pageerror', error => pageErrors.push(error.message));
page.on('console', message => { if (message.type() === 'error' && !/favicon/.test(message.text())) pageErrors.push('console: ' + message.text()); });

// --- Static pages, links and responsive layout
const pages = ['/', '/learn.html', '/docs.html', '/docs/language.html', '/docs/types.html', '/docs/functions.html', '/docs/standard-library.html', '/docs/browser-wasm.html', '/docs/javascript-interop.html', '/docs/playground.html', '/downloads.html', '/showcase.html', '/packages.html', '/blog.html', '/blog/v1-2-0.html', '/blog/v1-2-1.html', '/playground.html'];
for (const path of pages) {
  const response = await page.goto(base + path, { waitUntil: 'domcontentloaded' });
  const h1 = await page.locator('h1').first().textContent();
  const overflow = await page.evaluate(() => document.documentElement.scrollWidth > document.documentElement.clientWidth + 1);
  check(`Page ${path} loads with an h1 and no desktop overflow`, response.status() === 200 && h1.trim().length > 0 && !overflow, `status=${response.status()} h1=${h1}`);
}
const internal = new Set();
for (const path of ['/', '/learn.html', '/docs.html', '/downloads.html', '/showcase.html', '/packages.html', '/blog.html']) {
  await page.goto(base + path, { waitUntil: 'domcontentloaded' });
  for (const href of await page.$$eval('a[href]', as => as.map(a => a.getAttribute('href')))) {
    if (href.startsWith('/')) internal.add(href.split('#')[0]);
  }
}
const broken = [];
for (const href of internal) {
  const response = await page.request.get(base + href);
  if (response.status() !== 200) broken.push(`${href} (${response.status()})`);
}
check(`All ${internal.size} internal links resolve`, broken.length === 0, broken.join(', '));
check('Learn page has 13 steps', (await page.request.get(base + '/learn.html').then(r => r.text())).includes('Learn Veyra in 13 steps'));
for (const path of ['/', '/playground.html', '/docs/browser-wasm.html', '/downloads.html']) {
  await page.setViewportSize({ width: 390, height: 844 });
  await page.goto(base + path, { waitUntil: 'domcontentloaded' });
  const overflow = await page.evaluate(() => document.documentElement.scrollWidth > document.documentElement.clientWidth + 1);
  check(`Mobile 390px layout has no horizontal overflow on ${path}`, !overflow);
}
await page.setViewportSize({ width: 390, height: 844 });
await page.goto(base + '/', { waitUntil: 'domcontentloaded' });
await page.click('.menu-btn');
check('Mobile menu opens navigation', await page.locator('#site-nav.open').isVisible());
await page.setViewportSize({ width: 1440, height: 950 });

// --- Theme and docs search
await page.goto(base + '/', { waitUntil: 'domcontentloaded' });
await page.click('[data-theme-toggle]');
check('Theme toggle switches to light and persists', await page.evaluate(() => document.documentElement.dataset.theme === 'light' && localStorage.getItem('veyra-theme') === 'light'));
await page.click('[data-theme-toggle]');
check('Theme toggle returns to dark', await page.evaluate(() => document.documentElement.dataset.theme === 'dark'));
await page.goto(base + '/docs.html', { waitUntil: 'domcontentloaded' });
const totalCards = await page.locator('.docs-card').count();
await page.fill('#docs-search', 'wasm');
const visibleCards = await page.locator('.docs-card:visible').count();
check('Docs topic filter narrows the index', totalCards >= 20 && visibleCards > 0 && visibleCards < totalCards, `total=${totalCards} visible=${visibleCards}`);

// --- Downloads / showcase honesty
const downloads = await page.request.get(base + '/downloads.html').then(r => r.text());
check('Downloads link to real v1.2.1 GitHub assets', downloads.includes('/releases/download/v1.2.1/veyra-1.2.1-linux-x64.tar.gz') && downloads.includes('veyra-language-1.2.1.vsix'));
check('Downloads label the Zed extension as not yet in the registry', downloads.includes('Source available, registry release not yet published'));
const showcase = await page.request.get(base + '/showcase.html').then(r => r.text());
check('Showcase links only to repository sources', showcase.includes('examples/hello/src/main.vey') && showcase.includes('examples/browser-greeter/src/main.vey') && showcase.includes('examples/bbp-pi/src/main.vey') && showcase.includes('examples/variadics/src/main.vey') && showcase.includes('examples/interactive-input/src/main.vey'));

// --- Playground
await page.goto(base + '/playground.html', { waitUntil: 'domcontentloaded' });
const started = Date.now();
await page.waitForFunction(() => document.getElementById('pg-engine-text')?.textContent?.includes('ready'), null, { timeout: 90000 });
await page.waitForFunction(() => document.getElementById('pg-output')?.textContent?.includes('Program finished'), null, { timeout: 30000 });
check('Playground loads the real WebAssembly engine and runs Hello World', (await page.locator('#pg-output').textContent()).includes('Hello, Veyra!'), `ready in ${Date.now() - started} ms`);

async function setCode(code) {
  await page.click('.cm-content');
  await page.keyboard.press('Control+A');
  await page.keyboard.insertText(code);
}
async function runAndWait(previousOutput = '') {
  await page.click('#pg-run');
  await page.waitForFunction((previous) => {
    if (document.getElementById('pg-run').disabled) return false;
    const text = document.getElementById('pg-output')?.textContent || '';
    return text.length > 0 && text !== previous;
  }, previousOutput, { timeout: 15000 });
  return page.locator('#pg-output').textContent();
}

// Real interactive browser input: pause, prompt, repeated requests, resume and completion.
const inputProgram = 'using std\nusing std.io\n\nfn main() {\n    name = input("Name: ")\n    age = input<uint>("Age: ")\n    print(`Hello, ${name}!`)\n    print(`You are ${age} years old.`)\n}\n';
await setCode(inputProgram);
await page.waitForTimeout(600);
await page.click('#pg-run');
await page.waitForFunction(() => {
  const form = document.getElementById('pg-input-form');
  const prompt = document.getElementById('pg-input-prompt');
  return form && !form.hidden && prompt && prompt.textContent.includes('Name: ');
}, null, { timeout: 15000 });
const firstPromptOutput = await page.locator('#pg-output').textContent();
check('Playground input pauses execution and shows the first prompt', firstPromptOutput.includes('Name: ') && !firstPromptOutput.includes('Hello, Ada!'), firstPromptOutput);
await page.fill('#pg-input-field', 'Ada');
await page.click('#pg-input-submit');
await page.waitForFunction(() => {
  const form = document.getElementById('pg-input-form');
  const prompt = document.getElementById('pg-input-prompt');
  return form && !form.hidden && prompt && prompt.textContent.includes('Age: ');
}, null, { timeout: 15000 });
const secondPromptOutput = await page.locator('#pg-output').textContent();
check('Repeated input request pauses again with the second prompt', secondPromptOutput.includes('Name: Ada') && secondPromptOutput.includes('Age: ') && !secondPromptOutput.includes('Hello, Ada!'), secondPromptOutput);
await page.fill('#pg-input-field', '37');
await page.click('#pg-input-submit');
await page.waitForFunction(() => (document.getElementById('pg-output')?.textContent || '').includes('Program finished'), null, { timeout: 15000 });
const finalInputOutput = await page.locator('#pg-output').textContent();
check('Playground resumes from input and finishes with a complete transcript', finalInputOutput.includes('Name: Ada') && finalInputOutput.includes('Age: 37') && finalInputOutput.includes('Hello, Ada!') && finalInputOutput.includes('You are 37 years old.') && finalInputOutput.includes('Program finished'), finalInputOutput);
check('Input form hides after execution completes', await page.evaluate(() => document.getElementById('pg-input-form')?.hidden === true));

// Invalid browser input reports an error instead of a silent default.
await setCode('using std.io\nfn main() {\n    age: uint = input("Age: ")\n    print(age)\n}\n');
await page.waitForTimeout(600);
await page.click('#pg-run');
await page.waitForFunction(() => {
  const form = document.getElementById('pg-input-form');
  return form && !form.hidden;
}, null, { timeout: 15000 });
await page.fill('#pg-input-field', 'abc');
await page.click('#pg-input-submit');
await page.waitForFunction(() => (document.getElementById('pg-output')?.textContent || '').includes('[error]'), null, { timeout: 15000 });
const invalidInputOutput = await page.locator('#pg-output').textContent();
check('Playground reports invalid typed input as an error', invalidInputOutput.includes('Invalid uint value') && !invalidInputOutput.includes('Program finished'), invalidInputOutput);

const examples = [
  ['hello', ['Hello, Veyra!']],
  ['functions', ['Hello, Veyra!', '2 + 3 = 5']],
  ['collections', ['evens: [2, 4, 6]', 'sum: 120', 'unique tags: 2']],
  ['classes', ['Rex says woof', 'point: 3, 4', 'match: two']],
  ['dotnet', ['Hello from .NET interop', 'max(10, 42) = 42', 'Veyra runs on .NET']],
  ['browser', ['freezing', 'hot', 'sqrt(2) = 1.414']],
];
for (const [id, expected] of examples) {
  await page.selectOption('#pg-example', id);
  await page.waitForTimeout(800);
  const output = await runAndWait();
  const missing = expected.filter(line => !output.includes(line));
  const diagnostics = await page.locator('#pg-diag-list .pg-diag').allTextContents();
  check(`Playground example "${id}" runs with real output and no diagnostics`, missing.length === 0 && diagnostics.length === 0, `missing=${missing.join('|')} diags=${diagnostics.join('|')} output=${output.slice(0, 200)}`);
}

// Compiler diagnostics with real VEY code and click-to-jump
await setCode('import std\n\nfn main() {\n    x = missingName\n    print(x)\n}\n');
await page.waitForTimeout(1600);
const diags = await page.locator('#pg-diag-list .pg-diag').allTextContents();
check('Compiler errors appear as real VEY diagnostics', diags.some(d => d.includes('VEY3075') && d.includes('missingName')), diags.join('|'));
const badRun = await runAndWait();
check('Running code with compiler errors does not execute', badRun.includes('[error] Compilation failed') && !badRun.includes('[done]'), badRun);

// Runtime error and try/catch
await setCode('import std\n\nfn main() {\n    items = [1, 2]\n    print(toString(items[5]))\n}\n');
await page.waitForTimeout(800);
const runtimeError = await runAndWait();
check('Runtime errors are reported as catchable execution failures', runtimeError.includes('Index 5 is out of range'), runtimeError);

await setCode('import std\n\nenum Color { Red, Green }\n\nfn main() {\n    try {\n        throw new Error("boom")\n    } catch (Error err) {\n        print("caught: " + err.message)\n    }\n    print(toString(Color.Green))\n}\n');
await page.waitForTimeout(800);
const caught = await runAndWait();
check('try/catch receives the error message and enums format correctly', caught.includes('caught: boom') && caught.includes('Green'), caught);

// Output limit on an infinite print loop
await setCode('import std\n\nfn main() {\n    while true {\n        print("spin")\n    }\n}\n');
await page.waitForTimeout(500);
const limited = await runAndWait();
check('Infinite output is capped with an output limit error', limited.includes('output limit exceeded') && limited.length < 250000, `length=${limited.length} tail=${limited.slice(-120)}`);

// Stop terminates the worker; next run uses a clean worker
await setCode('import std\n\nfn main() {\n    i = 0\n    while true {\n        i = i + 1\n    }\n}\n');
await page.waitForTimeout(400);
await page.click('#pg-run');
await page.waitForTimeout(120);
const stopWasEnabled = !(await page.locator('#pg-stop').isDisabled());
if (stopWasEnabled) await page.click('#pg-stop');
await page.waitForFunction(() => !document.getElementById('pg-run').disabled, null, { timeout: 10000 });
const stoppedOutput = await page.locator('#pg-output').textContent();
check('Stop terminates a running program and re-enables Run', stopWasEnabled && stoppedOutput.includes('[stopped] Execution stopped by user.'), `enabled=${stopWasEnabled} output=${stoppedOutput}`);

// Editor features: completion, hover, cursor status
await setCode('import std\n\nfn main() {\n    print("hi")\n}\n');
await page.waitForTimeout(900);
const afterStop = await runAndWait(stoppedOutput);
check('A fresh worker runs correctly after Stop', afterStop.includes('hi') && afterStop.includes('[done]'), afterStop);
await setCode('import std\n\nfn main() {\n    pri');
await page.waitForTimeout(500);
await page.keyboard.press('Control+Space');
await page.waitForTimeout(500);
const completionVisible = await page.locator('.cm-tooltip-autocomplete li').first().textContent().catch(() => '');
check('Completion suggests built-ins from the editor', completionVisible.toLowerCase().includes('print'), completionVisible);
await page.keyboard.press('Escape');
await setCode('import std\n\nfn main() {\n    print("hover")\n}\n');
await page.waitForTimeout(1200);
const printBox = await page.locator('.cm-content .tok-builtin, .cm-content span').filter({ hasText: /^print$/ }).first().boundingBox().catch(() => null);
if (printBox) await page.mouse.move(printBox.x + printBox.width / 2, printBox.y + printBox.height / 2);
await page.waitForTimeout(700);
const hoverText = await page.locator('.cm-veyra-hover').textContent().catch(() => '');
check('Hover shows built-in documentation', hoverText.includes('print'), hoverText);

// Reset, clear, copy, layout and theme
await page.selectOption('#pg-example', 'hello');
await page.waitForTimeout(700);
await setCode('import std\n\nfn main() {\n    print("changed")\n}\n');
await page.click('#pg-reset');
await page.waitForTimeout(500);
const resetValue = await page.evaluate(() => document.querySelector('.cm-content').innerText);
check('Reset restores the selected example', resetValue.includes('Hello, Veyra!') && !resetValue.includes('changed'));
await page.click('#pg-run');
await page.waitForFunction(() => (document.getElementById('pg-output')?.textContent || '').includes('Program finished'), null, { timeout: 15000 });
await page.click('#pg-clear');
check('Clear output empties the console', (await page.locator('#pg-output').textContent()).length === 0);
await page.click('#pg-layout');
check('Layout control switches to stacked panes', await page.evaluate(() => document.getElementById('pg-workspace').classList.contains('stacked') && document.getElementById('pg-layout').getAttribute('aria-pressed') === 'true'));
await page.click('#pg-layout');
check('Layout control returns to split panes', await page.evaluate(() => !document.getElementById('pg-workspace').classList.contains('stacked')));

// Share URL round-trip
await setCode('import std\n\nfn main() {\n    print("shared output")\n}\n');
await page.waitForTimeout(900);
const shareUrl = page.url();
check('Edits update the shareable URL', shareUrl.includes('code='));
const sharedPage = await browser.newPage({ viewport: { width: 1280, height: 800 } });
await sharedPage.goto(shareUrl, { waitUntil: 'domcontentloaded' });
await sharedPage.waitForFunction(() => document.getElementById('pg-engine-text')?.textContent?.includes('ready'), null, { timeout: 90000 });
await sharedPage.click('#pg-run');
await sharedPage.waitForFunction(() => (document.getElementById('pg-output')?.textContent || '').includes('shared output'), null, { timeout: 30000 });
check('Share URL restores code and runs it in a new tab', (await sharedPage.locator('.cm-content').innerText()).includes('shared output') && (await sharedPage.locator('#pg-output').textContent()).includes('shared output'));
await sharedPage.close();

// Theme on playground
await page.click('[data-theme-toggle]');
check('Playground follows the shared light/dark theme', await page.evaluate(() => document.documentElement.dataset.theme === 'light'));
await page.click('[data-theme-toggle]');

check('No uncaught JavaScript errors on the website', pageErrors.length === 0, pageErrors.slice(0, 3).join(' | '));

await browser.close();
const failed = results.filter(result => !result.ok);
console.log(`\n${results.length - failed.length}/${results.length} browser checks passed.`);
if (failed.length) process.exit(1);
