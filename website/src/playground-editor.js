import { EditorView, keymap, lineNumbers, highlightActiveLine, highlightActiveLineGutter, drawSelection, dropCursor, rectangularSelection, crosshairCursor, highlightSpecialChars, hoverTooltip } from '@codemirror/view';
import { EditorState } from '@codemirror/state';
import { defaultKeymap, history, historyKeymap, indentWithTab } from '@codemirror/commands';
import { searchKeymap, highlightSelectionMatches } from '@codemirror/search';
import { autocompletion, completionKeymap, closeBrackets, closeBracketsKeymap } from '@codemirror/autocomplete';
import { bracketMatching, foldGutter, indentOnInput, syntaxHighlighting, HighlightStyle, StreamLanguage, indentUnit as indentUnitFacet } from '@codemirror/language';
import { lintGutter, lintKeymap, setDiagnostics } from '@codemirror/lint';
import { tags } from '@lezer/highlight';

const KEYWORDS = ['fn', 'class', 'struct', 'enum', 'extends', 'override', 'virtual', 'static', 'const', 'if', 'else', 'while', 'loop', 'for', 'in', 'until', 'params', 'break', 'continue', 'return', 'match', 'switch', 'case', 'default', 'try', 'catch', 'finally', 'throw', 'new', 'import', 'using', 'as', 'namespace', 'public', 'private', 'internal', 'true', 'false', 'null', 'self', 'this', 'super'];
const TYPES = ['int', 'uint', 'long', 'ulong', 'short', 'ushort', 'byte', 'sbyte', 'float', 'double', 'decimal', 'number', 'bool', 'char', 'string', 'void', 'dynamic', 'object', 'set', 'dict'];
const BUILTINS = {
  print: 'print(...values) — writes values to the console, separated by spaces.',
  toString: 'toString(value) — formats any value as text. Requires import std.',
  parseInt: 'parseInt(text) -> int — parses an integer. Requires import std.',
  parseFloat: 'parseFloat(text) -> float — parses a floating-point number. Requires import std.',
  input: 'input(message), input<T>(message) or input(message, T) -> T — reads and validates one line. Requires using std.io. Works in desktop apps and the browser Playground.',
  range: 'range(stop), range(start, end) or range(start, end, step) — allocation-free integer range for for loops. End is exclusive; step may be negative.',
  length: 'length — number of items in a string, array, set or dictionary.',
  len: 'len — not a Veyra builtin; use value.length instead.',
};
const DOCS = {
  fn: 'Declares a function. Example: fn add(a: int, b: int) -> int { return a + b }',
  class: 'Declares a class. Primary constructor fields go in parentheses: class Player(name: string) { health = 100 }',
  struct: 'Declares a value type with named fields: struct Point { x: int  y: int }',
  enum: 'Declares an enum. Access members with Enum.Member.',
  extends: 'Inherits from a base class or .NET type: class Dog(name: string) extends Animal(name)',
  override: 'Marks a method that overrides a base class method.',
  match: 'Expression form of pattern matching: match value { pattern => result, _ => fallback }',
  using: 'Brings a namespace or std module into unqualified scope: using System or using std.math.',
  import: 'Makes a namespace, standard module or local file available: import std.math or import System.',
  try: 'Starts a try/catch/finally block for catching Veyra Error values.',
  print: BUILTINS.print,
  toString: BUILTINS.toString,
  self: 'The current instance inside a class or struct method.',
  super: 'The base class implementation inside an override method.',
  'std.browser': 'Browser JavaScript interop module (browser-wasm only): call, callText, callAsync, callBool, callNumber, callInt.',
  'std.math': 'Math standard module: sqrt, pow, clamp, lerp, sin, cos, floor, ceil, round and constants such as pi.',
  'std.text': 'Text standard module: trim, toUpper, toLower, split, join, startsWith, endsWith and more.',
  'std.collections': 'Collections standard module with helpers for lists, sets and dictionaries.',
  'std.io': 'Console and file helpers. input() works in desktop apps and the browser Playground; file functions are desktop only.',
  'std.json': 'JSON helpers. Not available in the browser Playground.',
  'std.time': 'Time helpers. Desktop targets expose clock timers and timestamps.',
};

