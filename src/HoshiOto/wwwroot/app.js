/* 星音 HoshiOto — UI logic (no framework) */
(() => {
  'use strict';

  const $ = (sel, root = document) => root.querySelector(sel);
  const $$ = (sel, root = document) => Array.from(root.querySelectorAll(sel));
  const esc = (s) => String(s ?? '').replace(/[&<>"']/g, (c) => ({
    '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;'
  }[c]));

  const preview = !(window.chrome && window.chrome.webview);
  const PAGE_META = {
    overview: ['总览', 'Overview'],
    screen: ['显示与声音', 'Display & Sound'],
    more: ['输入与启动', 'Input & Launch'],
    sunshine: ['Sunshine', 'Deploy & Pair'],
    settings: ['设置', 'Settings'],
  };

  const AV_PRESETS = {
    desktop: { autoScreenOff: false, audioMode: 'both' },
    quiet: { autoScreenOff: false, audioMode: 'stream' },
    immersive: { autoScreenOff: true, audioMode: 'stream' },
    shared: { autoScreenOff: true, audioMode: 'both' },
  };

  const PERF_META = [
    { id: 'resolution', label: '分辨率' },
    { id: 'frameRate', label: '帧率' },
    { id: 'codec', label: '编码' },
    { id: 'encoder', label: '编码器' },
    { id: 'audioBitrate', label: '音频码率' },
    { id: 'audioFormat', label: '音频规格' },
    { id: 'refreshRate', label: '刷新率' },
    { id: 'traffic', label: '累计流量' },
    { id: 'throughput', label: '实时吞吐' },
    { id: 'networkStatus', label: '网络状态' },
  ];

  const SUNSHINE_FIELDS = [
    { key: 'sunshine_name', label: '主机显示名', hint: 'Moonlight 中看到的电脑名称', type: 'text' },
    { key: 'encoder', label: '编码器', type: 'select', autoLabel: '自动', options: [['nvenc', 'nvenc'], ['quicksync', 'quicksync'], ['amdvce', 'amdvce'], ['software', 'software']] },
    { key: 'capture', label: '屏幕采集', hint: '自动 = Sunshine 自己选择', type: 'select', autoLabel: '自动', options: [['ddx', 'ddx']] },
    { key: 'output_name', label: '输出显示器', type: 'select', autoLabel: '自动' },
    { key: 'audio_sink', label: '音频回环设备', type: 'select', autoLabel: '自动' },
    { key: 'port', label: '端口', hint: '1029–65514，默认 47989', type: 'number' },
    { key: 'address_family', label: '网络协议', type: 'select', autoLabel: '默认', options: [['ipv4', 'ipv4'], ['both', 'ipv4 + ipv6']] },
    { key: 'origin_web_ui_allowed', label: 'Web UI 允许来源', type: 'select', autoLabel: '默认', options: [['pc', '仅本机'], ['lan', '局域网'], ['wan', '任意']] },
    { key: 'system_tray', label: 'Sunshine 托盘图标', type: 'select', autoLabel: '默认', options: [['enabled', 'enabled'], ['disabled', 'disabled']] },
    { key: 'upnp', label: 'UPnP 端口映射', type: 'select', autoLabel: '默认', options: [['enabled', 'enabled'], ['disabled', 'disabled']] },
  ];

  let state = null;
  let currentPage = 'overview';
  let clockBase = 0;
  let clockAt = Date.now();
  let devicesSig = '';
  let helperSigPc = null;
  let activitySig = '';
  let resolutionSig = '';
  let micSig = '';
  let sunSelectedPairingId = '';
  let sunGeneratedSig = '';

  // ------------------------------------------------------------------
  //  Bridge
  // ------------------------------------------------------------------
  function send(cmd, value) {
    if (preview) return;
    try {
      if (value === undefined) window.chrome.webview.postMessage({ cmd });
      else window.chrome.webview.postMessage({ cmd, value });
    } catch (err) {
      console.error('postMessage failed', err);
    }
  }

  if (!preview) {
    window.chrome.webview.addEventListener('message', (e) => {
      const m = e.data;
      if (!m || typeof m !== 'object') return;
      if (m.type === 'state') applyState(m.state);
      else if (m.type === 'toast') showToast(m.text, m.kind);
    });
  }

  // ------------------------------------------------------------------
  //  Small helpers
  // ------------------------------------------------------------------
  const setText = (el, text) => { if (el) el.textContent = text; };
  const audioName = (m) => m === 'both' ? '同时' : m === 'pc' ? '仅电脑' : m === 'stream' ? '仅串流设备' : '未设置';
  const audioChip = (m) => m === 'both' ? '声音 · 同时输出' : m === 'pc' ? '声音 · 仅电脑' : m === 'stream' ? '声音 · 仅串流设备' : '声音 · 未切换';
  const screenName = (m) => m === 'ddc' ? 'DDC/CI' : m === 'system' ? '系统息屏' : '';

  function fmtDuration(total) {
    total = Math.max(0, Math.floor(total || 0));
    const h = Math.floor(total / 3600);
    const m = Math.floor((total % 3600) / 60);
    const s = total % 60;
    const pad = (n) => String(n).padStart(2, '0');
    return `${pad(h)}:${pad(m)}:${pad(s)}`;
  }

  function showToast(text, kind) {
    if (!text) return;
    const wrap = $('#toastWrap');
    if (!wrap) return;
    const el = document.createElement('div');
    el.className = 'toast ' + (kind || '');
    el.textContent = text;
    wrap.appendChild(el);
    while (wrap.children.length > 3) wrap.firstChild.remove();
    setTimeout(() => {
      el.style.transition = 'opacity .22s, transform .22s';
      el.style.opacity = '0';
      el.style.transform = 'translateY(-6px)';
      setTimeout(() => el.remove(), 240);
    }, 3400);
  }

  // ------------------------------------------------------------------
  //  Page navigation
  // ------------------------------------------------------------------
  function goPage(name) {
    if (name === 'audio') name = 'screen';
    if (!PAGE_META[name]) name = 'overview';
    currentPage = name;
    $$('.page').forEach((p) => p.classList.toggle('active', p.id === 'page-' + name));
    $$('.nav-item').forEach((n) => n.classList.toggle('active', n.dataset.page === name));
    const meta = PAGE_META[name];
    setText($('#pageTitle'), meta[0]);
    setText($('#pageEn'), meta[1]);
    const pg = $('#page-' + name);
    if (pg) pg.scrollTop = 0;
  }

  $$('.nav-item').forEach((btn) => {
    btn.addEventListener('click', () => goPage(btn.dataset.page));
  });

  // ------------------------------------------------------------------
  //  State rendering
  // ------------------------------------------------------------------
  const ICON_MONITOR_CHECK = '<svg viewBox="0 0 24 24"><rect x="3" y="4" width="18" height="12" rx="2"/><path d="M8.5 20h7M12 16.5V20"/><path d="m9 10.4 2 2 3.8-4"/></svg>';
  const ICON_MONITOR = '<svg viewBox="0 0 24 24"><rect x="3" y="4" width="18" height="12" rx="2"/><path d="M8.5 20h7M12 16.5V20"/></svg>';
  const ICON_SPEAKER = '<svg viewBox="0 0 24 24"><path d="M4 10v4h3.2l4.3 3.4V6.6L7.2 10H4Z"/><path d="M15.3 9.2a4.2 4.2 0 0 1 0 5.6"/><path d="M18 6.8a7.6 7.6 0 0 1 0 10.4"/></svg>';
  const ICON_MOON = '<svg viewBox="0 0 24 24"><path d="M19 14.5A8 8 0 1 1 9.5 5a6.4 6.4 0 0 0 9.5 9.5Z"/></svg>';

  function applyState(s) {
    if (!s) return;
    state = s;
    const cfg = s.config || {};

    // ----- main UI theme (奶油粉 / 简约白 / 简约黑 / 暖阳 / 森绿)
    const uiTheme = ['white', 'black', 'warm', 'forest'].includes(cfg.uiTheme) ? cfg.uiTheme : 'pink';
    document.body.classList.toggle('theme-white', uiTheme === 'white' || uiTheme === 'black' || uiTheme === 'warm');
    document.body.classList.toggle('theme-black', uiTheme === 'black');
    document.body.classList.toggle('theme-warm', uiTheme === 'warm');
    document.body.classList.toggle('theme-forest', uiTheme === 'forest');
    $$('.ui-theme-opt').forEach((b) => b.classList.toggle('selected', b.dataset.value === uiTheme));

    // ----- version
    const ver = 'v' + (s.version || '0.1.6');
    setText($('#versionSide'), ver);
    setText($('#versionSettings'), ver);
    $$('.pagefoot .ver').forEach((el) => setText(el, ver));

    // ----- sunshine pill
    const pill = $('#sunPill');
    const sunText = $('#sunText');
    if (pill && sunText) {
      let label;
      if (s.sunshineRunning) label = s.logOk ? 'Sunshine 已连接' : 'Sunshine · 日志未找到';
      else label = '未检测到 Sunshine';
      sunText.textContent = label;
      pill.classList.toggle('off', !(s.sunshineRunning && s.logOk));
      const sunUp = !!(s.sunshineRunning || (s.sunshine && s.sunshine.serviceRunning));
      const mRestart = $('#sunMenuRestart'), mStop = $('#sunMenuStop'), mStart = $('#sunMenuStart');
      if (mRestart) mRestart.classList.toggle('hidden', !sunUp);
      if (mStop) mStop.classList.toggle('hidden', !sunUp);
      if (mStart) mStart.classList.toggle('hidden', sunUp);
    }

    // ----- hero (compact: status + settings + clock)
    const streaming = !!s.streaming;
    setText($('#heroStatus'), streaming ? '正在串流' : '等待串流开始');
    const heroDot = $('#heroDot');
    if (heroDot) heroDot.classList.toggle('idle', !streaming);

    const chips = $('#heroChips');
    if (chips) {
      let html = '';
      if (streaming) {
        if (s.appliedScreenOff) {
          html += `<span class="chip">${ICON_MONITOR_CHECK} 显示器 · 已通过 ${esc(screenName(s.appliedScreenMethod) || 'DDC/CI')} 息屏</span>`;
        } else {
          html += `<span class="chip quiet">${ICON_MONITOR} 显示器 · 保持亮起（未息屏）</span>`;
        }
        if (s.appliedAudioMode) {
          html += `<span class="chip">${ICON_SPEAKER} ${esc(audioChip(s.appliedAudioMode))}</span>`;
        } else {
          html += `<span class="chip quiet">${ICON_SPEAKER} 声音 · 未切换</span>`;
        }
      } else {
        if (cfg.autoScreenOff) html += `<span class="chip">${ICON_MOON} 自动息屏 · ${esc(screenName(cfg.screenMethod))}</span>`;
        else html += `<span class="chip quiet">${ICON_MOON} 自动息屏 · 已关闭</span>`;
        html += `<span class="chip">${ICON_SPEAKER} 音频去向 · ${esc(audioName(cfg.audioMode))}</span>`;
      }
      chips.innerHTML = html;
    }

    setText($('#heroClockLabel'), streaming ? '本次串流' : '等待串流开始');
    const clock = $('#heroClock');
    if (clock) {
      clock.classList.toggle('idle', !streaming);
      if (streaming) {
        clockBase = s.elapsedSeconds || 0;
        clockAt = Date.now();
        clock.textContent = fmtDuration(clockBase);
      } else {
        clock.textContent = '待机中';
      }
    }
    clockAt = Date.now();
    if (streaming) clockBase = s.elapsedSeconds || 0;

    const btnWake = $('#btnWake');
    if (btnWake) btnWake.classList.toggle('hidden', !(streaming && s.appliedScreenOff));
    const btnEndStream = $('#btnEndStream');
    if (btnEndStream) {
      btnEndStream.disabled = !streaming;
      btnEndStream.title = streaming ? '结束当前串流' : '当前未在串流';
    }

    // ----- audio hint / deferred notice
    const hint = $('#audioHint');
    if (hint) {
      const deferred = streaming && s.appliedAudioMode && s.appliedAudioMode !== cfg.audioMode;
      hint.classList.toggle('deferred', !!deferred);
      hint.textContent = deferred
        ? `本次串流：${audioName(s.appliedAudioMode)} · 更改将在下一次串流生效`
        : '串流开始时自动切换 · 结束后恢复原设备';
    }

    // ----- mode buttons
    $$('[data-cmd="setAudioMode"]').forEach((el) => {
      const on = el.dataset.value === cfg.audioMode;
      el.classList.toggle('selected', on);
      el.setAttribute('aria-pressed', on ? 'true' : 'false');
    });
    $$('[data-av-preset]').forEach((el) => {
      const p = AV_PRESETS[el.dataset.avPreset];
      const on = !!p && p.autoScreenOff === !!cfg.autoScreenOff && p.audioMode === (cfg.audioMode || 'both');
      el.classList.toggle('selected', on);
      el.setAttribute('aria-pressed', on ? 'true' : 'false');
    });

    // ----- screen method buttons
    $$('[data-cmd="setScreenMethod"]').forEach((el) => {
      const on = el.dataset.value === cfg.screenMethod;
      el.classList.toggle('sel', on);
      el.setAttribute('aria-pressed', on ? 'true' : 'false');
    });

    // ----- toggles
    const toggleMap = {
      autoScreenOff: !!cfg.autoScreenOff,
      ddcFallback: !!cfg.ddcFallback,
      autoStart: !!cfg.autoStart,
      startMinimized: !!cfg.startMinimized,
      minimizeToTray: !!cfg.minimizeToTray,
      notifications: !!cfg.notifications,
      screenKeyboardAuto: !!cfg.screenKeyboardAuto,
      lockOnStreamEnd: !!cfg.lockOnStreamEnd,
      resolutionSwitch: !!cfg.resolutionSwitch,
      steamBigPicture: !!cfg.steamBigPicture,
    };
    $$('[data-toggle]').forEach((el) => {
      const name = el.dataset.toggle;
      if (!(name in toggleMap)) return;
      const on = toggleMap[name];
      el.classList.toggle('on', on);
      el.setAttribute('aria-pressed', on ? 'true' : 'false');
    });

    // ----- screen badges / monitor summary
    const overviewBadge = $('#screenBadge');
    if (overviewBadge) {
      let cls = 'badge ', txt = '已启用';
      if (!cfg.autoScreenOff) { cls += 'off'; txt = '已关闭'; }
      else if (streaming && s.appliedScreenOff) { cls += 'ok'; txt = '本次已生效'; }
      else if (streaming) { cls += 'warn'; txt = '本次未生效'; }
      else { cls += 'ok'; txt = '已启用'; }
      overviewBadge.className = cls;
      overviewBadge.textContent = txt;
    }
    const stateBadge = $('#screenStateBadge');
    if (stateBadge) {
      let cls = 'badge ', txt = '已启用';
      if (s.testing) { cls += 'warn'; txt = '测试中…'; }
      else if (!cfg.autoScreenOff) { cls += 'off'; txt = '已关闭'; }
      else if (streaming && s.appliedScreenOff) { cls += 'ok'; txt = '本次已生效'; }
      else if (streaming) { cls += 'warn'; txt = '本次未生效'; }
      else { cls += 'ok'; txt = '已启用'; }
      stateBadge.className = cls;
      stateBadge.textContent = txt;
    }
    const monitorCount = s.monitorCount || 0;
    const ddcCount = s.ddcSupported || 0;
    let monitorText;
    if (monitorCount <= 0) monitorText = '未检测到显示器信息';
    else if (ddcCount <= 0) monitorText = `检测到 ${monitorCount} 台显示器 · 未检测到 DDC/CI 支持`;
    else if (ddcCount >= monitorCount) monitorText = `检测到 ${monitorCount} 台显示器 · 均支持 DDC/CI`;
    else monitorText = `检测到 ${monitorCount} 台显示器 · ${ddcCount} 台支持 DDC/CI`;
    setText($('#monitorSummary'), monitorText);
    const infoStrip = $('.info-strip');
    if (infoStrip) infoStrip.classList.toggle('warn', ddcCount <= 0);
    const screenFine = $('#screenFine');
    if (screenFine) {
      screenFine.textContent = (ddcCount > 0
        ? `${ddcCount} 台显示器支持 DDC/CI`
        : `${monitorCount} 台显示器`) + ' · 串流结束后自动唤醒';
    }

    // ----- devices / selects
    renderDeviceSelects(s, cfg);
    renderToolSelects(s, cfg);
    setDeviceNotes(s, cfg);
    renderKeyboardMode(cfg);
    renderPerformance(s, cfg);
    renderSunshine(s);

    // ----- helper block (audio page)
    const helper = $('#helperBlock');
    if (helper) helper.classList.toggle('hidden', cfg.audioMode !== 'pc');

    // ----- audio page notice
    const noticeEl = $('#audioPageNotice');
    if (noticeEl) {
      let notice = '';
      if (s.notice && !String(s.notice).includes('息屏')) notice = s.notice;
      else if (streaming && s.appliedAudioMode && s.appliedAudioMode !== cfg.audioMode) {
        notice = `本次串流正在使用「${audioName(s.appliedAudioMode)}」，更改将在下一次串流开始时生效。`;
      }
      noticeEl.textContent = notice;
      noticeEl.classList.toggle('show', !!notice);
    }

    // ----- activity list (settings page)
    const acts = s.activity || [];
    const actSig = JSON.stringify(acts);
    if (actSig !== activitySig) {
      activitySig = actSig;
      const list = $('#activityList');
      if (list) {
        if (!acts.length) list.innerHTML = '<div class="act-empty">还没有活动记录</div>';
        else list.innerHTML = acts.map((a) => `<div class="act"><span class="act-time">${esc(a.time)}</span><span class="act-text">${esc(a.text)}</span></div>`).join('');
      }
    }

    setText($('#logPathText'), s.logPath || '未找到 Sunshine 日志（请确认已安装并运行 Sunshine）');

    const testBtn = $('#btnTestScreen');
    if (testBtn) testBtn.disabled = !!s.testing;
  }

  function renderDeviceSelects(s, cfg) {
    const devices = s.devices || [];
    const sig = JSON.stringify(devices.map((d) => [d.id, d.name]));
    const pcId = cfg.pcDeviceId || '';
    if (sig !== devicesSig || helperSigPc !== pcId) {
      devicesSig = sig;
      helperSigPc = pcId;
      const pcOptions = devices.map((d) => `<option value="${esc(d.id)}">${esc(d.name)}</option>`).join('');
      $$('.js-pc-device').forEach((sel) => { sel.innerHTML = pcOptions; });
      const helperOptions = `<option value="">自动（${esc(s.helperDeviceName || '无可用设备')}）</option>` +
        devices.filter((d) => d.id !== pcId).map((d) => `<option value="${esc(d.id)}">${esc(d.name)}</option>`).join('');
      $$('.js-helper-device').forEach((sel) => { sel.innerHTML = helperOptions; });
    }
    $$('.js-pc-device').forEach((sel) => { if (sel.value !== pcId) sel.value = pcId; });
    $$('.js-helper-device').forEach((sel) => { if (sel.value !== (cfg.helperCaptureDeviceId || '')) sel.value = cfg.helperCaptureDeviceId || ''; });
  }

  function setDeviceNotes(s, cfg) {
    const n1 = $('#overviewDeviceNote');
    if (n1) {
      n1.textContent = `Sunshine 会捕获这台设备的声音${s.devices && s.devices.length > 1 ? '' : ' · 仅检测到一台播放设备'}`;
    }
    const n2 = $('#audioDeviceNote');
    if (n2) n2.textContent = '你在这台设备上听到声音';
  }

  function renderToolSelects(s, cfg) {
    const resList = s.resolutions || [];
    const rsig = JSON.stringify(resList);
    if (rsig !== resolutionSig) {
      resolutionSig = rsig;
      const html = resList.map((r) => {
        const parts = String(r).split('x');
        return `<option value="${esc(r)}">${esc(parts[0])} × ${esc(parts[1] || '')}</option>`;
      }).join('');
      $$('.js-resolution-select').forEach((sel) => { sel.innerHTML = html; });
    }
    $$('.js-resolution-select').forEach((sel) => {
      const want = cfg.streamResolution || '';
      if (sel.value !== want) sel.value = want;
    });
    setText($('#currentResolutionText'), s.currentResolution ? `当前分辨率：${s.currentResolution}` : '');

    const mics = s.microphones || [];
    const msig = JSON.stringify(mics.map((m) => [m.id, m.name]));
    if (msig !== micSig) {
      micSig = msig;
      const html = mics.map((m) => `<option value="${esc(m.id)}">${esc(m.name)}</option>`).join('');
      $$('.js-mic-device, .js-mic-pc-device, .js-mic-stream-device').forEach((sel) => { sel.innerHTML = html; });
    }
    $$('.js-mic-pc-device').forEach((sel) => {
      const want = cfg.pcMicDeviceId || '';
      if (sel.value !== want) sel.value = want;
    });
    $$('.js-mic-stream-device').forEach((sel) => {
      const want = cfg.streamMicDeviceId || '';
      if (sel.value !== want) sel.value = want;
    });
    $$('.js-mic-device').forEach((sel) => {
      const want = cfg.pcMicDeviceId || '';
      if (sel.value !== want) sel.value = want;
    });

    const kb = $('#btnKeyboard');
    if (kb) kb.textContent = s.keyboardVisible ? '收起屏幕键盘' : '显示屏幕键盘';

    const themeNames = [['white', '简约白'], ['cream', '奶油粉'], ['mint', '薄荷'], ['glass', '玻璃蓝']];
    $$('.js-keyboard-theme').forEach((sel) => {
      if (!sel.options.length) {
        sel.innerHTML = themeNames.map(([v, n]) => `<option value="${v}">${n}</option>`).join('');
      }
      const want = cfg.keyboardTheme || 'white';
      if (sel.value !== want) sel.value = want;
    });
  }

  function renderKeyboardMode(cfg) {
    const mode = cfg.screenKeyboardMode || 'off';
    $$('.seg-ctrl[data-seg="keyboardMode"] .seg-btn').forEach((b) => {
      b.classList.toggle('on', b.dataset.value === mode);
    });
  }

  function perfVisibleIds(cfg) {
    const raw = (cfg.perfVisible || '').trim();
    if (raw === '') return PERF_META.map((m) => m.id);
    if (raw === 'none') return [];
    const set = new Set(raw.split(',').map((x) => x.trim()).filter(Boolean));
    return PERF_META.filter((m) => set.has(m.id)).map((m) => m.id);
  }

  function renderPerformance(s, cfg) {
    const grid = $('#perfGrid');
    if (!grid) return;
    const perf = s.performance || {};
    const ids = perfVisibleIds(cfg);
    let html = '';
    ids.forEach((id) => {
      const meta = PERF_META.find((m) => m.id === id);
      if (!meta) return;
      const raw = perf[id];
      const value = (raw === undefined || raw === null || raw === '') ? '—' : String(raw);
      const na = value === '—' || value === '未串流';
      html += `<div class="perf-tile${na ? ' na' : ''}" title="${esc(meta.label)}">` +
        `<span class="pt-label">${esc(meta.label)}</span><span class="pt-value">${esc(value)}</span></div>`;
    });
    if (!ids.length) html = '<div class="perf-empty">还没有勾选要显示的性能项 — 点右上角「显示项」选择</div>';
    if (grid.dataset.sig !== html) {
      grid.dataset.sig = html;
      grid.innerHTML = html;
    }

    const box = $('#perfChecks');
    if (box) {
      const sig = cfg.perfVisible || '';
      if (box.dataset.sig !== sig) {
        box.dataset.sig = sig;
        const visible = new Set(ids);
        box.innerHTML = PERF_META.map((m) =>
          `<label class="perf-checkline" title="${esc(m.label)}">` +
          `<input type="checkbox" class="perf-check" value="${esc(m.id)}"${visible.has(m.id) ? ' checked' : ''}>` +
          `<span>${esc(m.label)}</span></label>`).join('');
      }
    }
  }

  function renderSunshine(s) {
    const sun = s.sunshine;
    const summary = $('#sunshineSummary');
    if (!summary || !sun) return;

    let text;
    if (sun.installed) {
      text = `已安装 ${sun.installedVersion || ''} · 服务 ${sun.serviceStatus || '未知'}`;
      if (sun.latestKnown && sun.latestVersion) text += ` · 最新 ${sun.latestVersion}`;
      if (sun.wingetAvailable) text += ` · winget ${sun.wingetVersion || '可用'}`;
    } else {
      text = '未检测到 Sunshine';
      if (sun.latestKnown && sun.latestVersion) text += ` · 最新 ${sun.latestVersion}`;
      if (sun.wingetAvailable) text += ` · winget ${sun.wingetVersion || '可用'}`;
    }
    setText(summary, text);
    const ovDeploySummary = $('#overviewDeploySummary');
    if (ovDeploySummary) setText(ovDeploySummary, text);
    const dot = $('#sunshineDot');
    if (dot) dot.className = 'sunshine-dot' + (sun.serviceRunning ? ' running' : (sun.installed ? ' stopped' : ' missing'));

    const rem = $('#sunshineRemember');
    if (rem) rem.checked = !!sun.rememberCredentials;
    const userEl = $('#sunshineUser'), passEl = $('#sunshinePass');
    const genKey = (sun.generatedUsername || '') + '|' + (sun.generatedPassword || '');
    if (genKey !== '|' && genKey !== sunGeneratedSig) {
      sunGeneratedSig = genKey;
      if (userEl) userEl.value = sun.generatedUsername || '';
      if (passEl) passEl.value = sun.generatedPassword || '';
    }
    if (userEl && !userEl.value) userEl.value = sun.savedUsername || '';
    if (passEl && !passEl.value) passEl.value = sun.savedPassword || '';

    const busy = !!sun.busy;
    const ovDeploy = $('#overviewDeploy');
    if (ovDeploy) {
      const show = !sun.installed || busy || !!(sun.generatedUsername && sun.generatedPassword);
      ovDeploy.classList.toggle('hidden', !show);
      const ovTitle = $('#overviewDeployTitle');
      if (ovTitle) setText(ovTitle, busy ? '正在部署 Sunshine…' : (sun.installed ? 'Sunshine 部署完成' : '还没安装 Sunshine'));
    }
    ['sunshineRefresh', 'sunshineInstallMsi', 'sunshineInstallWinget'].forEach((c) => {
      const b = $(`[data-cmd="${c}"]`); if (b) b.disabled = busy;
    });
    setText($('#sunshineDeployMsg'), sun.deployMessage || '');
    setText($('#overviewDeployMsg'), sun.deployMessage || '');
    const gen = $('#sunshineGenerated');
    if (gen) {
      if (sun.generatedUsername && sun.generatedPassword) {
        const sig = sun.generatedUsername + '|' + sun.generatedPassword + '|' + (sun.rememberCredentials ? '1' : '0');
        if (gen.dataset.sig !== sig) {
          gen.dataset.sig = sig;
          gen.innerHTML = `新账号 <code>${esc(sun.generatedUsername)}</code> · 密码 <code>${esc(sun.generatedPassword)}</code> ` +
            `<button type="button" class="sun-copy" data-copy="${esc(sun.generatedPassword)}">复制密码</button>` +
            (sun.rememberCredentials ? ' <span class="sun-remembered">已记住</span>' : '');
        }
        gen.classList.remove('hidden');
      } else {
        gen.classList.add('hidden');
        gen.innerHTML = '';
        delete gen.dataset.sig;
      }
    }
    const ovGen = $('#overviewDeployGenerated');
    if (ovGen) {
      if (sun.generatedUsername && sun.generatedPassword) {
        ovGen.innerHTML = gen ? gen.innerHTML : '';
        ovGen.classList.remove('hidden');
      } else {
        ovGen.innerHTML = '';
        ovGen.classList.add('hidden');
      }
    }
    const progressWrap = [$('#sunshineProgress'), $('#overviewDeployProgress')];
    const progressBar = [$('#sunshineProgressBar'), $('#overviewDeployProgressBar')];
    const showProgress = busy && (sun.downloadPercent || 0) > 0;
    progressWrap.forEach((p) => { if (p) p.classList.toggle('hidden', !showProgress); });
    progressBar.forEach((b) => { if (b) b.style.width = showProgress ? Math.max(0, Math.min(100, sun.downloadPercent)) + '%' : '0%'; });

    setText($('#sunshineConfigMsg'), sun.configMessage || '');
    const loginBtn = $('[data-cmd="sunshineConfigLogin"]'); if (loginBtn) loginBtn.disabled = !!sun.configBusy;
    const saveBtn = $('[data-cmd="sunshineConfigSave"]'); if (saveBtn) saveBtn.disabled = !!sun.configBusy;

    const fields = $('#sunshineFields'), saveRow = $('#sunshineSaveRow'), empty = $('#sunshineConfigEmpty');
    if (fields) {
      if (!sun.configConnected) {
        if (fields.dataset.sig) { fields.innerHTML = ''; delete fields.dataset.sig; }
        if (saveRow) saveRow.classList.add('hidden');
        if (empty) empty.classList.remove('hidden');
      } else {
        if (empty) empty.classList.add('hidden');
        const vals = sun.configValues || {};
        const sig = JSON.stringify(vals);
        if (fields.dataset.sig !== sig) {
          fields.dataset.sig = sig;
          fields.innerHTML = SUNSHINE_FIELDS.map((f) => {
            const val = vals[f.key] === undefined || vals[f.key] === null ? '' : String(vals[f.key]);
            let ctl;
            if (f.type === 'select') {
              let opts = [];
              if (f.key === 'output_name') opts = ((sun.fieldOptions && sun.fieldOptions.output_name) || []).map((v) => [v, v]);
              else if (f.key === 'audio_sink') {
                const dyn = (sun.fieldOptions && sun.fieldOptions.audio_sink) || [];
                const local = (s.devices || []).map((d) => d.name);
                opts = Array.from(new Set([...dyn, ...local])).map((v) => [v, v]);
              } else opts = (f.options || []).slice();
              if (val && !opts.some((o) => String(o[0]) === val)) opts.push([val, val]);
              ctl = `<select class="sun-field" data-sun-key="${esc(f.key)}"><option value="">${esc(f.autoLabel || '默认')}</option>` +
                opts.map(([v, l]) => `<option value="${esc(v)}"${String(v) === val ? ' selected' : ''}>${esc(l)}</option>`).join('') + '</select>';
            } else if (f.type === 'number') {
              ctl = `<input class="sun-field" data-sun-key="${esc(f.key)}" type="number" min="1029" max="65514" value="${esc(val)}" autocomplete="off">`;
            } else {
              ctl = `<input class="sun-field" data-sun-key="${esc(f.key)}" type="text" value="${esc(val)}" autocomplete="off">`;
            }
            return `<div class="sun-field-wrap"${f.hint ? ` title="${esc(f.hint)}"` : ''}><label>${esc(f.label)}</label>${ctl}</div>`;
          }).join('');
        }
        if (saveRow) saveRow.classList.toggle('hidden', false);
      }
    }

    const pairBox = $('#sunshinePairings'), pairMsg = $('#sunshinePairingMsg');
    const pinBtn = $('[data-cmd="sunshinePinSubmit"]'), pinInput = $('#sunshinePin');
    if (pairBox) {
      if (!sun.configConnected) {
        if (pairBox.dataset.sig !== 'off') {
          pairBox.dataset.sig = 'off';
          pairBox.innerHTML = '<div class="sunshine-empty">连接后显示待配对设备。</div>';
        }
        sunSelectedPairingId = '';
      } else {
        const list = sun.pairings || [];
        if (!list.some((p) => p.id === sunSelectedPairingId)) sunSelectedPairingId = list.length ? list[0].id : '';
        const psig = JSON.stringify(list.map((p) => [p.id, p.name, p.address])) + '|' + sunSelectedPairingId;
        if (pairBox.dataset.sig !== psig) {
          pairBox.dataset.sig = psig;
          if (!list.length) pairBox.innerHTML = '<div class="sunshine-empty">等待 Moonlight 发起配对…</div>';
          else pairBox.innerHTML = list.map((p) =>
            `<label class="sun-pair-option${p.id === sunSelectedPairingId ? ' sel' : ''}">` +
            `<input type="radio" name="sunPairing" value="${esc(p.id)}"${p.id === sunSelectedPairingId ? ' checked' : ''}>` +
            `<span class="sun-pair-main"><b>${esc(p.name || '未命名设备')}</b><em>${esc(p.address || '')}</em></span>` +
            `<button type="button" class="sun-pair-cancel" data-pair-cancel="${esc(p.id)}">取消</button></label>`).join('');
        }
      }
    }
    setText(pairMsg, sun.pairingMessage || '');
    if (pinBtn) pinBtn.disabled = !sun.configConnected || !!sun.pairingBusy;
    if (pinInput) pinInput.disabled = !sun.configConnected || !!sun.pairingBusy;
    const pWarn = $('#sunshinePairWarning');
    if (pWarn) {
      const dup = sun.duplicatePairingRecordCount || 0;
      const dupGroups = sun.duplicatePairingGroupCount || 0;
      pWarn.classList.toggle('hidden', dup <= 0);
      if (dup > 0) setText($('#sunshinePairWarningText'), `检测到 ${dupGroups} 组重复证书（${dup} 条记录），会导致控制端 401。`);
      const repairBtn = pWarn.querySelector('[data-cmd="sunshineRepairPairings"]');
      if (repairBtn) repairBtn.disabled = !!sun.pairingBusy || !!sun.configBusy;
    }
  }

  // ------------------------------------------------------------------
  //  Clock tick
  // ------------------------------------------------------------------
  setInterval(() => {
    if (!state || !state.streaming) return;
    const clock = $('#heroClock');
    if (!clock) return;
    const elapsed = clockBase + Math.floor((Date.now() - clockAt) / 1000);
    clock.textContent = fmtDuration(elapsed);
  }, 500);

  // ------------------------------------------------------------------
  //  Commands from the UI
  // ------------------------------------------------------------------
  document.addEventListener('click', (e) => {
    const avBtn = e.target.closest('[data-av-preset]');
    if (avBtn) {
      if (!state || !state.config) return;
      const preset = AV_PRESETS[avBtn.dataset.avPreset];
      if (!preset) return;
      if (preview) {
        Object.assign(state.config, preset);
        applyState(state);
      } else {
        send('setAutoScreenOff', preset.autoScreenOff);
        send('setAudioMode', preset.audioMode);
      }
      return;
    }

    const t = e.target.closest('[data-toggle]');
    if (t) {
      e.preventDefault();
      if (!state) return;
      const name = t.dataset.toggle;
      const cfg = state.config || (state.config = {});
      const cmdMap = {
        autoScreenOff: 'setAutoScreenOff',
        ddcFallback: 'setDdcFallback',
        autoStart: 'setAutoStart',
        startMinimized: 'setStartMinimized',
        minimizeToTray: 'setMinimizeToTray',
        notifications: 'setNotifications',
        screenKeyboardAuto: 'setScreenKeyboardAuto',
        lockOnStreamEnd: 'setLockOnStreamEnd',
        resolutionSwitch: 'setResolutionSwitch',
        steamBigPicture: 'setSteamBigPicture',
      };
      const cmd = cmdMap[name];
      if (!cmd) return;
      const newVal = !cfg[name];
      if (preview) { cfg[name] = newVal; applyState(state); }
      else send(cmd, newVal);
      return;
    }

    const jump = e.target.closest('[data-page-jump]');
    if (jump) {
      goPage(jump.dataset.pageJump);
      return;
    }

    const c = e.target.closest('[data-cmd]');
    if (!c || c.disabled) return;
    const cmd = c.dataset.cmd;
    const val = c.dataset.value;

    switch (cmd) {
      case 'setAudioMode':
      case 'setScreenMethod':
        if (preview) { state.config[cmd === 'setAudioMode' ? 'audioMode' : 'screenMethod'] = val; applyState(state); }
        else send(cmd, val);
        break;
      case 'setScreenKeyboardMode':
        if (preview) { state.config.screenKeyboardMode = val; state.config.screenKeyboardAuto = val !== 'off'; applyState(state); }
        else send(cmd, val);
        break;
      case 'setUiTheme':
        if (preview) { state.config.uiTheme = val; applyState(state); }
        else send(cmd, val);
        break;
      case 'wakeScreen':
      case 'testScreenOff':
      case 'refreshDevices':
      case 'clearActivity':
      case 'openSunshineFolder':
      case 'openConfigFolder':
      case 'openLocalFolder':
      case 'openLogFile':
      case 'openAuthor':
      case 'sunshineRefresh':
      case 'sunshineInstallMsi':
      case 'sunshineInstallWinget':
      case 'openSunshineWeb':
      case 'endStream':
      case 'sunshineServiceRestart':
      case 'sunshineServiceStop':
      case 'sunshineServiceStart':
      case 'downloadMoonlightPc':
      case 'downloadMoonlightPcPortable':
      case 'downloadMoonlightAndroid':
      case 'openMoonlightAndroidPlay':
      case 'openMoonlightIos':
      case 'quit':
      case 'window.minimize':
      case 'window.maximize':
      case 'window.close':
      case 'toggleKeyboard':
        if (!preview) send(cmd);
        break;
      case 'sunshineConfigLogin': {
        if (preview) {
          if (state && state.sunshine) { state.sunshine.configConnected = true; state.sunshine.configMessage = '（预览）已连接 Sunshine'; applyState(state); }
          break;
        }
        const username = ($('#sunshineUser') && $('#sunshineUser').value || '').trim();
        const password = ($('#sunshinePass') && $('#sunshinePass').value) || '';
        if (!username || !password) {
          setText($('#sunshineConfigMsg'), '请输入 Sunshine Web UI 的管理员用户名和密码');
          break;
        }
        send(cmd, { username, password });
        break;
      }
      case 'sunshineConfigSave': {
        if (preview) break;
        const username = ($('#sunshineUser') && $('#sunshineUser').value || '').trim();
        const password = ($('#sunshinePass') && $('#sunshinePass').value) || '';
        if (!username || !password) {
          setText($('#sunshineConfigMsg'), '请先填写 Sunshine Web UI 账号密码');
          break;
        }
        const oldVals = (state && state.sunshine && state.sunshine.configValues) || {};
        const changes = {};
        let cleared = false;
        $$('.sun-field').forEach((el) => {
          const key = el.dataset.sunKey;
          if (!key) return;
          const oldVal = oldVals[key] === undefined || oldVals[key] === null ? '' : String(oldVals[key]);
          const newVal = el.value;
          if (newVal === oldVal) return;
          if (newVal === '') cleared = true;
          else changes[key] = newVal;
        });
        if (cleared) {
          setText($('#sunshineConfigMsg'), '空值不会被 Sunshine API 写入；请填回新值（要恢复默认请到官方 Web UI 清除）。');
          break;
        }
        if (!Object.keys(changes).length) {
          setText($('#sunshineConfigMsg'), '没有改动需要保存。');
          break;
        }
        send(cmd, { username, password, changes });
        break;
      }
      case 'sunshinePinSubmit': {
        if (preview) break;
        const pin = ($('#sunshinePin') && $('#sunshinePin').value || '').trim();
        const selected = document.querySelector('input[name="sunPairing"]:checked');
        if (!selected) { setText($('#sunshinePairingMsg'), '请先选择一个待配对设备。'); break; }
        if (!/^\d{4}$/.test(pin)) { setText($('#sunshinePairingMsg'), '请输入 4 位数字 PIN。'); break; }
        window.__sunPairPauseUntil = Date.now() + 4500;
        send(cmd, { pairingId: selected.value, pin });
        break;
      }
      case 'sunshineRepairPairings':
        if (!preview) { window.__sunPairPauseUntil = Date.now() + 8000; send(cmd); }
        break;
      case 'gotoSunshinePage':
        goPage('sunshine');
        break;
      default:
        break;
    }
  });

  document.addEventListener('change', (e) => {
    const el = e.target;
    if (!el || !el.matches) return;
    if (el.matches('.js-pc-device')) {
      if (preview) { if (state) { state.config.pcDeviceId = el.value; applyState(state); } }
      else send('setPcDevice', el.value);
    } else if (el.matches('.js-helper-device')) {
      if (preview) { if (state) { state.config.helperCaptureDeviceId = el.value; applyState(state); } }
      else send('setHelperDevice', el.value);
    } else if (el.matches('.js-resolution-select')) {
      if (preview) { if (state) { state.config.streamResolution = el.value; applyState(state); } }
      else send('setStreamResolution', el.value);
    } else if (el.matches('.js-mic-pc-device, .js-mic-device')) {
      if (preview) { if (state) { state.config.pcMicDeviceId = el.value; applyState(state); } }
      else send('setPcMicrophone', el.value);
    } else if (el.matches('.js-mic-stream-device')) {
      if (preview) { if (state) { state.config.streamMicDeviceId = el.value; applyState(state); } }
      else send('setStreamMicrophone', el.value);
    } else if (el.matches('.js-keyboard-theme')) {
      if (preview) { if (state) { state.config.keyboardTheme = el.value; applyState(state); } }
      else send('setKeyboardTheme', el.value);
    }
  });

  // ----- Sunshine top-right service menu
  const sunPillEl = $('#sunPill'), sunMenuEl = $('#sunMenu');
  if (sunPillEl && sunMenuEl) {
    sunPillEl.addEventListener('click', (e) => { e.stopPropagation(); sunMenuEl.classList.toggle('hidden'); });
    sunMenuEl.addEventListener('click', (e) => { if (e.target.closest('[data-cmd]')) sunMenuEl.classList.add('hidden'); });
    document.addEventListener('click', (e) => {
      if (sunMenuEl.classList.contains('hidden')) return;
      if (!sunMenuEl.contains(e.target) && !sunPillEl.contains(e.target)) sunMenuEl.classList.add('hidden');
    });
    document.addEventListener('keydown', (e) => { if (e.key === 'Escape') sunMenuEl.classList.add('hidden'); });
  }

  // ----- Sunshine: remember credentials, pairing selection/cancel, copy password
  document.addEventListener('change', (e) => {
    const el = e.target;
    if (!el || !el.matches) return;
    if (el.id === 'sunshineRemember') {
      if (preview) { if (state && state.sunshine) { state.sunshine.rememberCredentials = el.checked; applyState(state); } }
      else send('sunshineRemember', el.checked);
    } else if (el.matches('input[name="sunPairing"]')) {
      sunSelectedPairingId = el.value;
      $$('.sun-pair-option').forEach((n) => n.classList.toggle('sel', n.querySelector('input') && n.querySelector('input').value === el.value));
    }
  });
  document.addEventListener('click', (e) => {
    const target = e.target && e.target.closest ? e.target : null;
    if (!target) return;
    const cancel = target.closest('[data-pair-cancel]');
    if (cancel) {
      e.preventDefault();
      e.stopPropagation();
      if (preview) return;
      window.__sunPairPauseUntil = Date.now() + 2500;
      send('sunshinePinCancel', cancel.dataset.pairCancel);
      return;
    }
    const copy = target.closest('.sun-copy');
    if (copy) {
      const text = copy.getAttribute('data-copy') || '';
      if (navigator.clipboard && navigator.clipboard.writeText) navigator.clipboard.writeText(text).then(() => showToast('已复制', 'success')).catch(() => {});
    }
  });
  const sunshinePinInput = $('#sunshinePin');
  if (sunshinePinInput) sunshinePinInput.addEventListener('input', () => {
    sunshinePinInput.value = sunshinePinInput.value.replace(/\D/g, '').slice(0, 4);
  });
  setInterval(() => {
    if (preview) return;
    if (currentPage !== 'sunshine') return;
    if (!state || !state.sunshine || !state.sunshine.configConnected) return;
    if (state.sunshine.pairingBusy || state.sunshine.configBusy) return;
    if (window.__sunPairPauseUntil && Date.now() < window.__sunPairPauseUntil) return;
    send('sunshinePinRefresh');
  }, 2000);

  // ----- performance visibility checkboxes / picker
  document.addEventListener('change', (e) => {
    const el = e.target;
    if (!el || !el.matches || !el.matches('.perf-check')) return;
    const checked = $$('.perf-check').filter((c) => c.checked).map((c) => c.value);
    let val;
    if (checked.length === PERF_META.length) val = '';
    else if (checked.length === 0) val = 'none';
    else val = PERF_META.filter((m) => checked.includes(m.id)).map((m) => m.id).join(',');
    if (preview) { if (state) { state.config.perfVisible = val; applyState(state); } }
    else send('setPerfVisible', val);
  });

  const perfPickerBtn = $('#btnPerfPicker');
  if (perfPickerBtn) perfPickerBtn.addEventListener('click', () => {
    const p = $('#perfPicker'); if (p) p.classList.toggle('hidden');
  });
  const perfCloseBtn = $('#btnPerfClose');
  if (perfCloseBtn) perfCloseBtn.addEventListener('click', () => {
    const p = $('#perfPicker'); if (p) p.classList.add('hidden');
  });
  const perfAllBtn = $('#btnPerfAll');
  if (perfAllBtn) perfAllBtn.addEventListener('click', () => {
    if (preview) { if (state) { state.config.perfVisible = ''; applyState(state); } }
    else send('setPerfVisible', '');
  });

  // ------------------------------------------------------------------
  //  Window chrome: drag, double-click maximize, edge resizing
  // ------------------------------------------------------------------
  const top = $('.top');
  if (top) {
    top.addEventListener('mousedown', (e) => {
      if (preview || e.button !== 0) return;
      if (e.target.closest('button, select, a, input')) return;
      send('window.drag');
    });
    top.addEventListener('dblclick', (e) => {
      if (preview || e.target.closest('button, select, a, input')) return;
      send('window.maximize');
    });
  }

  function edgeDir(e) {
    return ''; // window is fixed at 1600×1000; edge resizing is disabled
    const m = 5;
    const x = e.clientX, y = e.clientY;
    const w = window.innerWidth, h = window.innerHeight;
    const l = x <= m, r = x >= w - m, t = y <= m, b = y >= h - m;
    if (t && l) return 'topleft';
    if (t && r) return 'topright';
    if (b && l) return 'bottomleft';
    if (b && r) return 'bottomright';
    if (l) return 'left';
    if (r) return 'right';
    if (t) return 'top';
    if (b) return 'bottom';
    return '';
  }
  const CURSORS = {
    left: 'ew-resize', right: 'ew-resize', top: 'ns-resize', bottom: 'ns-resize',
    topleft: 'nwse-resize', topright: 'nesw-resize', bottomleft: 'nesw-resize', bottomright: 'nwse-resize',
  };
  if (!preview) {
    document.addEventListener('mousemove', (e) => {
      const d = edgeDir(e);
      document.documentElement.style.cursor = d ? CURSORS[d] : '';
    });
    document.addEventListener('mousedown', (e) => {
      if (e.button !== 0) return;
      const d = edgeDir(e);
      if (d) {
        e.preventDefault();
        e.stopPropagation();
        send('window.resize', d);
      }
    }, true);
  }

  // ------------------------------------------------------------------
  //  Preview mode (open index.html directly in a browser to preview)
  // ------------------------------------------------------------------
  const HP_ID = '{0.0.0.00000000}.{35356d24-44ac-46ec-82cc-50f88b8442ff}';
  const SPK_ID = '{0.0.0.00000000}.{c49ccea4-ae1f-40e8-93e0-90fc688cc062}';
  const MIC_ID = '{0.0.1.00000000}.{07092aa7-bdcc-41c6-a4ee-f90bc14e095c}';
  const STREAM_MIC_ID = '{0.0.1.00000000}.{02f4a921-cf9a-49a4-9849-aafef313a4d6}';

  function buildMockState(streaming) {
    return {
      streaming,
      elapsedSeconds: streaming ? 1458 : 0,
      lastDurationSeconds: streaming ? 0 : 1458,
      sunshineRunning: true,
      logOk: true,
      logPath: 'C:\\Program Files\\Sunshine\\config\\sunshine.log',
      config: {
        audioMode: 'both', pcDeviceId: HP_ID, helperCaptureDeviceId: '',
        autoScreenOff: false, screenMethod: 'ddc', ddcFallback: true,
        minimizeToTray: true, startMinimized: false, autoStart: false, notifications: true,
        sunshineLogPath: '',
        screenKeyboardAuto: false, screenKeyboardMode: 'auto', perfVisible: '',
        lockOnStreamEnd: false, resolutionSwitch: false,
        streamResolution: '1920x1080', steamBigPicture: false,
        pcMicDeviceId: MIC_ID, streamMicDeviceId: STREAM_MIC_ID,
        keyboardTheme: 'white',
        uiTheme: 'pink',
      },
      devices: [
        { id: HP_ID, name: '耳机 (Feaulle SHINE)', isDefault: true },
        { id: SPK_ID, name: '扬声器 (HECATE G1500 BAR)', isDefault: false },
      ],
      pcDeviceName: '耳机 (Feaulle SHINE)',
      helperDeviceName: '扬声器 (HECATE G1500 BAR)',
      helperDeviceId: SPK_ID,
      appliedAudioMode: streaming ? 'both' : '',
      appliedScreenOff: streaming,
      appliedScreenMethod: streaming ? 'ddc' : '',
      appliedScreenCount: streaming ? 2 : 0,
      monitorCount: 2,
      ddcSupported: 2,
      resolutions: ['2560x1440', '2048x1152', '1920x1080', '1600x900', '1280x720', '1024x768'],
      currentResolution: '2560 × 1440',
      performance: streaming ? {
        resolution: '2560 × 1440', codec: 'HEVC (H.265)', encoder: 'NVIDIA NvEnc', frameRate: '180 fps',
        audioBitrate: '512 kbps', audioFormat: 'Opus · 48 kHz · 2 声道',
        refreshRate: '179.999 Hz', traffic: '1.28 GB', throughput: '18.6 Mbps',
        networkStatus: '已连接',
      } : {
        resolution: '—', codec: '—', encoder: '—', frameRate: '—', audioBitrate: '—',
        audioFormat: '—', refreshRate: '—', traffic: '—', throughput: '—',
        networkStatus: '未串流',
      },
      sunshine: {
        installed: true, installedVersion: '2026.914.233613', serviceRunning: true, serviceStatus: 'RUNNING',
        installLocation: 'C:\\Program Files\\Sunshine', latestVersion: '2026.914.233613',
        latestMsiName: 'Sunshine-Windows-AMD64-installer.msi', latestMsiSize: 33710080, latestKnown: true,
        wingetAvailable: true, wingetVersion: 'v1.30.320', busy: false, deployMessage: '', downloadPercent: 0,
        configConnected: true, configBusy: false,
        configMessage: '已连接 Sunshine',
        configValues: {
          sunshine_name: 'My-PC', encoder: 'nvenc', capture: '', output_name: '', audio_sink: '', port: '47989',
          address_family: 'ipv4', origin_web_ui_allowed: 'lan', system_tray: 'enabled', upnp: 'disabled',
        },
        fieldOptions: { output_name: [], audio_sink: [] },
        rememberCredentials: true, savedUsername: '', savedPassword: '',
        pairings: [{ id: '0123456789abcdef0123456789abcdef', name: 'Moonlight · 客厅电视', address: '192.168.1.23' }],
        pairingBusy: false, pairingMessage: '发现 1 个待配对请求。', generatedUsername: '', generatedPassword: '',
        duplicatePairingRecordCount: 0, duplicatePairingGroupCount: 0,
      },
      microphones: [
        { id: MIC_ID, name: '麦克风 (Feaulle SHINE)', isDefault: true },
        { id: '{0.0.1.00000000}.{bc7aadb3-fcfb-49d5-b96b-b136b9bad613}', name: '麦克风 (HECATE G1500 BAR)', isDefault: false },
        { id: '{0.0.1.00000000}.{02f4a921-cf9a-49a4-9849-aafef313a4d6}', name: '麦克风 (PicoStreamingMicrophone)', isDefault: false },
      ],
      keyboardVisible: false,
      activity: [
        { time: '02:24:18', text: '音频 · 同时输出（耳机 (Feaulle SHINE)）' },
        { time: '02:24:17', text: '息屏 · 已通过 DDC/CI 关闭 2 台显示器' },
        { time: '02:24:17', text: '检测到串流开始' },
        { time: '02:10:42', text: '串流结束 · 已恢复音频并唤醒显示器' },
      ],
      version: '0.1.6',
      notice: '',
      testing: false,
      currentDefaultId: HP_ID,
    };
  }

  function initPreview() {
    const params = new URLSearchParams(location.search);
    const streaming = params.get('state') !== 'idle';
    const mock = buildMockState(streaming);
    const qUiTheme = params.get('theme');
    if (qUiTheme === 'white' || qUiTheme === 'pink' || qUiTheme === 'black' || qUiTheme === 'warm' || qUiTheme === 'forest') mock.config.uiTheme = qUiTheme;
    if (params.get('installed') === '0') {
      mock.sunshine.installed = false;
      mock.sunshine.installedVersion = '';
      mock.sunshine.serviceRunning = false;
      mock.sunshine.serviceStatus = '未安装';
      mock.sunshine.latestKnown = true;
      mock.sunshine.configConnected = false;
      mock.sunshine.configValues = {};
      mock.sunshine.generatedUsername = '';
      mock.sunshine.generatedPassword = '';
      mock.sunshine.rememberCredentials = false;
      mock.sunshine.savedUsername = '';
      mock.sunshine.savedPassword = '';
      mock.sunshine.pairings = [];
      mock.sunshineRunning = false;
      mock.logOk = false;
    }
    applyState(mock);
    const page = params.get('page');
    if (page) goPage(page);
    document.documentElement.classList.add('preview');
  }

  // boot
  if (preview) initPreview();
  else send('hello');
})();
