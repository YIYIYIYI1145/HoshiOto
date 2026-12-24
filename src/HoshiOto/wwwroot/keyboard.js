/* 星音·逸 — custom on-screen keyboard
   White reference-inspired layout, 4 themes, floating drag handle, clipboard history,
   long-press candidates (row1: number/uppercase, row2+3: symbol/uppercase),
   long-press backspace repeat, long-press space voice typing, animated 中/英 key.
*/
(() => {
  'use strict';

  const kb = document.getElementById('kb');
  const keysEl = document.getElementById('kbKeys');
  const altPickerEl = document.getElementById('altPicker');
  const clipPanel = document.getElementById('clipPanel');
  const clipListEl = document.getElementById('clipList');
  const toastEl = document.getElementById('kbToast');
  const kbBar = document.getElementById('kbBar');

  let layout = 'letters';
  let shift = false;
  let chineseMode = true;

  // Row 1 superscripts are digits; rows 2 & 3 superscripts are symbols (as in the reference).
  const R1 = [['q', '1'], ['w', '2'], ['e', '3'], ['r', '4'], ['t', '5'], ['y', '6'], ['u', '7'], ['i', '8'], ['o', '9'], ['p', '0']];
  // Each entry: [letter, English symbol, Chinese punctuation]. Row 1 only has its digit.
  const R2 = [['a', '~', '，'], ['s', '!', '。'], ['d', '@', '？'], ['f', '#', '！'], ['g', '%', '：'], ['h', '\u201c', '；'], ['j', '\u201d', '\u201c'], ['k', '*', '\u201d'], ['l', '?', '、']];
  const R3 = [['z', '(', '（'], ['x', ')', '）'], ['c', '-', '《'], ['v', '_', '》'], ['b', ':', '【'], ['n', ';', '】'], ['m', '/', '…']];
  const LETTERS = [R1, R2, ['shift', ...R3, 'backspace']];
  const NUMBERS = [
    ['1', '2', '3', '4', '5', '6', '7', '8', '9', '0'],
    ['-', '_', '=', '+', '[', ']', '{', '}', '\\', '|'],
    ['.', ',', '?', '!', ':', ';', '@', '#', '%', '&'],
  ];
  const SYMBOLS = [
    ['~', '`', '!', '@', '#', '$', '%', '^', '*', '('],
    [')', '_', '-', '+', '=', '{', '}', '[', ']', '|'],
    ['\\', ':', ';', '"', "'", '<', '>', ',', '.', '/'],
  ];
  const SYMBOLS_CN = [
    ['，', '。', '？', '！', '：', '；', '、', '“', '”', '‘'],
    ['’', '（', '）', '《', '》', '【', '】', '〈', '〉', '…'],
    ['—', '·', '～', '￥', '「', '」', '『', '』', '％', '＆'],
  ];

  // Long-press candidate: alt + uppercase only. Symbols follow the active 中/英 mode.
  function candidateFor(ch) {
    const d1 = R1.find((x) => x[0] === ch);
    if (d1) return { alt: d1[1], label: '数字' };
    const d2 = R2.concat(R3).find((x) => x[0] === ch);
    if (!d2) return null;
    return { alt: chineseMode ? d2[2] : d2[1], label: '符号' };
  }

  const ICON_SHIFT = '<svg viewBox="0 0 24 24"><path d="M12 4 4.5 12H9v6h6v-6h4.5L12 4Z"/></svg>';
  const ICON_BACK = '<svg viewBox="0 0 24 24"><path d="M9 5h11v14H9l-6-7 6-7Z"/><path d="m12.5 9.5 5 5m0-5-5 5"/></svg>';
  const ICON_MIC = '<svg viewBox="0 0 24 24"><rect x="9" y="3.5" width="6" height="11" rx="3"/><path d="M5.5 11.5a6.5 6.5 0 0 0 13 0"/><path d="M12 18v3M8.5 21h7"/></svg>';
  const ICON_ENTER = '<svg viewBox="0 0 24 24"><path d="M19 5v8a3 3 0 0 1-3 3H6"/><path d="m10 12.5-4 3.5 4 3.5"/></svg>';

  const THEMES = ['white', 'cream', 'mint', 'glass'];
  const THEME_NAMES = { white: '简约白', cream: '奶油粉', mint: '薄荷', glass: '玻璃蓝' };
  let theme = 'white';
  try { theme = localStorage.getItem('hoshioto.kbTheme.v2') || 'white'; } catch (err) { /* ignore */ }
  if (!THEMES.includes(theme)) theme = 'white';
  try {
    const qTheme = new URLSearchParams(location.search).get('theme');
    if (qTheme && THEMES.includes(qTheme)) theme = qTheme;
  } catch (err) { /* ignore */ }

  // ------------------------------------------------------------------
  //  Bridge / helpers
  // ------------------------------------------------------------------
  function send(obj) {
    try {
      if (window.chrome && window.chrome.webview) window.chrome.webview.postMessage(obj);
    } catch (err) { /* browser preview */ }
  }

  function escHtml(s) {
    return String(s).replace(/[&<>"']/g, (c) => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c]));
  }

  let toastTimer = 0;
  function showToast(text) {
    if (!toastEl) return;
    toastEl.textContent = text;
    toastEl.classList.add('show');
    clearTimeout(toastTimer);
    toastTimer = setTimeout(() => toastEl.classList.remove('show'), 1400);
  }

  function applyTheme(next, announce) {
    theme = next;
    document.body.className = 'theme-' + theme;
    try { localStorage.setItem('hoshioto.kbTheme.v2', theme); } catch (err) { /* ignore */ }
    if (announce) showToast('键盘样式：' + THEME_NAMES[theme]);
  }
  applyTheme(theme, false);

  // ------------------------------------------------------------------
  //  Build keys
  // ------------------------------------------------------------------
  function makeCharKey(ch, sub, extraClass) {
    const btn = document.createElement('button');
    btn.type = 'button';
    btn.className = 'k' + (extraClass ? ' ' + extraClass : '');
    btn.dataset.char = ch;
    // Reference layout shows capital letters on the caps; Shift still controls whether typed text is uppercase.
    const display = /^[a-z]$/i.test(ch) ? ch.toUpperCase() : ch;
    btn.innerHTML = `<span>${escHtml(display)}</span>` + (sub ? `<span class="sub">${escHtml(sub)}</span>` : '');
    if (sub) btn.classList.add('has-sub');
    const cand = candidateFor(ch);
    if (cand) btn.title = '长按并左右拖动：' + cand.label + ' / 大写';
    return btn;
  }

  function makeActionKey(action, label, cls, html) {
    const btn = document.createElement('button');
    btn.type = 'button';
    btn.className = 'k' + (cls ? ' ' + cls : '');
    btn.dataset.action = action;
    if (html) btn.innerHTML = html;
    else btn.textContent = label;
    return btn;
  }

  function buildRow(defs, rowIndex) {
    const row = document.createElement('div');
    row.className = 'row r' + (rowIndex + 1);
    defs.forEach((def) => {
      if (def === 'shift') {
        row.appendChild(makeActionKey('shift', '', 'special shift' + (shift ? ' on' : ''), ICON_SHIFT));
      } else if (def === 'backspace') {
        row.appendChild(makeActionKey('backspace', '', 'special backspace', ICON_BACK));
      } else if (Array.isArray(def)) {
        row.appendChild(makeCharKey(def[0], chineseMode ? (def[2] || def[1]) : def[1]));
      } else {
        row.appendChild(makeCharKey(def));
      }
    });
    return row;
  }

  function makeLangKey() {
    return makeActionKey('lang', '', 'special lang-key' + (chineseMode ? '' : ' en-active'),
      '<span class="lzh">中</span><span class="lslash">/</span><span class="len">英</span>');
  }

  function buildBottomRow() {
    const row = document.createElement('div');
    row.className = 'row r4';

    if (layout === 'letters') {
      row.appendChild(makeActionKey('mode:symbols', '符', 'special'));
      row.appendChild(makeActionKey('mode:numbers', '123', 'special'));
    } else if (layout === 'numbers') {
      row.appendChild(makeActionKey('mode:symbols', '符', 'special'));
      row.appendChild(makeActionKey('mode:letters', '返回', 'special'));
    } else {
      row.appendChild(makeActionKey('mode:numbers', '123', 'special'));
      row.appendChild(makeActionKey('mode:letters', 'ABC', 'special'));
    }

    row.appendChild(makeCharKey(chineseMode ? '，' : ',', '', 'special small'));
    const space = makeActionKey('space', '', 'space', `${ICON_MIC}<span>空格</span>`);
    space.title = '长按：语音输入（Win+H）';
    row.appendChild(space);
    row.appendChild(makeCharKey(chineseMode ? '。' : '.', '', 'special small'));
    row.appendChild(makeLangKey());
    const enter = makeActionKey('enter', '', 'blue enter', ICON_ENTER);
    enter.title = '回车 / 确认';
    row.appendChild(enter);
    return row;
  }

  function buildNumberLayout() {
    const wrap = document.createElement('div');
    wrap.className = 'num-layout';

    const left = document.createElement('div');
    left.className = 'num-side-left';
    ['@', '%', '/', '-'].forEach((ch) => {
      const b = makeCharKey(ch, null, 'small');
      left.appendChild(b);
    });
    wrap.appendChild(left);

    const digits = document.createElement('div');
    digits.className = 'num-digit-grid';
    '123456789'.split('').forEach((ch) => digits.appendChild(makeCharKey(ch)));
    wrap.appendChild(digits);

    const right = document.createElement('div');
    right.className = 'num-right';
    right.appendChild(makeActionKey('backspace', '', 'special backspace', ICON_BACK));
    const dot = makeCharKey('.'); dot.classList.add('dot'); right.appendChild(dot);
    const at = makeCharKey('@'); at.classList.add('special'); right.appendChild(at);
    wrap.appendChild(right);

    const bottom = document.createElement('div');
    bottom.className = 'num-bottom';
    bottom.appendChild(makeActionKey('mode:symbols', '符', 'special'));
    bottom.appendChild(makeActionKey('mode:letters', '返回', 'special'));
    const zero = makeCharKey('0'); zero.classList.add('wide0'); bottom.appendChild(zero);
    bottom.appendChild(makeActionKey('space', '', 'space', `${ICON_MIC}<span>空格</span>`));
    bottom.appendChild(makeActionKey('enter', '', 'blue enter', ICON_ENTER));
    wrap.appendChild(bottom);
    return wrap;
  }

  function render() {
    hideAltPicker();
    keysEl.innerHTML = '';
    if (layout === 'numbers') {
      keysEl.appendChild(buildNumberLayout());
      return;
    }
    const rows = layout === 'letters' ? LETTERS : (chineseMode ? SYMBOLS_CN : SYMBOLS);
    rows.forEach((defs, i) => keysEl.appendChild(buildRow(defs, i)));
    keysEl.appendChild(buildBottomRow());
  }

  function typeChar(ch) {
    let out = ch;
    if (/^[a-z]$/i.test(ch) && shift) out = ch.toUpperCase();
    send({ type: 'key', key: out });
  }

  function handleAction(action) {
    if (!action) return;
    if (action === 'shift') { shift = !shift; render(); return; }
    if (action === 'backspace') { send({ type: 'key', key: '__backspace__' }); return; }
    if (action === 'enter') { send({ type: 'key', key: '__enter__' }); return; }
    if (action === 'space') { send({ type: 'key', key: ' ' }); return; }
    if (action === 'hide') { send({ type: 'hide' }); return; }
    if (action === 'voice') { send({ type: 'key', key: '__voice__' }); return; }
    if (action === 'lang') { toggleLanguageMode(); return; }
    if (action.startsWith('mode:')) {
      const m = action.slice(5);
      if (m === 'letters' || m === 'numbers' || m === 'symbols') {
        layout = m; render();
      }
    }
  }

  // Keys handled through pointerdown/up gestures (not click).
  function isGestureKey(btn) {
    if (!btn) return false;
    if (btn.dataset.action === 'backspace' || btn.dataset.action === 'space') return true;
    return layout === 'letters' && !!btn.dataset.char && /^[a-z]$/i.test(btn.dataset.char);
  }

  function playLanguageAnimation(btn) {
    if (!btn) return;
    btn.classList.remove('switching');
    void btn.offsetWidth;
    btn.classList.add('switching');
    setTimeout(() => btn.classList.remove('switching'), 460);
  }

  function toggleLanguageMode() {
    chineseMode = !chineseMode;
    // Re-render so the letter superscripts, bottom punctuation and symbol layout all follow 中/英.
    render();
    playLanguageAnimation(keysEl.querySelector('.lang-key'));
    showToast(chineseMode ? '中文符号：，。？！；：“”（）《》' : 'English symbols: , . ! ? ; : ( )');
    send({ type: 'key', key: '__lang__' });
  }

  keysEl.addEventListener('click', (e) => {
    const btn = e.target.closest('.k');
    if (!btn) return;
    if (isGestureKey(btn)) return;
    if (btn.dataset.action === 'lang') {
      toggleLanguageMode();
      return;
    }
    if (btn.dataset.action) handleAction(btn.dataset.action);
    else if (btn.dataset.char !== undefined) typeChar(btn.dataset.char);
  });

  // ------------------------------------------------------------------
  //  Long-press gestures
  // ------------------------------------------------------------------
  let gesture = null;

  function clearGestureTimers(g) {
    if (!g) return;
    if (g.timer) { clearTimeout(g.timer); g.timer = 0; }
    if (g.interval) { clearInterval(g.interval); g.interval = 0; }
  }

  function hideAltPicker() {
    if (!altPickerEl) return;
    altPickerEl.classList.remove('show');
    altPickerEl.innerHTML = '';
  }

  function updateAltSelection() {
    if (!gesture || !gesture.options) return;
    const opts = altPickerEl.querySelectorAll('.alt-opt');
    opts.forEach((o, i) => o.classList.toggle('sel', i === gesture.index));
  }

  function showAltPicker(btn, ch) {
    const cand = candidateFor(ch);
    if (!cand || !gesture) return;
    const upper = ch.toUpperCase();
    gesture.options = [cand.alt, upper];
    gesture.index = 1; // default: uppercase
    const labels = [cand.label, '大写'];
    altPickerEl.innerHTML = '';
    gesture.options.forEach((val, i) => {
      const o = document.createElement('div');
      o.className = 'alt-opt' + (i === 1 ? ' sel' : '');
      o.innerHTML = `<span class="alt-char">${escHtml(val)}</span><span class="alt-label">${labels[i]}</span>`;
      altPickerEl.appendChild(o);
    });
    altPickerEl.classList.add('show');
    const rect = btn.getBoundingClientRect();
    const w = altPickerEl.offsetWidth || 158;
    const h = altPickerEl.offsetHeight || 72;
    let left = rect.left + rect.width / 2 - w / 2;
    left = Math.max(6, Math.min(left, window.innerWidth - w - 6));
    let top = rect.top - h - 7;
    if (top < 6) top = rect.bottom + 7;
    altPickerEl.style.left = left + 'px';
    altPickerEl.style.top = top + 'px';
  }

  function letterGestureDown(e, btn) {
    const ch = btn.dataset.char.toLowerCase();
    gesture = { kind: 'letter', btn, char: ch, pointerId: e.pointerId, timer: 0, long: false, options: null, index: 1 };
    gesture.timer = setTimeout(() => {
      if (!gesture || gesture.kind !== 'letter') return;
      gesture.long = true;
      showAltPicker(btn, ch);
    }, 360);
  }

  keysEl.addEventListener('pointerdown', (e) => {
    if (e.pointerType === 'mouse' && e.button !== 0) return;
    if (gesture) return;
    const btn = e.target.closest('.k');
    if (!btn) return;

    if (btn.dataset.action === 'backspace') {
      e.preventDefault();
      gesture = { kind: 'backspace', btn, pointerId: e.pointerId, timer: 0, interval: 0, long: false };
      send({ type: 'key', key: '__backspace__' });
      gesture.timer = setTimeout(() => {
        if (!gesture || gesture.kind !== 'backspace') return;
        gesture.long = true;
        gesture.interval = setInterval(() => send({ type: 'key', key: '__backspace__' }), 70);
      }, 420);
    } else if (btn.dataset.action === 'space') {
      e.preventDefault();
      gesture = { kind: 'space', btn, pointerId: e.pointerId, timer: 0, long: false };
      btn.classList.add('voice-armed');
      gesture.timer = setTimeout(() => {
        if (!gesture || gesture.kind !== 'space') return;
        gesture.long = true;
        btn.classList.remove('voice-armed');
        send({ type: 'key', key: '__voice__' });
        showToast('语音输入：请说话');
      }, 520);
    } else if (layout === 'letters' && btn.dataset.char && /^[a-z]$/i.test(btn.dataset.char)) {
      e.preventDefault();
      hideAltPicker();
      letterGestureDown(e, btn);
    } else {
      return;
    }

    try { btn.setPointerCapture(e.pointerId); } catch (err) { /* synthetic pointer in tests */ }
  }, { passive: false });

  window.addEventListener('pointermove', (e) => {
    if (!gesture || gesture.kind !== 'letter' || !gesture.long || e.pointerId !== gesture.pointerId) return;
    if (!gesture.options) return;
    const r = altPickerEl.getBoundingClientRect();
    if (r.width <= 0) return;
    const x = Math.max(0, Math.min(r.width - 1, e.clientX - r.left));
    const n = gesture.options.length;
    const idx = Math.max(0, Math.min(n - 1, Math.floor(x / (r.width / n))));
    if (idx !== gesture.index) { gesture.index = idx; updateAltSelection(); }
  });

  window.addEventListener('pointerup', (e) => {
    if (!gesture || e.pointerId !== gesture.pointerId) return;
    const g = gesture;

    if (g.kind === 'space') {
      clearGestureTimers(g);
      g.btn.classList.remove('voice-armed');
      gesture = null;
      if (!g.long) send({ type: 'key', key: ' ' });
      return;
    }
    if (g.kind === 'backspace') {
      clearGestureTimers(g);
      gesture = null;
      return;
    }
    if (g.kind === 'letter') {
      clearGestureTimers(g);
      gesture = null;
      if (g.long) {
        if (g.options) send({ type: 'key', key: g.options[g.index] });
        hideAltPicker();
      } else {
        hideAltPicker();
        typeChar(g.char);
      }
    }
  });

  window.addEventListener('pointercancel', (e) => {
    if (!gesture || (e.pointerId !== undefined && e.pointerId !== gesture.pointerId)) return;
    clearGestureTimers(gesture);
    if (gesture.btn) gesture.btn.classList.remove('voice-armed');
    gesture = null;
    hideAltPicker();
  });

  // ------------------------------------------------------------------
  //  Clipboard history
  // ------------------------------------------------------------------
  let clipItems = [];
  let clipOpen = false;

  function previewText(text) {
    const oneLine = String(text).replace(/\s+/g, ' ').trim();
    return oneLine.length > 110 ? oneLine.slice(0, 110) + '…' : oneLine;
  }

  function renderClipList() {
    if (!clipListEl) return;
    clipListEl.innerHTML = '';
    if (!clipItems.length) {
      const empty = document.createElement('div');
      empty.className = 'clip-empty';
      empty.textContent = '还没有剪贴板记录 — 复制一些文字试试';
      clipListEl.appendChild(empty);
      return;
    }
    clipItems.forEach((item) => {
      const b = document.createElement('button');
      b.type = 'button';
      b.className = 'clip-item';
      b.textContent = previewText(item);
      b.title = item;
      b.addEventListener('click', () => {
        send({ type: 'paste', text: item });
        closeClipboard();
        showToast('已粘贴');
      });
      clipListEl.appendChild(b);
    });
  }

  function openClipboard() {
    clipOpen = true;
    renderClipList();
    clipPanel.classList.remove('hidden');
    document.getElementById('btnClip').classList.add('active');
  }
  function closeClipboard() {
    clipOpen = false;
    clipPanel.classList.add('hidden');
    document.getElementById('btnClip').classList.remove('active');
  }

  document.getElementById('btnClip').addEventListener('click', () => {
    if (clipOpen) closeClipboard(); else openClipboard();
  });
  document.getElementById('clipClose').addEventListener('click', closeClipboard);
  document.getElementById('clipClear').addEventListener('click', () => {
    clipItems = [];
    send({ type: 'clearClipboard' });
    renderClipList();
  });

  // ------------------------------------------------------------------
  //  Toolbar: theme / language / hide
  // ------------------------------------------------------------------
  document.getElementById('btnHide').addEventListener('click', () => { closeClipboard(); send({ type: 'hide' }); });

  // ------------------------------------------------------------------
  //  Drag by holding the blank part of the top bar (always available, including while streaming)
  // ------------------------------------------------------------------
  let dragging = false;
  let dragPointerId = null;
  let dragLastX = 0;
  let dragLastY = 0;

  function endKeyboardDrag(e) {
    if (!dragging) return;
    if (e && e.pointerId !== undefined && e.pointerId !== dragPointerId) return;
    dragging = false;
    dragPointerId = null;
    send({ type: 'dragEnd' });
  }

  if (kbBar) {
    kbBar.addEventListener('pointerdown', (e) => {
      if (e.pointerType === 'mouse' && e.button !== 0) return;
      if (e.target.closest('button')) return;
      e.preventDefault();
      dragging = true;
      dragPointerId = e.pointerId;
      dragLastX = e.screenX;
      dragLastY = e.screenY;
      try { kbBar.setPointerCapture(e.pointerId); } catch (err) { /* synthetic pointer in tests */ }
      send({ type: 'dragStart', mouse: e.pointerType === 'mouse' });
    });
  }

  window.addEventListener('pointermove', (e) => {
    if (!dragging || e.pointerId !== dragPointerId) return;
    // Use screen coordinates: client coordinates change when the window itself follows the pointer,
    // which would cancel out the delta after the first move.
    const dx = e.screenX - dragLastX;
    const dy = e.screenY - dragLastY;
    dragLastX = e.screenX;
    dragLastY = e.screenY;
    if (dx !== 0 || dy !== 0) send({ type: 'dragMove', dx, dy });
  });
  window.addEventListener('pointerup', endKeyboardDrag);
  window.addEventListener('pointercancel', endKeyboardDrag);
  if (kbBar) {
    kbBar.addEventListener('lostpointercapture', (e) => {
      if (dragging) endKeyboardDrag(e);
    });
  }

  document.addEventListener('dragstart', (e) => e.preventDefault());

  if (window.chrome && window.chrome.webview && window.chrome.webview.addEventListener) {
    window.chrome.webview.addEventListener('message', (e) => {
      const m = e.data;
      if (!m || typeof m !== 'object') return;
      if (m.type === 'clipboardHistory') {
        clipItems = Array.isArray(m.items) ? m.items : [];
        if (clipOpen) renderClipList();
      } else if (m.type === 'theme' && THEMES.includes(m.theme)) {
        applyTheme(m.theme, false);
      } else if (m.type === 'reset') {
        // Re-opening the keyboard resets Caps/Shift and goes back to the main letter layout.
        shift = false;
        layout = 'letters';
        gesture = null;
        hideAltPicker();
        closeClipboard();
        render();
      }
    });
  }

  // Optional preview parameter: keyboard.html?layout=numbers|symbols|letters
  try {
    const qLayout = new URLSearchParams(location.search).get('layout');
    if (qLayout === 'letters' || qLayout === 'numbers' || qLayout === 'symbols') layout = qLayout;
    const qLang = new URLSearchParams(location.search).get('lang');
    if (qLang === 'en') chineseMode = false;
    else if (qLang === 'zh') chineseMode = true;
  } catch (err) { /* ignore */ }

  render();

  // Debug / smoke-test helpers.
  window.__kb = {
    render,
    typeChar,
    handleAction,
    send,
    showToast,
    setLayout: (m) => { if (m === 'letters' || m === 'numbers' || m === 'symbols') { layout = m; shift = false; hideAltPicker(); render(); } },
    setTheme: (t) => { if (THEMES.includes(t)) applyTheme(t, true); },
    getTheme: () => theme,
    openClipboard,
    closeClipboard,
    getClipItems: () => clipItems.slice(),
    getGesture: () => (gesture ? { kind: gesture.kind, long: gesture.long, index: gesture.index, options: gesture.options || null } : null),
    getDragEnabled: () => true,
    getChineseMode: () => chineseMode,
    setChineseModeDebug: (v) => { chineseMode = !!v; render(); },
    getShift: () => shift,
    resetStateDebug: () => { shift = false; layout = 'letters'; hideAltPicker(); closeClipboard(); render(); },
  };
})();