const veyraLanguage = StreamLanguage.define({
  name: 'veyra',
  startState: () => ({ blockComment: false, template: false }),
  token(stream, state) {
    if (state.blockComment) {
      if (stream.skipTo('*/')) { stream.match('*/'); state.blockComment = false; }
      else stream.skipToEnd();
      return 'comment';
    }
    if (state.template) {
      while (!stream.eol()) {
        if (stream.next() === '`') { state.template = false; break; }
      }
      return 'string';
    }
    if (stream.eatSpace()) return null;
    if (stream.match('//') || stream.match('#')) { stream.skipToEnd(); return 'comment'; }
    if (stream.match('/*')) {
      state.blockComment = true;
      if (stream.skipTo('*/')) { stream.match('*/'); state.blockComment = false; }
      else stream.skipToEnd();
      return 'comment';
    }
    if (stream.match('"')) {
      while (!stream.eol()) {
        const ch = stream.next();
        if (ch === '\\') { stream.next(); continue; }
        if (ch === '"') break;
      }
      return 'string';
    }
    if (stream.match('`')) {
      while (!stream.eol()) {
        const ch = stream.next();
        if (ch === '`') break;
      }
      if (stream.current().length < 2 || !stream.current().endsWith('`')) state.template = true;
      return 'string';
    }
    if (stream.match("'")) {
      while (!stream.eol()) {
        const ch = stream.next();
        if (ch === '\\') { stream.next(); continue; }
        if (ch === "'") break;
      }
      return 'string';
    }
    if (stream.match(/^[0-9][0-9_]*(\.[0-9_]+)?([eE][+-]?[0-9]+)?/)) return 'number';
    if (stream.match(/^[A-Za-z_][A-Za-z0-9_]*/)) {
      const word = stream.current();
      if (word === 'true' || word === 'false' || word === 'null') return 'bool';
      if (KEYWORDS.includes(word)) return 'keyword';
      if (TYPES.includes(word)) return 'typeName';
      if (Object.prototype.hasOwnProperty.call(BUILTINS, word)) return 'variableName.special';
      return 'variableName';
    }
    if (stream.match(/^(->|=>|==|!=|<=|>=|&&|\|\||\*\*=|\*\*|\+=|-=|\*=|\/=|%=|\+\+|--|\.\.=|\.\.\.|\.\.)/)) return 'operator';
    if (stream.match(/^[+\-*\/%=<>!&|^~?:@]/)) return 'operator';
    if (stream.match(/^[{}()\[\];,.]/)) return 'punctuation';
    stream.next();
    return null;
  },
});

const veyraHighlight = HighlightStyle.define([
  { tag: tags.keyword, color: 'var(--syn-keyword)' },
  { tag: tags.string, color: 'var(--syn-string)' },
  { tag: tags.number, color: 'var(--syn-number)' },
  { tag: tags.comment, color: 'var(--syn-comment)', fontStyle: 'italic' },
  { tag: tags.typeName, color: 'var(--syn-type)' },
  { tag: tags.variableName, color: 'var(--syn-name)' },
  { tag: tags.operator, color: 'var(--syn-op)' },
  { tag: tags.punctuation, color: 'var(--syn-punc)' },
  { tag: tags.bool, color: 'var(--syn-bool)' },
  { tag: tags.standard(tags.variableName), color: 'var(--syn-builtin)' },
  { tag: tags.special(tags.variableName), color: 'var(--syn-builtin)' },
]);

