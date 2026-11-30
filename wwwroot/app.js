(() => {
  'use strict';

  const $ = (id) => document.getElementById(id);
  const params = new URLSearchParams(location.search);
  const storedToken = localStorage.getItem('controlhub.token') || '';
  let token = params.get('t') || storedToken;

  // 按钮/模块间距：每页可单独设行距、列距，缺省 9px
  const clampGap = (v) => Math.max(0, Math.min(60, v == null || v === '' ? 9 : +v));

  if (params.get('t')) localStorage.setItem('controlhub.token', params.get('t'));

  const state = {
    cfg: null,
    pages: [],
    current: '',
    auto: true,
    activeApp: '',
    connected: false,
    helloOnce: false,
    stats: null
  };

  let ws = null;
  let retry = 0;
  let toastTimer = 0;
  let bgLum = -1;          // 当前页面背景图的平均亮度，-1 表示未知
  let bgUrl = '';

  // ---------------- 工具 ----------------

  function api(path, opts) {
    const sep = path.includes('?') ? '&' : '?';
    const url = token ? `${path}${sep}t=${encodeURIComponent(token)}` : path;
    const o = Object.assign({ headers: {} }, opts || {});
    if (token) o.headers['X-Token'] = token;
    return fetch(url, o);
  }

  function hexToRgb(hex) {
    if (!hex) return null;
    let h = String(hex).trim().replace('#', '');
    if (h.length === 3) h = h[0] + h[0] + h[1] + h[1] + h[2] + h[2];
    if (!/^[0-9a-fA-F]{6}$/.test(h)) return null;
    return [parseInt(h.slice(0, 2), 16), parseInt(h.slice(2, 4), 16), parseInt(h.slice(4, 6), 16)];
  }

  function relLum(rgb) {
    const f = (v) => { v /= 255; return v <= 0.03928 ? v / 12.92 : Math.pow((v + 0.055) / 1.055, 2.4); };
    return 0.2126 * f(rgb[0]) + 0.7152 * f(rgb[1]) + 0.0722 * f(rgb[2]);
  }

  const BLACK = '#0b0f14';
  const WHITE = '#ffffff';

  // 文字颜色：按按钮“下面”的底色在黑/白之间二选一
  function textColorOn(hex, fallbackWhite) {
    const rgb = hexToRgb(hex);
    if (!rgb) return fallbackWhite ? WHITE : BLACK;
    return relLum(rgb) > 0.42 ? BLACK : WHITE;
  }

  function toast(msg, level) {
    const el = $('toast');
    el.textContent = msg;
    el.className = 'toast show ' + (level || '');
    clearTimeout(toastTimer);
    toastTimer = setTimeout(() => { el.className = 'toast ' + (level || ''); }, 2200);
  }

  function vibrate(ms) {
    try { navigator.vibrate && navigator.vibrate(ms || 10); } catch { }
  }

  // ---------------- 背景 ----------------

  // 这一页的毛玻璃设置：每页没写就跟随全局
  // alpha  = 颜色的透明度（0=实心，100=完全透明，只剩模糊）
  // blur   = 模糊程度（0=完全不模糊，能看清背景图；100=最糊）
  function glassFor(page) {
    const cfg = state.cfg || {};
    const on = page && page.glass != null ? !!page.glass : !!cfg.glass;

    const pick = (p, g, dflt) => {
      const v = p != null ? p : (g != null ? g : dflt);
      return Math.max(0, Math.min(100, +v || 0));
    };
    // 老配置只有 glassOpacity 一个值：同时当成颜色透明度和模糊程度
    const legacy = (page && page.glassOpacity != null) ? page.glassOpacity
      : (cfg.glassOpacity != null ? cfg.glassOpacity : null);
    const alpha = pick(page && page.glassAlpha, cfg.glassAlpha, legacy != null ? legacy : 60);
    const blur = pick(page && page.glassBlur, cfg.glassBlur, legacy != null ? legacy : 50);

    return { on, alpha, blur };
  }

  function applyBackground() {
    const page = currentPage();
    const url = (page && page.background) || (state.cfg && state.cfg.background) || '';

    const g = glassFor(page);
    state.glass = g;
    document.body.classList.toggle('glass', g.on);
    document.body.classList.toggle('noblur', g.blur === 0);
    // 颜色透明度：100 表示按钮填色全透明，0 表示实心
    document.body.style.setProperty('--galpha', (100 - g.alpha) + '%');
    // 网格外侧/缝隙那层玻璃用同一个 --galpha（见 style.css），保证和按钮永远一致
    // 模糊程度：0 → 0px（背景图原样透出），100 → 30px
    document.body.style.setProperty('--gblur', (g.blur * 0.3).toFixed(1) + 'px');
    // 不模糊时就不要额外提高饱和度了，否则背景颜色会被染色
    document.body.style.setProperty('--gsat', g.blur === 0 ? '1' : '1.45');
    // 网格外侧与按钮缝隙那层玻璃用什么颜色：固定中性深色。
    // 这里绝不能取按钮色 —— 那层铺满整页，按钮色会被涂到缝隙和背景图上（看起来像颜色溢出）。
    document.body.style.setProperty('--gbase', '#141a22');
    // 按钮 / 状态条顶部高光的范围：没设就是全局默认 3px 的柔光
    const hl = page && page.highlight > 0 ? Math.min(40, Math.round(page.highlight)) : 3;
    document.body.style.setProperty('--hl', hl + 'px');
    // 高光强度（白色不透明度）：没设就是全局默认 35%，0 = 完全不要高光
    const hla = page && page.highlightAlpha != null
      ? Math.max(0, Math.min(100, Math.round(page.highlightAlpha))) : 35;
    document.body.style.setProperty('--hla', (hla / 100).toFixed(2));

    if (url === bgUrl) { applyTextColors(); return; }
    bgUrl = url;
    bgLum = -1;
    const bg = $('bg');
    if (!url) {
      bg.style.backgroundImage = 'none';
      document.body.classList.remove('has-bg');
      applyTextColors();
      return;
    }
    bg.style.backgroundImage = `url("${url}")`;
    document.body.classList.add('has-bg');
    measureBackground(url);
  }

  // 手机壳（Android）里每次连上电脑都报一次电量：低于阈值时让电脑弹通知
  function reportBattery() {
    const nat = window.ControlHubNative;
    if (!nat) return;
    try {
      const level = Number(nat.batteryLevel());
      const th = nat.batteryThreshold ? Number(nat.batteryThreshold()) : 30;
      const charging = nat.batteryCharging ? !!nat.batteryCharging() : false;
      if (level >= 0) {
        send({ type: 'phoneBattery', level, threshold: th, charging });
        dbg('battery: level=' + level + ' th=' + th + ' charging=' + charging);
      }
    } catch (e) { dbg('battery: ' + e.message); }
  }

  // 电量只在连上那一下报是查不出变化的（模拟电量、掉电都不会触发重连），
  // 所以每分钟查一次，变化了才发；回到前台也补查一次。
  let lastBatterySent = -999;
  function maybeReportBattery(force) {
    const nat = window.ControlHubNative;
    if (!nat) return;
    let level = -999;
    try { level = Number(nat.batteryLevel()); } catch { }
    if (!force && level === lastBatterySent) return;
    lastBatterySent = level;
    reportBattery();
  }
  setInterval(() => {
    if (ws && ws.readyState === 1) maybeReportBattery(false);
  }, 60000);
  document.addEventListener('visibilitychange', () => {
    if (!document.hidden && ws && ws.readyState === 1) maybeReportBattery(true);
  });



  // 采样背景图平均亮度，供毛玻璃按钮判断黑白字
  function measureBackground(url) {
    const img = new Image();
    img.onload = () => {
      try {
        const c = document.createElement('canvas');
        c.width = c.height = 16;
        const ctx = c.getContext('2d');
        ctx.drawImage(img, 0, 0, 16, 16);
        const d = ctx.getImageData(0, 0, 16, 16).data;
        let r = 0, g = 0, b = 0, n = 0;
        for (let i = 0; i < d.length; i += 4) { r += d[i]; g += d[i + 1]; b += d[i + 2]; n++; }
        bgLum = relLum([r / n, g / n, b / n]);
      } catch { bgLum = -1; }
      applyTextColors();
    };
    img.onerror = () => { bgLum = -1; applyTextColors(); };
    img.src = url;
  }

  function applyTextColors() {
    const glass = document.body.classList.contains('glass');
    document.querySelectorAll('#grid .tile:not(.empty)').forEach((el) => {
      const own = el.dataset.color || '#1b2530';
      let fg;
      if (glass) {
        // 毛玻璃：按钮本色被背景稀释，按背景图亮度决定黑白
        if (bgLum >= 0) fg = bgLum > 0.45 ? BLACK : WHITE;
        else fg = textColorOn(own, false);
      } else {
        fg = textColorOn(own, false);
      }
      el.style.setProperty('--fg', fg);
    });

    // 状态模块：面板色固定是深色板，毛玻璃时会被背景稀释，
    // 所以按“深色板以 (100-alpha)% 盖在背景上”的合成亮度来判断黑白，规则和按钮一致
    const g = state.glass || { alpha: 60 };
    const panelLum = relLum([20, 30, 42]);
    document.querySelectorAll('#grid .widget').forEach((el) => {
      let fg = WHITE;
      if (glass && bgLum >= 0) {
        const a = (100 - g.alpha) / 100;          // 面板自身的不透明度
        const l = a * panelLum + (1 - a) * bgLum; // 合成后的亮度
        fg = l > 0.45 ? BLACK : WHITE;
      }
      el.style.setProperty('--wfg', fg);
    });

    // 页签与右下角状态胶囊也按按钮的规则来决定黑/白字
    document.querySelectorAll('#tabs .tab, footer .pill').forEach((el) => {
      const own = el.dataset.color || '#141a22';
      const fg = (glass && bgLum >= 0)
        ? (bgLum > 0.45 ? BLACK : WHITE)
        : textColorOn(own, false);
      el.style.setProperty('--fg', fg);
    });
  }

  // ---------------- 渲染 ----------------

  const pageById = (id) => state.pages.find((p) => p.id === id) || state.pages[0] || null;
  const currentPage = () => pageById(state.current);

  function render() {
    const page = currentPage();
    applyBackground();

    $('grid').style.display = 'grid';
    $('status').classList.add('hidden');
    $('status').style.display = 'none';

    // 顶栏已经去掉，页名只留在页签上；这里仍更新 #pageName（如果哪天放回来）
    const pn = document.getElementById('pageName');
    if (pn) pn.textContent = page ? page.name : '没有页面';
    $('appLine').textContent = state.activeApp
      ? state.activeApp
      : (state.connected ? '未检测到前台' : '正在连接…');

    const grid = $('grid');
    grid.innerHTML = '';

    if (!page) {
      $('appLine').textContent = '请在电脑端管理页面添加按钮';
      grid.style.gridTemplateColumns = '1fr';
      grid.style.gridTemplateRows = '1fr';
      renderTabs();
      return;
    }

    const rows = Math.max(1, page.rows | 0);
    const cols = Math.max(1, page.cols | 0);
    grid.style.gridTemplateColumns = `repeat(${cols}, minmax(0, 1fr))`;
    grid.style.gridTemplateRows = `repeat(${rows}, minmax(0, 1fr))`;
    grid.style.gap = `${clampGap(page.rowGap)}px ${clampGap(page.colGap)}px`;
    grid.classList.toggle('layout-left', page.layout === 'left');

    const occupied = new Set();
    const mark = (r, c, rs, cs) => {
      for (let i = 0; i < rs; i++)
        for (let k = 0; k < cs; k++) occupied.add(`${r + i},${c + k}`);
    };

    // 1) 按钮
    const buttons = Array.isArray(page.buttons) ? page.buttons : [];
    for (const b of buttons) {
      const r = Math.max(0, Math.min(b.row | 0, rows - 1));
      const c = Math.max(0, Math.min(b.col | 0, cols - 1));
      const rs = Math.max(1, Math.min(b.rowSpan || 1, rows - r));
      const cs = Math.max(1, Math.min(b.colSpan || 1, cols - c));
      mark(r, c, rs, cs);
      grid.appendChild(makeTile(b, r, c, rs, cs, page));
    }

    // 2) 状态模块（和按钮共用一张网格）
    const widgets = Array.isArray(page.widgets) ? page.widgets : [];
    const stats = state.stats || {};
    const now = new Date();
    for (const w of widgets) {
      const r = Math.max(0, Math.min(w.row | 0, rows - 1));
      const c = Math.max(0, Math.min(w.col | 0, cols - 1));
      const rs = Math.max(1, Math.min(w.rowSpan || 1, rows - r));
      const cs = Math.max(1, Math.min(w.colSpan || 1, cols - c));
      mark(r, c, rs, cs);

      const el = document.createElement('div');
      el.className = 'widget k-' + (w.kind || 'label');
      el.dataset.wid = w.id || '';
      el.style.gridRow = `${r + 1} / span ${rs}`;
      el.style.gridColumn = `${c + 1} / span ${cs}`;
      if (w.color) el.style.setProperty('--wc', w.color);
      // 状态条底色：跟随本页按钮颜色（可用模块里的开关关掉）
      const wBg = pickColor(w.color, page, w.usePageColor);
      if (wBg) el.style.setProperty('--wbgc', wBg);
      const al = alignStyle(w.align);
      if (al) el.setAttribute('style', (el.getAttribute('style') || '') + al);
      el.innerHTML = widgetHtml(w, stats, now, page);
      // 拖动条直接挂在元素自己身上：不依赖 #grid 的委托（之前手机上出现
      // 「整块按下去没反应」，委托链上任何一个环节改行为都会让它失效）。
      if (w.kind === 'slider') {
        el.addEventListener('pointerdown', (ev) => {
          if (sliderDrag) return;
          ev.stopPropagation();
          startSlider(el, ev);
        });
      }
      grid.appendChild(el);
    }

    // 3) 空位不画任何东西——直接露出背景图

    applyTextColors();
    requestAnimationFrame(sizeWidgets);
    renderTabs();
  }

  // 只更新模块里的数字，不重建 DOM（避免打断正在按的按钮）
  let lastStatsAt = 0;

  function updateWidgets() {
    const page = currentPage();
    if (!page) return;
    const widgets = Array.isArray(page.widgets) ? page.widgets : [];
    if (!widgets.length) return;
    const grid = $('grid');
    const stats = state.stats || {};
    const now = new Date();
    for (const w of widgets) {
      if (!w.id) continue;
      const el = grid.querySelector(`.widget[data-wid="${w.id}"]`);
      if (!el) continue;
      // 拖动条就地更新数值，不重建 DOM，免得手指拖到一半被换掉
      if (w.kind === 'slider') { updateSlider(el, w, stats); continue; }
      // 歌词模块：内容没变就不重建，否则滚动动画会每秒被打回开头
      if (w.kind === 'lyric') {
        const sig = [stats.mediaTitle, stats.mediaArtist, stats.mediaHasLyrics, stats.mediaLyric, stats.mediaLyricTrans].join('|');
        if (el.dataset.sig !== sig) {
          el.dataset.sig = sig;
          el.innerHTML = widgetHtml(w, stats, now, page);
          applyMarquee(el, true);
        } else {
          applyMarquee(el);
        }
        continue;
      }
      el.innerHTML = widgetHtml(w, stats, now, page);
    }
    sizeWidgets();
  }

  // 歌词一行放不下时，让它慢慢向左滚动（复制一份做无缝循环）
  // force: 内容刚重建时强制重启动画
  function applyMarquee(el, force) {
    const box = el.querySelector('.wll');
    const track = box && box.querySelector('.wllt');
    if (!box || !track) return;
    if (!force && box._anim && box._anim.playState === 'running') return;
    if (box._anim) { box._anim.cancel(); box._anim = null; }
    box.classList.remove('run');
    const first = track.firstElementChild;
    if (!first) return;
    const avail = box.clientWidth;
    const one = first.getBoundingClientRect().width;
    if (!avail || !one || one <= avail - 1) return;
    const gap = parseFloat(getComputedStyle(track).columnGap || getComputedStyle(track).gap) || 24;
    const shift = one + gap;
    box.classList.add('run');
    // 60px/秒；两端各停 1 秒（用 WAAPI 才能精确插入停顿）
    const moveMs = Math.min(30000, Math.max(4000, shift / 60 * 1000));
    const pause = 1000;
    const total = moveMs + pause * 2;
    box._anim = track.animate([
      { transform: 'translateX(0px)', offset: 0 },
      { transform: 'translateX(0px)', offset: pause / total },
      { transform: `translateX(${-shift.toFixed(1)}px)`, offset: (pause + moveMs) / total },
      { transform: `translateX(${-shift.toFixed(1)}px)`, offset: 1 }
    ], { duration: total, iterations: Infinity, easing: 'linear' });
  }

  // 颜色取舍：
  //   usePage === true  → 一律用本页「按钮颜色」（自己有颜色也不用）
  //   usePage === false → 不用本页颜色，只用自身颜色
  //   留空（undefined） → 自动：自己有颜色就用自己的，没有才用本页按钮颜色
  function pickColor(own, page, usePage) {
    const pageC = (page && page.buttonColor) || '';
    if (usePage === true) return pageC || own || '';
    if (usePage === false) return own || '';
    return own || pageC || '';
  }

  function makeTile(b, row, col, rowSpan, colSpan, page) {
    const el = document.createElement('div');
    const tileColor = pickColor(b.color, page, b.usePageColor) || '#1b2530';
    el.className = 'tile' + (b.transparent ? ' transp' : '');
    el.dataset.id = b.id;
    el.dataset.color = tileColor;
    el.style.gridRow = `${row + 1} / span ${rowSpan || 1}`;
    el.style.gridColumn = `${col + 1} / span ${colSpan || 1}`;
    el.style.setProperty('--c', tileColor);

    // 本页图标尺寸：设了就用固定像素，否则让 CSS 按屏幕自适应
    if (page && page.iconSize > 0) el.style.setProperty('--isz', page.iconSize + 'px');

    if (b.iconImage) {
      const box = document.createElement('div');
      box.className = 'ico';
      const img = document.createElement('img');
      img.src = b.iconImage;
      img.alt = '';
      img.draggable = false;
      // 图标文件不在了就退回文字/表情图标，别留一个破图
      img.onerror = () => {
        box.textContent = b.icon || '▢';
        img.remove();
      };
      box.appendChild(img);
      el.appendChild(box);
    } else if (b.icon) {
      const box = document.createElement('div');
      box.className = 'ico';
      box.textContent = b.icon;
      el.appendChild(box);
    }

    const lbl = document.createElement('div');
    lbl.className = 'lbl';
    lbl.textContent = b.label || '按钮';
    lbl.setAttribute('style', fontStyle(page, 'button', b.fonts, 'label'));
    el.appendChild(lbl);

    if (b.sub) {
      const s = document.createElement('div');
      s.className = 'sub';
      s.textContent = b.sub;
      s.setAttribute('style', fontStyle(page, 'button', b.fonts, 'sub'));
      el.appendChild(s);
    }

    return el;
  }

  function renderTabs() {
    const tabs = $('tabs');
    tabs.innerHTML = '';
    state.pages.forEach((p, i) => {
      const t = document.createElement('button');
      t.className = 'tab' + (p.id === state.current ? ' active' : '');
      t.dataset.id = p.id;
      t.dataset.index = String(i);
      // 页签当成按钮：颜色取这一页的默认按钮色（没设就用全局的按钮色，再没有就用深灰）
      const tabColor = p.buttonColor || (state.cfg && state.cfg.buttonColor) || '#1b2530';
      t.dataset.color = tabColor;
      t.style.setProperty('--c', tabColor);
      if (p.iconSize > 0) t.style.setProperty('--isz', p.iconSize + 'px');
      t.innerHTML = `${escapeHtml(p.name || ('页 ' + (i + 1)))}`;
      tabs.appendChild(t);
    });
    applyTextColors();
  }

  function escapeHtml(s) {
    return String(s).replace(/[&<>"']/g, (m) => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[m]));
  }

  // ---------------- 字体 ----------------

  // 每个模块里有哪几段文字可以单独设字体
  function fontRoles(kind) {
    switch (kind) {
      case 'clock': return [['value', '时间']];
      case 'date': return [['label', '标签'], ['value', '日期'], ['note', '星期']];
      case 'datetime': return [['value', '时间'], ['note', '日期 · 星期']];
      case 'app': return [['name', '应用名'], ['title', '窗口标题']];
      case 'slider': return [['label', '名称'], ['value', '数值']];
      case 'lyric': return [['name', '歌名'], ['value', '作者'], ['lyric', '歌词'], ['trans', '译文']];
      case 'label': return [['label', '文字']];
      default: return [['label', '标题'], ['value', '数值']];
    }
  }

  function cssFont(f) {
    if (!f) return '';
    let s = '';
    if (f.size) s += `font-size:${Number(f.size)}px;`;
    if (f.color) s += `color:${f.color};`;
    if (f.opacity != null && f.opacity !== '') s += `opacity:${Math.max(0, Math.min(100, Number(f.opacity))) / 100};`;
    if (f.bold) s += 'font-weight:700;';
    if (f.italic) s += 'font-style:italic;';
    return s;
  }

  // 本页全局字体（group = button / slider）打底，模块自己的字体覆盖同名项
  function fontStyle(page, group, itemFonts, role) {
    const grp = page && page.fonts && group ? page.fonts[group] : null;
    const base = grp && role ? grp[role] : null;
    const own = itemFonts ? itemFonts[role] : null;
    if (!base && !own) return '';
    const merged = {};
    for (const src of [base, own]) {
      if (!src) continue;
      for (const k of ['size', 'color', 'opacity', 'bold', 'italic']) {
        if (src[k] !== null && src[k] !== undefined && src[k] !== '') merged[k] = src[k];
      }
    }
    return cssFont(merged);
  }

  const ALIGN_V = { t: 'flex-start', m: 'center', b: 'flex-end' };
  const ALIGN_H = { l: 'flex-start', c: 'center', r: 'flex-end' };
  function alignStyle(a) {
    if (!a || a.length < 2) return '';
    // a = 水平 + 垂直，例如 rb = 右下
    const h = ALIGN_H[a[0]] || 'flex-start';
    const v = ALIGN_V[a[1]] || 'flex-start';
    return `justify-content:${v};align-items:${h};text-align:${a[0] === 'l' ? 'left' : a[0] === 'r' ? 'right' : 'center'};`;
  }


  // ---------------- 状态页 ----------------

  // ---------------- 状态页：按模块网格渲染 ----------------

  const WIDGET_NAMES = {
    clock: '时间', date: '日期', datetime: '时间日期', app: '前台应用', cpu: 'CPU', mem: '内存',
    gpu: 'GPU', cputemp: 'CPU 温度', gputemp: 'GPU 温度', fps: '帧率', hz: '刷新率', label: '文字',
    slider: '拖动条', lyric: '正在播放'
  };

  // 用实测尺寸给每个模块定字号（容器查询在某些布局下取值不稳）
  function sizeWidgets() {
    const box = $('grid');
    if (!box) return;
    for (const el of box.children) {
      if (!el.classList || !el.classList.contains('widget')) continue;
      const r = el.getBoundingClientRect();
      if (r.width < 1 || r.height < 1) continue;
      el.style.setProperty('--uw', r.width.toFixed(1) + 'px');
      el.style.setProperty('--uh', r.height.toFixed(1) + 'px');
    }
  }

  window.addEventListener('resize', () => setTimeout(() => {
    sizeWidgets();
    // 宽度变了要重新量一次，决定还滚不滚
    const p = currentPage();
    if (p && Array.isArray(p.widgets)) {
      for (const w of p.widgets) {
        if (w.kind !== 'lyric') continue;
        const el = $('grid').querySelector(`.widget[data-wid="${w.id}"]`);
        if (el) applyMarquee(el, true);
      }
    }
  }, 120));

  // 兜底：WebSocket 静默断流时（手机休眠、路由器清空闲连接），服务端每秒推送就停了，
  // 界面会停在最后一帧、只有自己操作才动。超过 4 秒没收到 stats 就主动拉一次。
  async function pollStats() {
    try {
      const r = await api('/api/stats');
      if (!r.ok) return;
      state.stats = await r.json();
      lastStatsAt = Date.now();
      updateWidgets();
      // 能拿到 HTTP 说明网络是通的，但 WebSocket 已经悄悄断了（手机休眠后常见）→ 重连
      if (!ws || ws.readyState >= 2) { connecting = false; connect(); }
    } catch { }
  }
  setInterval(() => {
    if (document.hidden) return;
    if (Date.now() - lastStatsAt > 4000) pollStats();
  }, 3000);

  // 拖动条只更新数值（不重建 DOM）
  function updateSlider(el, w, s) {
    const target = w.target || 'volume';
    const isProg = target === 'progress';
    const dur = isProg ? (Number(s.mediaDurMs) || 0) : 0;
    const pos = isProg ? (Number(s.mediaPosMs) || 0) : 0;
    const ok = isProg ? dur > 0 : s.volume != null;
    const pct = isProg
      ? (ok ? Math.round(Math.min(100, Math.max(0, pos / dur * 100))) : 0)
      : (ok ? Math.round(s.volume) : 0);

    el.classList.toggle('disabled', !ok);
    // 手指正在这条上拖时先别抢；但拖动状态超过 10 秒还没结束（事件丢了/被系统收走）就不算数
    if (sliderDrag && sliderDrag.el === el) {
      if (Date.now() - (sliderDrag.t0 || 0) < 10000) return;
      sliderDrag = null;
      el.classList.remove('pressed');
    }

    const fill = el.querySelector('.wfill');
    if (fill) fill.style.setProperty('--pct', pct + '%');
    const sv = el.querySelector('.sv');
    if (sv) sv.textContent = isProg ? (ok ? fmtTime(pos) : '—') : (ok ? pct + '%' : '—');
    const lbl = el.querySelector('.wslbody .wl > span:first-child');
    if (lbl) lbl.textContent = isProg ? '播放进度' : '系统音量';
  }

  // 毫秒 → m:ss / h:mm:ss
  function fmtTime(ms) {
    const t = Math.max(0, Math.round((Number(ms) || 0) / 1000));
    const h = Math.floor(t / 3600), m = Math.floor((t % 3600) / 60), sec = t % 60;
    const p2 = (n) => String(n).padStart(2, '0');
    return h > 0 ? `${h}:${p2(m)}:${p2(sec)}` : `${m}:${p2(sec)}`;
  }

  function widgetName(w) {
    return w.title || WIDGET_NAMES[w.kind] || '';
  }

  function widgetHtml(w, s, now, page) {
    const hh = String(now.getHours()).padStart(2, '0');
    const mm = String(now.getMinutes()).padStart(2, '0');
    const fs = (role) => fontStyle(page, w.kind === 'slider' ? 'slider' : 'widget', w.fonts, role);
    const dateStr = `${now.getFullYear()}-${String(now.getMonth() + 1).padStart(2, '0')}-${String(now.getDate()).padStart(2, '0')}`;
    const week = '周' + '日一二三四五六'[now.getDay()];

    switch (w.kind) {
      case 'clock':
        return `<div class="wv" style="${fs('value')}">${hh}:${mm}</div>`;

      case 'date':
        return `<div class="wl" style="${fs('label')}">${escapeHtml(widgetName(w))}</div>
                <div class="wv" style="${fs('value')}">${dateStr}</div>
                <div class="wn" style="${fs('note')}">${week}</div>`;

      case 'datetime':
        return `<div class="wv" style="${fs('value')}">${hh}:${mm}</div>
                <div class="wn" style="${fs('note')}">${dateStr} · ${week}</div>`;

      case 'app': {
        const name = s.app || state.activeApp || '';
        return `<div class="wi">🖥️</div>
                <div class="wab"><b style="${fs('name')}">${escapeHtml(name || '未检测到')}</b>
                <i style="${fs('title')}">${escapeHtml(s.title || '当前前台窗口')}</i></div>`;
      }

      case 'cpu':
        // 右上角显示当前主频（GHz，两位小数）；读不到主频就不显示，别留个「— GHz」
        return gaugeHtml(w, s.cpu, '%', s.cpuClockMhz ? `${(s.cpuClockMhz / 1000).toFixed(2)} GHz` : '', fs);

      case 'mem':
        return gaugeHtml(w, s.memPct, '%',
          s.memTotalMb ? `${fmt(s.memUsedMb)} / ${fmt(s.memTotalMb)} MB` : '', fs);

      case 'gpu':
        // 显存按 GB 显示（两位小数）：4122 MB → 4.03 GB
        return gaugeHtml(w, s.gpu, '%',
          s.gpuMemUsedMb ? `${(s.gpuMemUsedMb / 1024).toFixed(2)} GB 显存` : '', fs);

      case 'cputemp':
        return gaugeHtml(w, s.cpuTemp, '°C', cpuTempNote(s), fs);

      case 'gputemp':
        return gaugeHtml(w, s.gpuTemp, '°C', '', fs);

      case 'fps':
        return `<div class="wl" style="${fs('label')}"><span>${escapeHtml(widgetName(w))}</span><span>${s.hz ? '刷新 ' + s.hz + ' Hz' : ''}</span></div>
                <div class="wv${s.fps == null ? ' none' : ''}" style="${fs('value')}">${s.fps == null ? '—' : Math.round(s.fps)}<small>FPS</small></div>`;

      case 'hz':
        return `<div class="wl" style="${fs('label')}">${escapeHtml(widgetName(w))}</div>
                <div class="wv${s.hz == null ? ' none' : ''}" style="${fs('value')}">${s.hz == null ? '—' : s.hz}<small>Hz</small></div>`;

      // 正在播放：有歌词就「歌名+作者 / 当前这句」，没歌词就只显示标题
      case 'lyric': {
        const title = (s.mediaTitle || '').trim();
        const artist = (s.mediaArtist || '').trim();
        const hasLyric = !!(s.mediaHasLyrics && s.mediaLyric);
        if (!title) {
          return `<div class="wlv"><div class="wlt" style="${fs('name')}">当前没有播放</div></div>`;
        }
        const head = `<div class="wlt" style="${fs('name')}">${escapeHtml(title)}</div>` +
          (artist ? `<div class="wla" style="${fs('value')}">${escapeHtml(artist)}</div>` : '');
        if (!hasLyric) return `<div class="wlv">${head}</div>`;
        // 同一句放两遍，超出宽度时用动画无缝循环滚动
        const line = escapeHtml(s.mediaLyric);
        const trans = (s.mediaLyricTrans || '').trim();
        const transHtml = trans
          ? `<div class="wlt2" style="${fs('trans')}">${escapeHtml(trans)}</div>`
          : '';
        return `<div class="wlv">${head}<div class="wll" style="${fs('lyric')}"><div class="wllt"><span>${line}</span><span aria-hidden="true">${line}</span></div></div>${transHtml}</div>`;
      }

      case 'slider': {
        const isProg = (w.target || 'volume') === 'progress';
        const dur = isProg ? (Number(s.mediaDurMs) || 0) : 0;
        const pos = isProg ? (Number(s.mediaPosMs) || 0) : 0;
        const ok = isProg ? dur > 0 : s.volume != null;
        const pct = isProg
          ? (ok ? Math.round(Math.min(100, Math.max(0, pos / dur * 100))) : 0)
          : (ok ? Math.round(s.volume) : 0);
        const head = isProg ? (ok ? fmtTime(pos) : '—') : (ok ? pct + '%' : '—');
        const name = isProg ? '播放进度' : '系统音量';
        return `<div class="wfill" style="--pct:${pct}%;background:${sliderGradient(w)};opacity:${sliderOpacity(w)}"></div>
                <div class="wslbody">
                  <div class="wl"><span style="${fs('label')}">${escapeHtml(name)}</span><span class="sv" style="${fs('value')}">${head}</span></div>
                </div>`;
      }

      default:
        return `<div class="wlbl" style="${fs('label')}">${escapeHtml(w.text || w.title || '')}</div>`;
    }
  }

  // 左色 → 右色，中间在 oklab 里插值，过渡段明度稳定、不发灰
  function sliderGradient(w) {
    const a = w.color || '#4b8dff';
    const b = w.color2 || a;
    const n = 9, stops = [];
    for (let i = 0; i < n; i++) {
      const t = i / (n - 1), p = Math.round(t * 100), q = 100 - p;
      const pos = p + '%';
      if (i === 0) stops.push(`${a} 0%`);
      else if (i === n - 1) stops.push(`${b} 100%`);
      else stops.push(`color-mix(in oklab, ${a} ${q}%, ${b} ${p}%) ${pos}`);
    }
    return `linear-gradient(90deg, ${stops.join(', ')})`;
  }

  function sliderOpacity(w) {
    const v = w.fillOpacity == null ? 100 : Number(w.fillOpacity);
    return Math.max(0, Math.min(100, v)) / 100;
  }
  // CPU 温度拿不到时，告诉用户具体卡在哪一步
  function cpuTempNote(s) {
    if (s.cpuTemp != null) return '';
    if (s.pawnIo === false || s.pawnio === false) return '需装 PawnIO 驱动';
    if (s.admin === false) return '需管理员运行';
    return '读不到（需管理员 + PawnIO）';
  }

  function gaugeHtml(w, value, unit, note, fs) {
    const val = value == null ? '—' : Math.round(value);
    const p = Math.max(0, Math.min(100, Number(value) || 0));
    return `<div class="wl" style="${fs ? fs('label') : ''}"><span>${escapeHtml(widgetName(w))}</span><span>${escapeHtml(note || '')}</span></div>
            <div class="wv${value == null ? ' none' : ''}" style="${fs ? fs('value') : ''}">${val}<small>${unit}</small></div>
            <div class="wbar"><i style="width:${value == null ? 0 : p}%"></i></div>`;
  }

  function fmt(v) {
    if (v == null) return '—';
    return Math.round(v).toLocaleString('en-US');
  }


  // ---------------- 按下 → 松开触发 ----------------

  let press = null;      // { el, id, x, y, moved }
  let holdTimer = 0;
  let drag = null;       // 拖动排序状态
  const dragBusy = () => !!drag;

  // 左右滑动翻页：记录一次手势的起点，松手时判断方向与距离
  let swipeStart = null;

  window.addEventListener('pointerdown', (e) => {
    if (e.isPrimary === false) { swipeStart = null; return; }
    const t = e.target;
    const rec = { x: e.clientX, y: e.clientY, t: Date.now(), lx: e.clientX, ly: e.clientY };
    if (!t || !t.closest) { swipeStart = rec; return; }
    // 页签上按下是“拖动换页序”，弹窗里按下是输入，拖动条上按下是调数值，都不当成翻页手势
    if (t.closest('.tab') || t.closest('#modal') || t.closest('.widget.k-slider')) { swipeStart = null; return; }
    swipeStart = rec;
  }, { passive: true, capture: true });

  function trySwipe(e) {
    const s = swipeStart;
    swipeStart = null;
    if (!s || promptOpen()) return;

    // 触摸被系统收走（pointercancel）时 clientX/Y 可能为 0，用最后一次 move 的坐标
    const ex = s.lx != null ? s.lx : (e ? e.clientX : s.x);
    const ey = s.ly != null ? s.ly : (e ? e.clientY : s.y);
    const dx = ex - s.x, dy = ey - s.y;
    const dt = Date.now() - s.t;
    if (dt > 900) return;                        // 慢慢挪的不算
    if (Math.abs(dx) < 64) return;               // 距离太短
    if (Math.abs(dx) < Math.abs(dy) * 1.5) return;  // 斜着/竖向的不算

    stepPage(dx < 0 ? 1 : -1);
  }

  function stepPage(delta) {
    const ids = (state.pages || []).map((p) => p.id);
    if (ids.length < 2) return;
    let i = ids.indexOf(state.current);
    if (i < 0) i = 0;
    const id = ids[(i + delta + ids.length) % ids.length];
    if (!id || id === state.current) return;

    const m = document.querySelector('main');
    if (m) {
      m.classList.remove('swipe-l', 'swipe-r');
      void m.offsetWidth;
      m.classList.add(delta > 0 ? 'swipe-l' : 'swipe-r');
      setTimeout(() => m.classList.remove('swipe-l', 'swipe-r'), 260);
    }
    gotoPage(id);
  }

  function tileAt(x, y) {
    const el = document.elementFromPoint(x, y);
    return el ? el.closest('.tile') : null;
  }

  $('grid').addEventListener('pointerdown', (e) => {
    if (e.pointerType === 'mouse' && e.button !== 0) return;
    // 拖动条整块都是滑条：不建 press、不参与长按拖动排序
    const sl = e.target.closest && e.target.closest('.widget.k-slider');
    if (sl) { startSlider(sl, e); return; }
    const el = e.target.closest('.tile');
    if (!el || el.classList.contains('empty')) return;

    const page = currentPage();
    const b = page && Array.isArray(page.buttons) ? page.buttons.find((x) => x.id === el.dataset.id) : null;
    const holdBtn = !!(b && b.action && b.action.type === 'hotkey' && b.action.hold);

    press = { el, id: el.dataset.id, x: e.clientX, y: e.clientY, moved: false, hold: holdBtn, pageId: page && page.id };
    el.classList.add('pressed');

    // 「按住不放」的按钮：手指一落下就发 keydown，抬手再发 keyup
    if (holdBtn) {
      vibrate(8);
      send({ type: 'press', pageId: page.id, buttonId: el.dataset.id, phase: 'down' });
    }

    clearTimeout(holdTimer);
    holdTimer = setTimeout(() => {
      if (press && !press.moved && !press.hold) startDrag(press.el, press.x, press.y);
    }, 520);
  }, { passive: true });

  // ---------------- 拖动条：整块按住左右拖 ----------------

  function startSlider(el, e) {
    const page = currentPage();
    let w = page && (page.widgets || []).find((x) => x.id === el.dataset.wid);
    if (!w) {
      // 老配置里模块可能没有 id：退回按“同页第几个 widget”匹配，别让滑块变成死块
      const all = Array.prototype.filter.call(
        $('grid').children, (n) => n.classList && n.classList.contains('widget'));
      const idx = all.indexOf(el);
      if (idx >= 0 && page && Array.isArray(page.widgets)) w = page.widgets[idx];
      dbg('slider: fallback by index=' + idx + ' -> ' + (w ? w.kind : 'null'));
    }
    if (!w) { dbg('slider: no widget for wid=' + el.dataset.wid); return; }
    const s = state.stats || {};
    const target = w.target || 'volume';
    const dur = target === 'progress' ? (Number(s.mediaDurMs) || 0) : 0;
    const usable = target === 'progress' ? dur > 0 : s.volume != null;
    if (!usable) { dbg('slider: not usable target=' + target + ' volume=' + s.volume + ' dur=' + dur); return; }

    sliderDrag = {
      el, w, target, dur,
      t0: Date.now(),
      rect: el.getBoundingClientRect(),
      lastSent: 0, pct: null
    };
    el.classList.add('pressed');
    dbg('slider: start target=' + target + ' w=' + el.getBoundingClientRect().width.toFixed(0));
    sliderTo(e.clientX, true);
  }

  // 客户端诊断：把拖动条相关事件丢给服务端日志（/api/debug 可读）
  function dbg(msg) {
    try { send({ type: 'debug', msg: String(msg) }); } catch { }
  }

  function sliderTo(clientX, force) {
    const d = sliderDrag;
    if (!d) return;
    const pct = Math.max(0, Math.min(100, (clientX - d.rect.left) / Math.max(1, d.rect.width) * 100));
    d.pct = pct;

    const fill = d.el.querySelector('.wfill');
    if (fill) fill.style.setProperty('--pct', pct.toFixed(1) + '%');
    const sv = d.el.querySelector('.sv');
    if (sv) sv.textContent = d.target === 'progress' ? fmtTime(d.dur * pct / 100) : Math.round(pct) + '%';

    const now = Date.now();
    if (force || now - d.lastSent > 90) {
      d.lastSent = now;
      sendSlider(d, pct);
    }
  }

  function sendSlider(d, pct) {
    let ok;
    if (d.target === 'progress') ok = send({ type: 'setpos', value: pct });
    else ok = send({ type: 'setvol', value: Math.round(pct) });
    if (!ok) dbg('slider: send failed pct=' + Math.round(pct));
  }

  function endSlider() {
    const d = sliderDrag;
    sliderDrag = null;
    if (!d) return;
    d.el.classList.remove('pressed');
    if (d.pct != null) sendSlider(d, d.pct);
  }

  window.addEventListener('pointermove', (e) => {
    if (swipeStart) { swipeStart.lx = e.clientX; swipeStart.ly = e.clientY; }
    if (sliderDrag) { sliderTo(e.clientX, false); return; }
    if (!press) return;
    const dx = e.clientX - press.x, dy = e.clientY - press.y;
    if (!press.moved && Math.hypot(dx, dy) > 12) {
      press.moved = true;
      clearTimeout(holdTimer);
      press.el.classList.remove('pressed');
      // 按住不放的按钮被拖走：立刻松键，免得键卡住
      if (press.hold) {
        press.hold = false;
        send({ type: 'press', pageId: press.pageId, buttonId: press.id, phase: 'up' });
      }
    }
    // 手指滑出按钮就取消“按下”的高亮，滑回来再亮起来——松手时只有还按在原按钮上才算数
    if (!press.moved && !drag) {
      if (tileAt(e.clientX, e.clientY) === press.el) press.el.classList.add('pressed');
      else press.el.classList.remove('pressed');
    }
    if (drag) moveDrag(e.clientX, e.clientY);
  }, { passive: true });

  // canceled=true 表示手势被浏览器/系统收走了（触摸时常见），此时只判翻页，绝不触发按钮
  function onRelease(e, canceled) {
    clearTimeout(holdTimer);

    if (sliderDrag) { endSlider(); return; }
    if (drag) { endDrag(); return; }

    const p = press;
    press = null;
    let fired = false;

    if (p) {
      p.el.classList.remove('pressed');
      if (p.hold) {
        // 松手（或被取消）就抬键，这一按就算完成，不再走 fireButton
        p.hold = false;
        send({ type: 'press', pageId: p.pageId, buttonId: p.id, phase: 'up' });
      } else if (!canceled && !p.moved) {
        // 松手时必须还在同一个按钮上：位置换了（滑出去）就什么都不做
        const under = tileAt(e.clientX, e.clientY);
        const up = e.target && e.target.closest ? e.target.closest('.tile') : null;
        if (under === p.el && (!up || up === p.el)) {
          fireButton(p.id, p.el);
          fired = true;
        }
      }
    }

    // 没按到按钮 / 滑动到按钮外松手 / 手势被收走 → 看看是不是一次左右滑动翻页
    if (!fired) trySwipe(e);
  }

  window.addEventListener('pointerup', (e) => onRelease(e, false));

  // 手势被系统打断（来电、通知、浏览器接管滚动）时，也别丢掉这次滑动
  window.addEventListener('pointercancel', (e) => onRelease(e, true));

  // ---------------- 拖动条（整块滑条） ----------------

  let sliderDrag = null;

  window.addEventListener('pointerup', (e) => {
    if (sliderDrag) { endSlider(); return; }
  });

  // 长按不该弹出系统菜单/选中文字
  document.addEventListener('contextmenu', (e) => {
    if (e.target.closest && e.target.closest('.tile, .tab, .widget.k-slider')) e.preventDefault();
  });

  function fireButton(id, el) {
    const page = currentPage();
    if (!page || !Array.isArray(page.buttons)) return;
    const b = page.buttons.find((x) => x.id === id);
    if (!b) return;
    vibrate(12);
    el.classList.add('flash');
    setTimeout(() => el.classList.remove('flash'), 320);

    const type = b.action && b.action.type;
    if (type === 'prompt') {
      openPrompt(b);
      return;
    }
    send({ type: 'press', pageId: page.id, buttonId: id });
  }

  // ---------------- 拖动排序（按钮 / 页签） ----------------

  function startDrag(el, x, y) {
    drag = { kind: 'tile', el, id: el.dataset.id, x, y, target: null };
    el.classList.add('dragging');
    el.classList.remove('pressed');
    vibrate(18);
  }

  function moveDrag(x, y) {
    if (!drag) return;
    if (drag.kind === 'tile') {
      const over = tileAt(x, y);
      if (!over || over === drag.el || over.classList.contains('empty')) return;
      if (!over.dataset.id) return;
      drag.el.classList.remove('drop-target');
      over.classList.add('drop-target');
      drag.target = over.dataset.id;
    }
  }

  function endDrag() {
    const d = drag;
    drag = null;
    if (!d) return;

    if (d.kind === 'tile') {
      d.el.classList.remove('dragging');
      document.querySelectorAll('.tile.drop-target').forEach((t) => t.classList.remove('drop-target'));
      if (d.target && d.target !== d.id) swapButtons(d.id, d.target);
    } else if (d.kind === 'tab') {
      document.querySelectorAll('.tab.dragging, .tab.drop-target').forEach((t) => {
        t.classList.remove('dragging', 'drop-target');
      });
      if (d.target != null) {
        const from = Number(d.index), to = Number(d.target);
        if (!Number.isNaN(from) && !Number.isNaN(to) && from !== to) movePage(from, to);
      }
    }
  }

  function swapButtons(idA, idB) {
    const page = currentPage();
    if (!page || !Array.isArray(page.buttons)) return;
    const a = page.buttons.find((b) => b.id === idA);
    const b = page.buttons.find((x) => x.id === idB);
    if (!a || !b) return;

    // 交换两者的格子坐标（保持网格形状不变）
    const ar = a.row, ac = a.col, br = b.row, bc = b.col;
    a.row = br; a.col = bc;
    b.row = ar; b.col = ac;

    render();
    saveConfig(true);
    vibrate(14);
  }

  function movePage(from, to) {
    const pages = state.pages;
    if (from < 0 || to < 0 || from >= pages.length || to >= pages.length) return;
    const [p] = pages.splice(from, 1);
    pages.splice(to, 0, p);
    render();
    saveConfig(true);
    vibrate(14);
  }

  // 页签：点击切页 / 长按拖动排序
  let tabPress = null, tabHold = 0;

  $('tabs').addEventListener('pointerdown', (e) => {
    const t = e.target.closest('.tab');
    if (!t) return;
    tabPress = { el: t, x: e.clientX, y: e.clientY, index: t.dataset.index, moved: false };

    clearTimeout(tabHold);
    tabHold = setTimeout(() => {
      if (!tabPress || tabPress.moved) return;
      drag = { kind: 'tab', el: t, index: t.dataset.index, target: null };
      t.classList.add('dragging');
      vibrate(18);
    }, 460);
  }, { passive: true });

  window.addEventListener('pointermove', (e) => {
    if (!tabPress) return;
    if (Math.hypot(e.clientX - tabPress.x, e.clientY - tabPress.y) > 10) tabPress.moved = true;

    if (drag && drag.kind === 'tab') {
      const over = document.elementFromPoint(e.clientX, e.clientY);
      const tab = over && over.closest('.tab');
      if (!tab || tab === drag.el) return;
      document.querySelectorAll('.tab.drop-target').forEach((t) => t.classList.remove('drop-target'));
      tab.classList.add('drop-target');
      drag.target = tab.dataset.index;
    }
  }, { passive: true });

  window.addEventListener('pointerup', (e) => {
    if (drag && drag.kind === 'tab') { clearTimeout(tabHold); endDrag(); tabPress = null; return; }
    if (!tabPress) return;
    const p = tabPress;
    tabPress = null;
    clearTimeout(tabHold);
    if (p.moved) return;
    const el = document.elementFromPoint(e.clientX, e.clientY);
    const tab = el && el.closest('.tab');
    if (tab && tab === p.el) gotoPage(p.el.dataset.id);
  });

  function gotoPage(id) {
    if (!id || id === state.current) return;
    state.current = id;
    rememberPage(id);
    send({ type: 'goto', pageId: id });
    render();
  }

  // 记住当前页：安卓壳息屏后会强制刷新页面，刷新后要回到原来那一页
  function rememberPage(id) {
    try { if (id) localStorage.setItem('controlhub.page', id); } catch { }
  }

  // ---------------- 输入弹窗 ----------------

  let promptButton = null;
  let pendingAutoPage = null;
  let promptGuardUntil = 0;   // 刚弹出的一小段时间里忽略点击，避免“弹一下就被关掉”
  const promptOpen = () => !$('modal').classList.contains('hidden');

  function openPrompt(b) {
    promptButton = b;
    $('modalTitle').textContent = (b.label || '输入') + ' · 输入内容';
    $('modalInput').value = '';
    $('modal').classList.remove('hidden');
    // 松手后浏览器还会补发一个 click：此时点击点已被遮罩盖住，
    // 那个 click 会命中遮罩、被当成“点空白关闭”。给一小段静默期挡掉它。
    promptGuardUntil = Date.now() + 450;
    setTimeout(() => $('modalInput').focus(), 60);
  }

  function closePrompt() {
    promptButton = null;
    $('modal').classList.add('hidden');
    // 弹窗期间被压下的自动切页，关掉后再执行
    if (pendingAutoPage) {
      const p = pendingAutoPage;
      pendingAutoPage = null;
      state.current = p;
      render();
    }
  }

  $('modalCancel').addEventListener('click', closePrompt);
  $('modal').addEventListener('click', (e) => {
    if (Date.now() < promptGuardUntil) return;       // 吃掉“开窗那一下”的补发点击
    if (e.target === $('modal')) closePrompt();
  });
  $('modalOk').addEventListener('click', () => {
    if (!promptButton) return;
    const text = $('modalInput').value;
    const page = currentPage();
    send({ type: 'press', pageId: page ? page.id : '', buttonId: promptButton.id, text });
    closePrompt();
    vibrate(12);
  });
  // 回车=发送（输入法组字时不触发），Esc=取消
  $('modalInput').addEventListener('keydown', (e) => {
    if (e.isComposing) return;
    if (e.key === 'Escape') { e.preventDefault(); closePrompt(); }
    else if (e.key === 'Enter' && !e.shiftKey) { e.preventDefault(); $('modalOk').click(); }
  });

  // ---------------- WebSocket ----------------

  function send(obj) {
    if (!ws || ws.readyState !== 1) {
      toast('还没连上电脑', 'err');
      connecting = false;
      connect();
      return false;
    }
    ws.send(JSON.stringify(obj));
    return true;
  }

  let connecting = false;

  function connect() {
    if (connecting) return;
    connecting = true;
    if (!token && state.cfg && state.cfg.token === '') {
      // 无令牌模式也走 ws，不带 t
    }
    const proto = location.protocol === 'https:' ? 'wss' : 'ws';
    const q = token ? `?t=${encodeURIComponent(token)}` : '';
    ws = new WebSocket(`${proto}://${location.host}/ws${q}`);

    ws.onopen = () => {
      connecting = false;
      retry = 0;
      state.connected = true;
      $('dot').classList.add('on');
      $('cover').classList.remove('show');
      render();
      // 每次连上电脑都查一次手机电量（只有安卓壳里才有 ControlHubNative）
      setTimeout(() => maybeReportBattery(true), 300);
    };

    ws.onmessage = (ev) => {
      let m;
      try { m = JSON.parse(ev.data); } catch { return; }
      handle(m);
    };

    ws.onclose = (ev) => {
      connecting = false;
      state.connected = false;
      $('dot').classList.remove('on');
      ws = null;
      if (ev.code === 4001 || ev.code === 1008) { $('cover').classList.add('show'); return; }
      const wait = Math.min(700 * Math.pow(1.6, retry++), 5000);
      setTimeout(connect, wait);
    };

    ws.onerror = () => { connecting = false; };
  }

  function handle(m) {
    switch (m.type) {
      case 'hello': {
        state.pages = (m.pages || []).slice();
        const firstId = (state.pages[0] && state.pages[0].id) || '';
        if (!state.helloOnce) {
          // 新打开页面：优先回到上次看的那一页（安卓壳亮屏会强制刷新），否则显示第一页
          let remembered = '';
          try { remembered = localStorage.getItem('controlhub.page') || ''; } catch { }
          state.current = (remembered && pageById(remembered))
            ? remembered
            : (firstId || m.currentPage || '');
          if (state.current && m.currentPage !== state.current) send({ type: 'goto', pageId: state.current });
          state.helloOnce = true;
        } else if (pageById(state.current)) {
          // 断线重连：保留用户正在看的那一页，并把位置同步回服务端
          if (m.currentPage !== state.current) send({ type: 'goto', pageId: state.current });
        } else {
          state.current = firstId || m.currentPage || '';
        }
        state.auto = m.auto !== false;
        state.activeApp = m.activeApp || '';
        state.cfg = {
          background: m.background || '',
          glass: !!m.glass,
          glassAlpha: m.glassAlpha != null ? m.glassAlpha : 60,
          glassBlur: m.glassBlur != null ? m.glassBlur : 50,
          glassOpacity: m.glassOpacity != null ? m.glassOpacity : null,
          hidePressToast: !!m.hidePressToast,
          token: token,
          mappings: m.mappings || []
        };
        $('autoBtn').classList.toggle('on', state.auto);
        render();
        loadFullConfig();
        break;
      }

      case 'page':
        // 正在输入/拖动时不要让自动切页把界面掀掉
        if (m.why === 'auto' && (promptOpen() || dragBusy())) {
          pendingAutoPage = m.pageId;
          break;
        }
        state.current = m.pageId;
        rememberPage(state.current);
        if (m.app) state.activeApp = m.app;
        render();
        break;

      case 'app':
        state.activeApp = m.app || '';
        $('appLine').textContent = state.activeApp ? state.activeApp : '未检测到前台';
        break;

      case 'stats':
        lastStatsAt = Date.now();
        state.stats = m.stats || null;
        updateWidgets();
        break;

      case 'volume':
        // 拖动条广播：别处改了音量（键盘/系统）也同步过来
        if (!state.stats) state.stats = {};
        if (m.value != null) state.stats.volume = m.value;
        if (m.muted != null) state.stats.volumeMuted = m.muted;
        updateWidgets();
        break;

      case 'media':
        // 拖动进度后服务端回的真实位置
        if (!state.stats) state.stats = {};
        if (m.posMs != null) state.stats.mediaPosMs = m.posMs;
        if (m.durMs != null) state.stats.mediaDurMs = m.durMs;
        updateWidgets();
        break;

      case 'config':
        // 电脑端改完配置：整包刷新
        state.cfg = Object.assign({}, state.cfg, {
          background: m.background || '',
          glass: !!m.glass,
          glassAlpha: m.glassAlpha != null ? m.glassAlpha : state.cfg.glassAlpha,
          glassBlur: m.glassBlur != null ? m.glassBlur : state.cfg.glassBlur,
          hidePressToast: !!m.hidePressToast
        });
        refreshConfig();
        break;

      case 'flash':
        break;

      case 'toast':
        // 设置里勾了「隐藏按键反馈」就只保留本机提示（还没连上电脑之类），
        // 服务端推来的成功反馈不弹；失败类（level=err）仍然弹，免得按了没反应也不知道为什么。
        // 输入文字的弹窗走的是单独的 modal，不受影响。
        if (state.cfg && state.cfg.hidePressToast && (m.level || 'ok') !== 'err') break;
        toast(m.text || '', m.level || 'ok');
        break;
    }
  }

  async function refreshConfig() {
    try {
      const r = await api('/api/state');
      if (!r.ok) return;
      const j = await r.json();
      if (Array.isArray(j.pages)) {
        state.pages = j.pages;
        if (!state.pages.some((p) => p.id === state.current)) {
          state.current = j.currentPage || (state.pages[0] && state.pages[0].id) || '';
        }
        state.activeApp = j.activeApp || state.activeApp;
        render();
      }
    } catch { }
  }

  async function loadFullConfig() {
    try {
      const r = await api('/api/config');
      if (!r.ok) return;
      const cfg = await r.json();
      state.full = cfg;
      if (Array.isArray(cfg.pages) && !state.pages.length) state.pages = cfg.pages;
    } catch { }
  }

  async function saveConfig(quiet) {
    try {
      let base = state.full;
      if (!base) {
        const r0 = await api('/api/config');
        if (r0.ok) { base = await r0.json(); state.full = base; }
      }
      if (!base) throw new Error('读不到配置');

      const body = Object.assign({}, base, {
        pages: state.pages,
        background: state.cfg ? state.cfg.background : base.background,
        glass: !!(state.cfg && state.cfg.glass)
      });
      const r = await api('/api/config', {
        method: 'PUT',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify(body)
      });
      if (!r.ok) throw new Error('HTTP ' + r.status);
      state.full = body;
      if (!quiet) toast('已保存', 'ok');
    } catch (e) {
      toast('保存失败：' + e.message, 'err');
    }
  }

  // ---------------- 自动切页开关 ----------------

  $('autoBtn').addEventListener('click', () => {
    state.auto = !state.auto;
    $('autoBtn').classList.toggle('on', state.auto);
    send({ type: 'auto', on: state.auto });
    vibrate(10);
  });

  $('gear').addEventListener('click', (e) => {
    const href = token ? `/admin.html?t=${encodeURIComponent(token)}` : '/admin.html';
    $('gear').setAttribute('href', href);
    if (!token) return;
    // 让 target=_blank 正常打开
    e.preventDefault();
    window.open(href, '_blank');
  });

  // 时钟每秒走；状态页顺带兜底拉一次 stats
  setInterval(() => {
    const p = currentPage();
    if (p) updateWidgets();
  }, 1000);

  setInterval(async () => {
    const p = currentPage();
    if (!p || p.kind !== 'status' || !state.connected) return;
    try {
      const r = await api('/api/stats');
      if (r.ok) { state.stats = await r.json(); }
    } catch { }
  }, 3000);

  // 页面回到前台时补一次配置（防止管理端改完没收到广播）
  document.addEventListener('visibilitychange', () => {
    if (document.visibilityState === 'visible') {
      refreshConfig();
      if (!ws) connect();
    }
  });

  // ---------------- 启动 ----------------

  if (!token) {
    // 服务端 token 可能已被取消：先探一下 /api/state
    api('/api/state').then((r) => {
      if (r.ok) { $('cover').classList.remove('show'); connect(); }
      else $('cover').classList.add('show');
    }).catch(() => $('cover').classList.add('show'));
  } else {
    connect();
  }

  // 首次渲染占位
  render();
})();
