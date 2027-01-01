const KEYWORDS = new Set(['fn', 'class', 'struct', 'enum', 'extends', 'override', 'virtual', 'static', 'const', 'if', 'else', 'while', 'loop', 'for', 'in', 'break', 'continue', 'return', 'match', 'switch', 'case', 'default', 'try', 'catch', 'finally', 'throw', 'new', 'import', 'using', 'as', 'namespace', 'public', 'private', 'internal', 'self', 'this', 'super']);
const TYPES = new Set(['int', 'uint', 'long', 'ulong', 'short', 'ushort', 'byte', 'sbyte', 'float', 'double', 'decimal', 'bool', 'char', 'string', 'void', 'dynamic', 'object', 'set', 'dict']);
const BUILTINS = new Set(['print', 'toString', 'parseInt', 'parseFloat']);

export function escapeHtml(value) {
  return String(value).replace(/&/g, '&amp;').replace(/</g, '&lt;').replace(/>/g, '&gt;').replace(/"/g, '&quot;');
}

export function highlightVeyra(code) {
  let html = '';
  let i = 0;
  let previousWord = '';
  const n = code.length;
  const emit = (cls, text) => { html += cls ? `<span class="${cls}">${escapeHtml(text)}</span>` : escapeHtml(text); };
  while (i < n) {
    const ch = code[i];
    const rest = code.slice(i);
    if (ch === '/' && code[i + 1] === '/' || ch === '#') {
      const end = code.indexOf('\n', i);
      const slice = end === -1 ? code.slice(i) : code.slice(i, end);
      emit('tok-com', slice); i += slice.length; continue;
    }
    if (ch === '/' && code[i + 1] === '*') {
      const end = code.indexOf('*/', i + 2);
      const slice = end === -1 ? code.slice(i) : code.slice(i, end + 2);
      emit('tok-com', slice); i += slice.length; continue;
    }
    if (ch === '"' || ch === "'" || ch === '`') {
      let j = i + 1;
      while (j < n && code[j] !== ch) {
        if (code[j] === '\\') j++;
        j++;
      }
      if (j < n) j++;
      emit('tok-str', code.slice(i, j)); i = j; previousWord = ''; continue;
    }
    if (/[0-9]/.test(ch)) {
      let j = i + 1;
      while (j < n && /[0-9A-Za-z_.]/.test(code[j])) j++;
      emit('tok-num', code.slice(i, j)); i = j; previousWord = ''; continue;
    }
    if (/[A-Za-z_]/.test(ch)) {
      let j = i + 1;
      while (j < n && /[A-Za-z0-9_]/.test(code[j])) j++;
      const word = code.slice(i, j);
      let cls = '';
      if (word === 'true' || word === 'false' || word === 'null') cls = 'tok-bool';
      else if (KEYWORDS.has(word)) cls = 'tok-kw';
      else if (TYPES.has(word)) cls = 'tok-type';
      else if (previousWord === 'fn' || previousWord === 'class' || previousWord === 'struct' || previousWord === 'enum') cls = previousWord === 'fn' ? 'tok-fn' : 'tok-type';
      else if (BUILTINS.has(word)) cls = 'tok-bi';
      else if (/^[A-Z]/.test(word)) cls = 'tok-type';
      else if (code.slice(j).match(/^\s*\(/)) cls = 'tok-fn';
      emit(cls, word); previousWord = word; i = j; continue;
    }
    if (ch === '@') {
      let j = i + 1;
      while (j < n && /[A-Za-z0-9_]/.test(code[j])) j++;
      emit('tok-attr', code.slice(i, j)); i = j; previousWord = ''; continue;
    }
    if (/[-+*/%=<>!&|^~?:]/.test(ch)) {
      let j = i + 1;
      while (j < n && /[-+*/%=<>!&|^~?:]/.test(code[j])) j++;
      emit('tok-op', code.slice(i, j)); i = j; previousWord = ''; continue;
    }
    if (/[{}()\[\];,.]/.test(ch)) {
      emit('tok-punc', ch); i++; previousWord = ''; continue;
    }
    emit('', ch); i++;
  }
  return html;
}

export function codeBlock(code, { title = 'main.vey', lang = 'veyra', terminal = null } = {}) {
  const highlighted = lang === 'veyra' ? highlightVeyra(code) : escapeHtml(code);
  const html = `<div class="code-window">
  <div class="code-head"><span class="code-title"><span class="code-dots" aria-hidden="true"><i></i><i></i><i></i></span>${escapeHtml(title)}</span><button type="button" class="copy-btn" data-copy="self" aria-label="Copy code example">Copy</button></div>
  <pre class="code" tabindex="0"><code>${highlighted}</code></pre>${terminal ? `\n  <div class="terminal" aria-label="Program output">${escapeHtml(terminal)}</div>` : ''}
</div>`;
  return html;
}