const baseTheme = EditorView.theme({
  '&': { backgroundColor: 'var(--ed-bg)', color: 'var(--ed-fg)', height: '100%', fontSize: '13.5px' },
  '.cm-scroller': { fontFamily: 'var(--mono)', lineHeight: '1.65', overflow: 'auto' },
  '.cm-content': { caretColor: 'var(--ed-accent)', padding: '14px 0' },
  '.cm-gutters': { backgroundColor: 'var(--ed-gutter)', color: 'var(--ed-muted)', border: 'none', borderRight: '1px solid var(--ed-line)' },
  '.cm-activeLine': { backgroundColor: 'var(--ed-active)' },
  '.cm-activeLineGutter': { backgroundColor: 'var(--ed-active)', color: 'var(--ed-fg)' },
  '.cm-lineNumbers .cm-gutterElement': { padding: '0 12px 0 14px', minWidth: '38px' },
  '&.cm-focused': { outline: 'none' },
  '.cm-selectionBackground, &.cm-focused > .cm-scroller > .cm-selectionLayer .cm-selectionBackground, ::selection': { backgroundColor: 'var(--ed-select) !important' },
  '.cm-cursor, .cm-dropCursor': { borderLeftColor: 'var(--ed-accent)' },
  '.cm-matchingBracket': { backgroundColor: 'var(--ed-match)', outline: '1px solid var(--ed-accent)' },
  '.cm-tooltip': { backgroundColor: 'var(--panel-strong)', color: 'var(--text)', border: '1px solid var(--line-strong)', borderRadius: '8px', boxShadow: '0 12px 30px rgba(0,0,0,.35)', overflow: 'hidden' },
  '.cm-tooltip-autocomplete ul li[aria-selected]': { backgroundColor: 'var(--accent-soft)', color: 'var(--text)' },
  '.cm-tooltip-autocomplete ul li': { padding: '4px 10px', fontFamily: 'var(--mono)', fontSize: '12px' },
  '.cm-completionDetail': { color: 'var(--muted)', marginLeft: '8px', fontStyle: 'normal' },
  '.cm-diagnostic': { fontFamily: 'var(--sans)', padding: '7px 10px' },
  '.cm-diagnostic-error': { borderLeft: '3px solid var(--danger)' },
  '.cm-lintRange-error': { backgroundImage: 'none', textDecoration: 'underline wavy var(--danger)', textUnderlineOffset: '3px' },
  '.cm-lintRange-warning': { backgroundImage: 'none', textDecoration: 'underline wavy var(--warning)', textUnderlineOffset: '3px' },
  '.cm-panels': { backgroundColor: 'var(--panel)', color: 'var(--text)' },
  '.cm-searchMatch': { backgroundColor: 'var(--accent-soft)' },
  '.cm-foldGutter .cm-gutterElement': { color: 'var(--muted)' },
});

const veyraHover = hoverTooltip((view, pos) => {
  const line = view.state.doc.lineAt(pos);
  const offset = pos - line.from;
  const text = line.text;
  let start = offset;
  let end = offset;
  while (start > 0 && /[A-Za-z0-9_.]/.test(text[start - 1])) start--;
  while (end < text.length && /[A-Za-z0-9_.]/.test(text[end])) end++;
  const word = text.slice(start, end).replace(/^\.+|\.+$/g, '');
  if (!word) return null;
  const api = view.__veyra;
  const signature = api?.functions?.find(fn => fn.name === word);
  const doc = (signature ? signature.signature + ' — ' + (signature.doc || 'User-defined function in this program.') : null) || DOCS[word] || BUILTINS[word];
  if (!doc) return null;
  return {
    pos: line.from + start,
    end: line.from + end,
    above: true,
    create() {
      const dom = document.createElement('div');
      dom.className = 'cm-veyra-hover';
      const title = document.createElement('strong');
      title.textContent = word;
      const body = document.createElement('p');
      body.textContent = doc;
      dom.append(title, body);
      return { dom };
    },
  };
});

function completionItems(api) {
  const options = [];
  for (const keyword of KEYWORDS) options.push({ label: keyword, type: 'keyword', detail: 'keyword' });
  for (const type of TYPES) options.push({ label: type, type: 'type', detail: 'type' });
  for (const [label, detail] of Object.entries(BUILTINS)) options.push({ label, type: 'function', detail: detail.split('—')[0].trim(), info: detail });
  for (const [label, info] of Object.entries(DOCS)) if (label.startsWith('std.')) options.push({ label, type: 'module', info });
  for (const fn of api?.functions ?? []) options.push({ label: fn.name, type: 'function', detail: fn.signature, info: fn.signature });
  return options;
}

function veyraCompletions(context) {
  const api = context.view.__veyra ?? {};
  const word = context.matchBefore(/[A-Za-z_][A-Za-z0-9_]*$/);
  if (!word || (word.from === word.to && !context.explicit)) return null;
  const prefix = word.text;
  const options = completionItems(api).filter(item => item.label.toLowerCase().startsWith(prefix.toLowerCase()));
  if (options.length === 0) return null;
  return { from: word.from, options, validFor: /^[A-Za-z0-9_]*$/ };
}

export function createVeyraEditor({ parent, initialDoc = '', onDocChange = () => {}, onCursor = () => {} }) {
  const api = { functions: [] };
  const view = new EditorView({
    parent,
    state: EditorState.create({
      doc: initialDoc,
      extensions: [
        lineNumbers(),
        highlightActiveLineGutter(),
        highlightSpecialChars(),
        history(),
        foldGutter(),
        drawSelection(),
        dropCursor(),
        EditorState.allowMultipleSelections.of(true),
        indentUnitFacet.of('    '),
        indentOnInput(),
        highlightActiveLine(),
        highlightSelectionMatches(),
        bracketMatching(),
        closeBrackets(),
        autocompletion({ override: [veyraCompletions], activateOnTyping: true, maxRenderedOptions: 14 }),
        lintGutter(),
        veyraLanguage,
        syntaxHighlighting(veyraHighlight),
        baseTheme,
        veyraHover,
        EditorState.tabSize.of(4),
        keymap.of([...closeBracketsKeymap, ...defaultKeymap, ...searchKeymap, ...historyKeymap, ...completionKeymap, ...lintKeymap, indentWithTab]),
        EditorView.updateListener.of(update => {
          if (update.docChanged) onDocChange(update.state.doc.toString());
          if (update.selectionSet || update.docChanged) {
            const head = update.state.selection.main.head;
            const line = update.state.doc.lineAt(head);
            onCursor({ line: line.number, column: head - line.from + 1 });
          }
        }),
      ],
    }),
  });
  view.__veyra = api;

  return {
    view,
    getValue: () => view.state.doc.toString(),
    setValue(code) {
      view.dispatch({ changes: { from: 0, to: view.state.doc.length, insert: code } });
    },
    setFunctions(functions) {
      api.functions = functions ?? [];
      view.__veyra = api;
    },
    setDiagnostics(diagnostics) {
      const doc = view.state.doc;
      const lines = doc.toString().split('\n');
      const starts = [];
      let offset = 0;
      for (const line of lines) { starts.push(offset); offset += line.length + 1; }
      const list = [];
      for (const d of diagnostics ?? []) {
        const lineIndex = Math.min(Math.max((d.line ?? 1) - 1, 0), lines.length - 1);
        const lineStart = starts[lineIndex] ?? 0;
        const from = Math.min(doc.length, lineStart + Math.max(0, Math.min((d.column ?? 1) - 1, lines[lineIndex]?.length ?? 0)));
        let to = Math.min(doc.length, from + Math.max(1, d.length ?? 1));
        if (to <= from) to = Math.min(doc.length, from + 1);
        list.push({ from, to, severity: d.severity === 'warning' ? 'warning' : 'error', message: `${d.code ? d.code + ': ' : ''}${d.message}` });
      }
      view.dispatch(setDiagnostics(view.state, list));
    },
    focus: () => view.focus(),
    gotoLine(lineNumber) {
      const line = view.state.doc.line(Math.min(Math.max(1, lineNumber), view.state.doc.lines));
      view.dispatch({ selection: { anchor: line.from }, effects: EditorView.scrollIntoView(line.from, { y: 'center' }) });
      view.focus();
    },
    destroy: () => view.destroy(),
  };
}

export const veyraEditorTheme = { KEYWORDS, TYPES, BUILTINS, DOCS };
