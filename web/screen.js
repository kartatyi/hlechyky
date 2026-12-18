/*
  🖥 Екран — вкладка адміна в Бібліотеці (#lib/screen), window.HScreen (12.11.2026). Сервер — Screen.cs,
  інструкція для програми екрана — docs/screen.md.

  Адмін міняє яскравість (0–100), колір — коди R, G, B по 0–1023 окремо, і калібровку. Пресет (червоний, зелений,
  синій, білий, чорний; список і коди — з сервера, Screen.Presets) просто ставить свої R/G/B.
  Кожна зміна — POST /api/screen; програма екрана дізнається одразу (WebSocket чи довге опитування), а інші
  відкриті вкладки адміна — з події хаба `screen` (група адмінів). Повзунок шле зміни на ходу, не частіше
  одного запиту за раз: поки летить попередній, нові злипаються в один.

  Повзунок яскравості — у децибелах, як гучність радіо (app.js posToVol): 1…100 на 40 дБ, тож 1, 2, 5, 10 мають
  стільки ж місця, скільки 25…100. Програма екрана пише температуру (°C) і відповідає на «🔬 Виміряти колір»
  координатами x, y і температурою кольору в K — це тут і показуємо.

  ⚡ Свої кнопки: що робить натиск, вирішує програма на компі — сайт лише кладе натиск у чергу (`presses` у стані
  програми) і показує, що вона відповіла («виконано» чи помилку). Назви й порядок — «✎ Змінити». Тиснути можна тут,
  Bluetooth-брелоком (той самий iTag, що в Падельні: web/padel/tags.js з хостом HTagHost; раз і «два швидкі» — різні
  кнопки) і клавішею (USB-кнопка чи педаль друкує клавішу; ловимо, поки відкрита вкладка Екрана). Брелок і клавіші —
  налаштування цього пристрою (localStorage `screen.*`).

  app.js кличе init() на старті, attach(conn) після з'єднання, renderTab(box) — коли відкрили вкладку.
*/
(() => {
  'use strict';

  const MAXC = 1023;
  const CH = [['r', 'R', 'червоний'], ['g', 'G', 'зелений'], ['b', 'B', 'синій']];
  const BR_CHIPS = [0, 1, 2, 5, 10, 25, 50, 75, 100];
  const DOC = 'https://github.com/kartatyi/hlechyky/blob/main/docs/screen.md';

  // Яскравість: позиція 0…1000 → 0 або 1…100 по децибелах (крок 0,04 дБ — кожне ціле число досяжне).
  const BR_DB = 40;
  const BR_STEPS = 1000;
  const posToBr = (p) => (p <= 0 ? 0 : Math.max(1, Math.round(100 * Math.pow(10, -BR_DB * (1 - p / BR_STEPS) / 20))));
  const brToPos = (b) => (b <= 0 ? 0 : Math.min(BR_STEPS, Math.max(1, Math.round(BR_STEPS * (1 + 20 * Math.log10(b / 100) / BR_DB)))));
  const same = (v) => v;
  const FIELDS = {
    brightness: { max: 100, toPos: brToPos, toVal: posToBr },
    r: { max: MAXC, toPos: same, toVal: same },
    g: { max: MAXC, toPos: same, toVal: same },
    b: { max: MAXC, toPos: same, toVal: same },
  };

  let o = null;          // що дає app.js: esc, toast, busy, api, me, isOpen
  let view = null;       // останнє, що сказав сервер: { state, device, temperature, measures, key }
  let box = null;        // відкрита вкладка
  let showKey = false;
  let pend = null;       // ще не відправлене
  let inflight = false;
  let timer = 0;
  let poll = 0;          // поки вкладка відкрита — раз на 15 с перепитуємо, чи екран на зв'язку
  let fresh = 0;         // id виміру, який щойно прийшов — блимнути ним
  let tick = 0;          // щосекунди оновлює «Екран міряє… 0:42», поки висить запит
  const held = new Set();   // повзунки, які зараз тягнуть: подія з іншого пристрою їх не смикає
  let btnSig = '';          // які кнопки зараз намальовані (id і назви) — перемальовуємо лише на зміну
  let editing = null;       // список кнопок у правці: [{ id, name }] або null
  let tagsLoad = null;      // проміс завантаження web/padel/tags.js
  let capturing = null;     // id кнопки, якій зараз призначаємо клавішу
  const tagSeqs = new Set();   // номери натисків з брелока: програма відповіла помилкою — брелок пискне довго

  const esc = (s) => (o ? o.esc(s) : String(s));
  const open = () => !!box && box.isConnected && !!o && o.isOpen();
  const q = (sel) => (box ? box.querySelector(sel) : null);
  const hm = (t, sec) => (t ? new Date(t).toLocaleTimeString('uk-UA', sec ? { hour: '2-digit', minute: '2-digit', second: '2-digit' } : { hour: '2-digit', minute: '2-digit' }) : '');
  function when(t, sec) {
    if (!t) return '';
    const d = new Date(t);
    return d.toDateString() === new Date().toDateString() ? hm(t, sec)
      : d.toLocaleDateString('uk-UA', { day: '2-digit', month: '2-digit' }) + ' ' + hm(t, sec);
  }
  const num = (v, digits) => Number(v).toLocaleString('uk-UA', { minimumFractionDigits: digits, maximumFractionDigits: digits });
  /// Коди 0–1023 → колір для ока (0–255 на канал).
  const rgbCss = (c) => `rgb(${[c.r, c.g, c.b].map((v) => Math.round(255 * Math.max(0, Math.min(MAXC, v)) / MAXC)).join(', ')})`;
  const presets = () => (view && view.presets) || [];
  const presetOf = (c) => presets().find((p) => p.r === c.r && p.g === c.g && p.b === c.b) || null;
  const rgbText = (c) => `${c.r} / ${c.g} / ${c.b}`;
  /// «1023 / 0 / 0 (Червоний)» — коди й назва, якщо це якийсь пресет.
  const colorText = (c) => { const p = presetOf(c); return rgbText(c) + (p ? ` (${esc(p.name)})` : ''); };
  const showsWhat = (m) => `☀ ${m.brightness} · <span class="scr-sw sm" style="--sw:${rgbCss(m)}"></span> ${colorText(m)}${m.calibration ? ' · 🎯' : ''}`;

  /// Колір точки xy (CIE 1931) для кружечка: у sRGB, найяскравіший канал = 1. Лише щоб око бачило «тепліше/холодніше».
  function xyCss(x, y) {
    if (!(y > 0)) return '#888';
    const X = x / y, Z = (1 - x - y) / y;
    const lin = [3.2406 * X - 1.5372 - 0.4986 * Z, -0.9689 * X + 1.8758 + 0.0415 * Z, 0.0557 * X - 0.2040 + 1.0570 * Z].map((c) => Math.max(0, c));
    const m = Math.max(...lin) || 1;
    const enc = (c) => Math.round(255 * (c <= 0.0031308 ? 12.92 * c : 1.055 * Math.pow(c, 1 / 2.4) - 0.055));
    return `rgb(${lin.map((c) => enc(c / m)).join(', ')})`;
  }

  /// Нове від сервера (відповідь на POST, подія хаба, перепит). Стан — лише якщо не старіший за наш; поки мої зміни
  /// ще летять, чужий стан не беремо: відповідь на мій запит принесе повний свіжий, а проміжні луни моїх же змін
  /// смикали б повзунок назад. «На зв'язку», температуру й виміри беремо завжди.
  function take(v, mine) {
    if (!v || !v.state) return;
    const prev = view;
    const was = prev && prev.measures && prev.measures[0];
    view = Object.assign({}, prev || {}, {
      device: v.device || (prev && prev.device),
      temperature: 'temperature' in v ? v.temperature : prev && prev.temperature,
      measures: v.measures || (prev && prev.measures) || [],
      presets: v.presets || (prev && prev.presets) || [],
      key: v.key || (prev && prev.key) || null,
      buttons: v.buttons || (prev && prev.buttons) || [],
      pressStaleSec: v.pressStaleSec || (prev && prev.pressStaleSec) || 300,
    });
    const busy = !mine && (pend || inflight);
    if (!prev || !prev.state || (!busy && v.state.rev >= prev.state.rev)) view.state = v.state;
    const top = view.measures[0];
    if (prev && top && (!was || top.at !== was.at)) fresh = top.at;
    if (open()) paint();
  }

  // =============================================================================================
  // Відправка
  // =============================================================================================

  /// Пресет шлемо самими кодами R/G/B — тож зміни, що злиплись, лягають у тому порядку, в якому їх клацнули.
  function push(patch) {
    pend = Object.assign(pend || {}, patch);
    // одразу показуємо в себе, не чекаючи сервера
    if (view && view.state) {
      view = Object.assign({}, view, { state: Object.assign({}, view.state, patch) });
      paint();
    }
    if (!inflight && !timer) timer = setTimeout(flush, 0);
  }

  async function flush() {
    timer = 0;
    if (!pend || inflight) return;
    const body = pend;
    pend = null;
    inflight = true;
    let failed = false;
    try {
      const r = await o.api('POST', '/api/screen', body);
      if (!pend) take(r, true);   // ще щось чекає — його відповідь буде свіжіша, цю пропускаємо
    } catch (e) {
      o.toast('Екран не почув: ' + e.message, 'err');
      failed = true;
    } finally {
      inflight = false;
      if (pend) timer = setTimeout(flush, 80);
      else if (failed) reload();   // показати те, що справді на екрані
    }
  }

  async function reload() {
    try { take(await o.api('GET', '/api/screen')); } catch { /* наступного разу */ }
  }

  // =============================================================================================
  // Малюємо
  // =============================================================================================

  async function renderTab(el) {
    box = el;
    if (!o || o.me.role !== 'admin') { el.innerHTML = '<div class="empty">Це бачить лише адмін</div>'; return; }
    if (!view || !view.key) {
      el.innerHTML = '<div class="empty">Питаю екран…</div>';
      try { view = await o.api('GET', '/api/screen'); } catch (e) { el.innerHTML = `<div class="empty">Ой-йой: ${esc(e.message)}</div>`; return; }
      if (box !== el) return;
    }
    btnSig = '';
    editing = null;
    capturing = null;
    el.innerHTML = skeleton();
    wire();
    paint();
    clearInterval(poll);
    poll = setInterval(() => {
      if (!open()) { clearInterval(poll); poll = 0; return; }
      if (!document.hidden) reload();
    }, 15000);
    reload();
  }

  function skeleton() {
    const chips = BR_CHIPS.map((v) => `<button type="button" class="chip" data-br="${v}">${v}</button>`).join('');
    const presetBtns = presets().map((p) =>
      `<button type="button" class="scr-preset" data-preset="${esc(p.id)}" style="--sw:${rgbCss(p)}" aria-pressed="false"`
      + ` title="${p.r} / ${p.g} / ${p.b}"><span class="scr-sw"></span>${esc(p.name)}<span class="scr-pcode">${p.r}/${p.g}/${p.b}</span></button>`).join('');
    const channels = CH.map(([f, letter, name]) => `
        <div class="scr-row scr-ch scr-ch-${f}">
          <span class="scr-chk" aria-hidden="true">${letter}</span>
          <input type="range" min="0" max="${MAXC}" step="1" data-f="${f}" aria-label="${letter} — ${name}, 0–${MAXC}">
          <input type="number" min="0" max="${MAXC}" step="1" inputmode="numeric" data-n="${f}" aria-label="${letter} числом">
        </div>`).join('');
    return `<div class="scr">
      <div class="scr-top">
        <div class="scr-tile" data-el="tile" aria-hidden="true"><span class="scr-tile-cal">калібровка</span></div>
        <div class="scr-info">
          <div class="scr-online" data-el="online"></div>
          <div class="muted small" data-el="who"></div>
          <div class="scr-now" data-el="now"></div>
        </div>
        <div class="scr-temp" data-el="tempBox" title="Температура, яку пише програма екрана">
          <span class="scr-temp-k">🌡 Температура</span>
          <span class="scr-temp-v" data-el="temp">—</span>
          <span class="muted small" data-el="tempAt"></span>
        </div>
      </div>

      <section class="scr-sec">
        <h3>☀ Яскравість</h3>
        <div class="scr-row">
          <input type="range" min="0" max="${BR_STEPS}" step="1" data-f="brightness" aria-label="Яскравість, 0–100 (шкала в децибелах)">
          <input type="number" min="0" max="100" step="1" inputmode="numeric" data-n="brightness" aria-label="Яскравість числом">
        </div>
        <div class="scr-chips">${chips}</div>
      </section>

      <section class="scr-sec">
        <h3>🎨 Колір <span class="scr-rgbnow"><span class="scr-sw sm" data-el="rgbSw"></span><span data-el="rgbNow"></span></span></h3>
        ${channels}
      </section>

      <section class="scr-sec">
        <h3>Пресети</h3>
        <div class="scr-presets">${presetBtns}</div>
      </section>

      <section class="scr-sec">
        <h3>🎯 Калібровка</h3>
        <button type="button" class="scr-switch" role="switch" data-el="cal" aria-checked="false">
          <span class="scr-knob"></span><span data-el="calText">Вимкнено</span>
        </button>
      </section>

      <section class="scr-sec">
        <h3>⚡ Кнопки <button type="button" class="ghost sm scr-bedit" data-a="bedit">✎ Змінити</button></h3>
        <div class="scr-btns" data-el="btns"></div>
        <div class="scr-bform" data-el="bform" hidden></div>
        <details class="scr-remote" data-el="remote">
          <summary>🔘 Брелок і ⌨ клавіші — тиснути, не підходячи до сайту</summary>
          <div class="scr-rem" data-el="tagBox"></div>
          <div class="scr-rem" data-el="keyBox"></div>
        </details>
      </section>

      <section class="scr-sec">
        <h3>🔬 Вимір кольору</h3>
        <div class="scr-mrow">
          <button type="button" class="scr-measure" data-a="measure">🔬 Виміряти колір</button>
          <button type="button" class="ghost" data-a="mcancel" hidden>✕ Скасувати</button>
          <span class="scr-mstate" data-el="mstate"></span>
        </div>
        <div class="muted small scr-mhint">Вимір може тривати довго — на малій яскравості особливо; сайт чекає, скільки треба.</div>
        <div class="scr-mres" data-el="mres"></div>
        <ol class="scr-mlist" data-el="mlist"></ol>
      </section>

      <details class="scr-conn">
        <summary>🔌 Підключення програми екрана</summary>
        <p class="muted small">Програма входить ключем, не акаунтом. Ключ бачить лише адмін; новий ключ — і старий одразу перестає пускати.
          Як слухати зміни, писати температуру й відповідати на вимір — <a href="${DOC}" target="_blank" rel="noopener">інструкція</a>.</p>
        <div class="scr-kv"><span class="scr-k">Ключ</span><code data-el="key"></code>
          <button type="button" class="ghost" data-a="eye">👁</button>
          <button type="button" class="ghost" data-a="copy" data-what="key">📋</button>
          <button type="button" class="ghost" data-a="newkey">🔄 Новий ключ</button></div>
        <div class="scr-kv"><span class="scr-k">WebSocket</span><code data-el="ws"></code>
          <button type="button" class="ghost" data-a="copy" data-what="ws">📋</button></div>
        <div class="scr-kv"><span class="scr-k">Опитування</span><code data-el="poll"></code>
          <button type="button" class="ghost" data-a="copy" data-what="poll">📋</button></div>
        <div class="scr-kv"><span class="scr-k">Звіт (POST)</span><code data-el="post"></code>
          <button type="button" class="ghost" data-a="copy" data-what="post">📋</button></div>
      </details>
    </div>`;
  }

  const urls = (key) => {
    const k = encodeURIComponent(key || '');
    return {
      key: key || '',
      ws: location.origin.replace(/^http/, 'ws') + '/api/screen/ws?key=' + k,
      poll: location.origin + '/api/screen/device?key=' + k + '&since=<rev>',
      post: location.origin + '/api/screen/device?key=' + k,
    };
  };
  const mask = (s) => (showKey ? s : s.replace(/key=[^&]*/, 'key=••••••'));

  function paint() {
    if (!open() || !view || !view.state) return;
    const s = view.state;
    const d = view.device || {};
    const set = (sel, v) => { const el = q(sel); if (el && document.activeElement !== el && !held.has(el.dataset.f || el.dataset.n)) el.value = v; };
    set('[data-f="brightness"]', brToPos(s.brightness));
    set('[data-n="brightness"]', s.brightness);
    for (const [f] of CH) { set(`[data-f="${f}"]`, s[f]); set(`[data-n="${f}"]`, s[f]); }
    q('[data-f="brightness"]').setAttribute('aria-valuetext', String(s.brightness));
    box.querySelectorAll('[data-br]').forEach((b) => b.classList.toggle('on', +b.dataset.br === s.brightness));
    const active = presetOf(s);
    box.querySelectorAll('[data-preset]').forEach((b) => {
      const on = !!active && b.dataset.preset === active.id;
      b.classList.toggle('on', on);
      b.setAttribute('aria-pressed', on ? 'true' : 'false');
    });
    q('[data-el="rgbSw"]').style.setProperty('--sw', rgbCss(s));
    q('[data-el="rgbNow"]').innerHTML = colorText(s);

    const cal = q('[data-el="cal"]');
    cal.setAttribute('aria-checked', s.calibration ? 'true' : 'false');
    cal.classList.toggle('on', !!s.calibration);
    q('[data-el="calText"]').textContent = s.calibration ? 'Увімкнено' : 'Вимкнено';

    // «плитка» — як приблизно виглядає екран: колір із R/G/B, яскравість — світлом
    const tile = q('[data-el="tile"]');
    tile.style.setProperty('--sw', rgbCss(s));
    tile.style.setProperty('--lit', String(0.12 + 0.88 * s.brightness / 100));
    tile.classList.toggle('cal', !!s.calibration);
    q('[data-el="now"]').innerHTML = `☀ <b>${s.brightness}</b> · 🎨 <b>${colorText(s)}</b>`
      + (s.calibration ? ' · 🎯 <b>калібровка</b>' : '');

    const on = q('[data-el="online"]');
    on.classList.toggle('ok', !!d.online);
    on.textContent = d.online ? '🟢 Екран на зв\'язку' : '⚪ Екрана не чути' + (d.seenAt ? ' — востаннє ' + when(d.seenAt) : ' — ще жодного разу');
    q('[data-el="who"]').textContent = s.updatedAt ? `зміна №${s.rev} · ${s.by || ''} · ${when(s.updatedAt)}` : 'ще нічого не міняли';

    paintTemp();
    paintButtons();
    paintMeasure(s);

    const u = urls(view.key);
    q('[data-el="key"]').textContent = showKey ? u.key : '••••••••••••';
    q('[data-el="ws"]').textContent = mask(u.ws);
    q('[data-el="poll"]').textContent = mask(u.poll);
    q('[data-el="post"]').textContent = mask(u.post);
    q('[data-a="eye"]').textContent = showKey ? '🙈' : '👁';
  }

  function paintTemp() {
    const t = view.temperature;
    const boxT = q('[data-el="tempBox"]');
    // стара (понад 2 хв) — сіра: програма замовкла, показуємо останнє відоме
    boxT.classList.toggle('stale', !t || Date.now() - new Date(t.at).getTime() > 120000);
    q('[data-el="temp"]').textContent = t ? num(t.value, 1) + ' °C' : '—';
    q('[data-el="tempAt"]').textContent = t ? 'о ' + when(t.at, true) : 'програма ще не писала';
  }

  /// «0:42», «12:05» — скільки минуло від <paramref name="from"/> до <paramref name="to"/> (типово — до зараз).
  function span(from, to) {
    const s = Math.max(0, Math.floor(((to ? new Date(to).getTime() : Date.now()) - new Date(from).getTime()) / 1000));
    return Math.floor(s / 60) + ':' + String(s % 60).padStart(2, '0');
  }

  /// Рядок «📏 Екран міряє… 0:42» — щосекунди, поки висить запит (вимір буває довгим).
  function paintWait() {
    const st = q('[data-el="mstate"]');
    if (!st || !view || !view.state) return;
    const ask = view.state.measure;
    const online = view.device && view.device.online;
    st.classList.toggle('wait', !!ask);
    st.textContent = !ask ? ''
      : (online ? `📏 Екран міряє… ${span(ask.at)}` : `⏳ Екрана не чути — виміряє, щойно підключиться · ${span(ask.at)}`) + ` · запит №${ask.id}`;
  }

  function paintMeasure(s) {
    const ask = s.measure;
    const btn = q('[data-a="measure"]');
    if (!btn.classList.contains('busy')) btn.textContent = ask ? '🔬 Виміряти заново' : '🔬 Виміряти колір';
    q('[data-a="mcancel"]').hidden = !ask;
    paintWait();
    if (ask && !tick) {
      tick = setInterval(() => {
        if (!open() || !view || !view.state || !view.state.measure) { clearInterval(tick); tick = 0; return; }
        paintWait();
      }, 1000);
    }
    const list = view.measures || [];
    const top = list[0];
    const res = q('[data-el="mres"]');
    if (!top) {
      res.innerHTML = '<span class="muted small">Ще не міряли. Натисни — програма екрана виміряє й пришле x, y і температуру кольору.</span>';
    } else {
      res.innerHTML = `<span class="scr-mdot" style="background:${xyCss(top.x, top.y)}"></span>`
        + `<span class="scr-mval"><b>x</b> ${num(top.x, 4)}</span><span class="scr-mval"><b>y</b> ${num(top.y, 4)}</span>`
        + `<span class="scr-mval scr-mk">${Math.round(top.k)} K</span>`
        + (top.lum != null ? `<span class="scr-mval">☀ ${lumText(top.lum)} <b>кд/м²</b></span>` : '')
        + `<span class="muted small scr-mwhen">${top.id ? '№' + top.id + ' · ' : ''}${when(top.at, true)}`
        + `${top.askedAt ? ' · міряло ' + span(top.askedAt, top.at) : ''} · ${showsWhat(top)}</span>`
        + (top.changed ? '<span class="scr-mwarn">⚠ поки міряло, налаштування екрана міняли — вимір про те, що було на старті</span>' : '');
      if (fresh && fresh === top.at) {
        fresh = 0;
        res.classList.remove('flash');
        void res.offsetWidth;
        res.classList.add('flash');
      }
    }
    q('[data-el="mlist"]').innerHTML = list.slice(1, 10).map((m) =>
      `<li><span class="scr-mdot sm" style="background:${xyCss(m.x, m.y)}"></span>`
      + `<span>${num(m.x, 4)}, ${num(m.y, 4)}</span><b>${Math.round(m.k)} K</b>`
      + (m.lum != null ? `<span>☀ ${lumText(m.lum)} кд/м²</span>` : '')
      + `<span class="muted">${when(m.at, true)} · ${showsWhat(m)}${m.changed ? ' · ⚠ міняли під час виміру' : ''}</span></li>`).join('');
  }

  // Яскравість з колориметра: мале — з десятими, велике — цілим
  function lumText(v) { return v < 100 ? num(v, v < 10 ? 2 : 1) : String(Math.round(v)); }

  // =============================================================================================
  // ⚡ Свої кнопки
  // =============================================================================================

  const buttons = () => (view && view.buttons) || [];
  const btnName = (id) => { const b = buttons().find((x) => x.id === id); return b ? b.name : null; };
  const FROM = { site: '', tag: ' · брелоком', key: ' · клавішею' };

  /// Натиснули свою кнопку (from: site | tag | key). Брелок пищить: коротко — сайт прийняв, довго — ні.
  async function press(id, from, el) {
    if (!o || o.me.role !== 'admin') return;
    if (!btnName(id)) { tagBeep('err'); o.toast('Нема такої кнопки — мабуть, її прибрали. Признач іншу', 'err'); return; }
    if (el) { el.classList.remove('hit'); void el.offsetWidth; el.classList.add('hit'); }
    try {
      const r = await o.api('POST', '/api/screen/press', { id, from });
      take(r);
      if (from === 'tag') {
        tagBeep('ok');
        const b = (r.buttons || []).find((x) => x.id === id);
        if (b && b.last) tagSeqs.add(b.last.seq);
      } else if (from === 'key' && !open()) o.toast('⚡ ' + btnName(id));
    } catch (e) {
      if (from === 'tag') tagBeep('err');
      o.toast('Кнопка не натиснулась: ' + e.message, 'err');
    }
  }

  /// Програма відповіла на натиск із брелока помилкою — брелок пищить довго (тихо прийняте не лишається непоміченим)
  function checkTagResults() {
    if (!tagSeqs.size) return;
    for (const b of buttons()) {
      const l = b.last;
      if (!l || !tagSeqs.has(l.seq) || l.ok == null) continue;
      tagSeqs.delete(l.seq);
      if (l.ok === false) tagBeep('err');
    }
  }

  function resultText(b) {
    const l = b.last;
    if (!l) return '<span class="muted">ще не тиснули</span>';
    const by = FROM[l.from] || '';
    if (l.ok === true) return `<span class="scr-bok">✓ ${esc(l.text || 'виконано')}</span> <span class="muted">· ${when(l.doneAt || l.at, true)}${by}</span>`;
    if (l.ok === false) return `<span class="scr-bbad">✕ ${esc(l.text || 'не вийшло')}</span> <span class="muted">· ${when(l.doneAt || l.at, true)}${by}</span>`;
    const stale = Date.now() - new Date(l.at).getTime() > ((view && view.pressStaleSec) || 300) * 1000;
    if (stale) return `<span class="scr-bbad">⌛ програма не забрала</span> <span class="muted">· ${when(l.at, true)}${by}</span>`;
    const online = view.device && view.device.online;
    return `<span class="scr-bwait">${online ? '⏳ чекаю, що скаже програма' : '⏳ Екрана не чути — виконає, щойно підключиться'}</span>`
      + ` <span class="muted">· ${when(l.at, true)}${by}</span>`;
  }

  function paintButtons() {
    const list = buttons();
    const wrap = q('[data-el="btns"]');
    if (!wrap) return;
    const sig = JSON.stringify(list.map((b) => [b.id, b.name]));
    if (sig !== btnSig) {
      btnSig = sig;
      wrap.innerHTML = list.length
        ? list.map((b) => `<div class="scr-bt"><button type="button" class="scr-bbig" data-press="${esc(b.id)}">${esc(b.name)}</button>`
          + `<div class="scr-bres small" data-res="${esc(b.id)}"></div></div>`).join('')
        : '<span class="muted small">Кнопок нема — «✎ Змінити» → «＋ Кнопка».</span>';
      if (q('[data-el="remote"]').open) paintRemote();
    }
    for (const b of list) {
      const el = wrap.querySelector(`[data-res="${CSS.escape(b.id)}"]`);
      if (el) el.innerHTML = resultText(b);
    }
    checkTagResults();
  }

  /// «✎ Змінити»: назви, порядок, нові й прибрані — зберігаємо весь список одразу
  function paintForm() {
    const f = q('[data-el="bform"]');
    q('[data-a="bedit"]').textContent = editing ? '✕ Не міняти' : '✎ Змінити';
    f.hidden = !editing;
    if (!editing) { f.innerHTML = ''; return; }
    f.innerHTML = editing.map((b, i) => `<div class="scr-brow">
        <input type="text" maxlength="40" data-i="${i}" value="${esc(b.name)}" placeholder="📸 Знімок" aria-label="Назва кнопки">
        <code class="scr-bid" title="Так кнопку знає програма">${b.id ? esc(b.id) : 'нова'}</code>
        <button type="button" class="ghost sm" data-up="${i}" ${i ? '' : 'disabled'} aria-label="Вище">↑</button>
        <button type="button" class="ghost sm" data-del="${i}" aria-label="Прибрати">✕</button>
      </div>`).join('')
      + `<div class="scr-brow">
        <button type="button" class="ghost" data-a="badd" ${editing.length >= 12 ? 'disabled' : ''}>＋ Кнопка</button>
        <button type="button" class="scr-measure" data-a="bsave">💾 Зберегти</button>
      </div>
      <div class="muted small">Програма розрізняє кнопки за id (b1, b2…), не за назвою: перейменовуй сміливо. Прибрана кнопка
        свого id більше не віддасть — нова отримає наступний.</div>`;
  }

  function onFormClick(e) {
    const t = e.target.closest('button');
    if (!t || !editing) return;
    if (t.dataset.up) { const i = +t.dataset.up; [editing[i - 1], editing[i]] = [editing[i], editing[i - 1]]; paintForm(); return; }
    if (t.dataset.del) { editing.splice(+t.dataset.del, 1); paintForm(); return; }
    if (t.dataset.a === 'badd') {
      editing.push({ id: '', name: '' });
      paintForm();
      const ins = q('[data-el="bform"]').querySelectorAll('input');
      if (ins.length) ins[ins.length - 1].focus();
      return;
    }
    if (t.dataset.a === 'bsave') {
      const body = { buttons: editing.map((b) => ({ id: b.id || null, name: b.name.trim() })) };
      if (body.buttons.some((b) => !b.name)) { o.toast('Дай кожній кнопці назву', 'err'); return; }
      o.busy(t, '…', async () => {
        try { take(await o.api('POST', '/api/screen/buttons', body)); editing = null; paintForm(); o.toast('Кнопки збережено'); }
        catch (err) { o.toast(err.message, 'err'); }
      });
    }
  }

  // ---- налаштування цього пристрою: брелок і клавіші (localStorage, як P.pref у Падельні) ----
  function pref(key, val) {
    const k = 'screen.' + key;
    try {
      if (val === undefined) { const v = localStorage.getItem(k); return v == null ? null : JSON.parse(v); }
      localStorage.setItem(k, JSON.stringify(val));
    } catch { /* приватне вікно — просто не пам'ятаємо */ }
    return val;
  }

  // ---- 🔘 Bluetooth-брелок: той самий модуль, що в Падельні, з одним брелоком (місце 0) ----
  const tags = () => window.HTagHost && window.HTagHost.tags;
  function loadTags() {
    if (tagsLoad) return tagsLoad;
    window.HTagHost = window.HTagHost || { pref };
    tagsLoad = new Promise((res) => {
      const sc = document.createElement('script');
      sc.src = '/padel/tags.js';
      sc.onload = () => {
        const T = tags();
        if (T) {
          T.onPress = (t, two) => onTagPress(two);
          T.onChange = () => { if (open() && q('[data-el="remote"]').open) paintRemote(); };
        }
        res(T);
      };
      sc.onerror = () => res(null);
      document.head.appendChild(sc);
    });
    return tagsLoad;
  }
  const tagMap = () => Object.assign({ one: (buttons()[0] || {}).id || null, two: null }, pref('tagMap') || {});
  function tagBeep(kind) { const T = tags(); if (T) T.beep(0, kind); }

  async function onTagPress(two) {
    if (!view || !view.buttons) await reload();   // Екран ще не відкривали — спершу дізнатись кнопки
    const id = tagMap()[two ? 'two' : 'one'];
    if (!id) { tagBeep('err'); o.toast(two ? 'На «два швидкі» брелока кнопки не призначено' : 'Брелоку не призначено кнопку', 'err'); return; }
    press(id, 'tag');
  }

  function paintRemote() {
    if (!open()) return;
    paintTagBox();
    paintKeyBox();
  }

  function paintTagBox() {
    const el = q('[data-el="tagBox"]');
    const T = tags();
    if (!T) { el.innerHTML = '<h4>🔘 Брелок</h4><span class="muted small">Завантажую…</span>'; return; }
    if (!T.ok) {
      el.innerHTML = '<h4>🔘 Брелок</h4><span class="muted small">' + (T.ios
        ? 'На айфоні сторінка не вміє Bluetooth — брелок під’єднується з Chrome на Android чи з Chrome/Edge на компі.'
        : 'Цей браузер не вміє Bluetooth зі сторінки — потрібен Chrome чи Edge (Android або комп).') + '</span>';
      return;
    }
    const s = T.slot(0);
    const st = !s ? '<span class="muted">не під’єднано</span>'
      : s.state === 'on' ? `🟢 <b>${esc(s.name)}</b>${s.bat != null ? ' · 🔋 ' + s.bat + '%' : ''}`
        : s.state === 'link' ? `🔄 під’єдную <b>${esc(s.name)}</b>…`
          : s.state === 'lost' ? `🟠 <b>${esc(s.name)}</b> відпав — пробую ще`
            : `⚪ <b>${esc(s.name)}</b> — тиць «Під’єднати»`;
    const m = tagMap();
    const opts = (sel, none) => (none ? `<option value="">— нічого</option>` : '')
      + buttons().map((b) => `<option value="${esc(b.id)}" ${b.id === sel ? 'selected' : ''}>${esc(b.name)}</option>`).join('');
    el.innerHTML = `<h4>🔘 Брелок</h4>
      <div class="scr-brow">${st}
        <button type="button" class="ghost sm" data-t="pair">${s && s.state === 'on' ? 'Інший' : 'Під’єднати'}</button>
        ${s ? '<button type="button" class="ghost sm" data-t="beep">🔔 Пікнути</button><button type="button" class="ghost sm" data-t="drop">Від’єднати</button>' : ''}
      </div>
      <label class="small"><input type="checkbox" data-t="all"> Свого брелока нема в списку? Показувати всі пристрої поруч</label>
      <div class="scr-brow"><label>Раз — <select data-t="one">${opts(m.one, true)}</select></label>
        <label>Два швидкі — <select data-t="two">${opts(m.two, true)}</select></label></div>
      <div class="muted small">Брелок тримає ця сторінка: закрив вкладку чи згас телефон — брелок не чути. Пік коротко — сайт прийняв,
        довго — не вийшло (або програма відповіла помилкою). Кнопку брелока не тримай: за ~3 с він вимкнеться.</div>`;
  }

  async function onTagClick(e) {
    const b = e.target.closest('[data-t]');
    if (!b || b.tagName !== 'BUTTON') return;
    const T = await loadTags();
    if (!T) return;
    if (b.dataset.t === 'pair') {
      const all = !!q('[data-t="all"]') && q('[data-t="all"]').checked;
      try { await T.pair(0, all); } catch (err) { o.toast(err.message, 'err'); }
      paintRemote();
    } else if (b.dataset.t === 'drop') { T.drop(0); paintRemote(); }
    else if (b.dataset.t === 'beep') T.beep(0, 'hi', true);
  }

  function onTagChange(e) {
    const k = e.target.dataset.t;
    if (k !== 'one' && k !== 'two') return;
    pref('tagMap', Object.assign(tagMap(), { [k]: e.target.value || null }));
  }

  // ---- ⌨ Клавіші: USB-кнопка чи педаль друкує клавішу — ловимо, поки відкрита вкладка Екрана ----
  const keyMap = () => pref('keys') || {};   // { code: id }
  const keyName = (code) => code.replace(/^Key/, '').replace(/^Digit/, '').replace(/^Numpad/, 'Num ');

  function paintKeyBox() {
    const el = q('[data-el="keyBox"]');
    const km = keyMap();
    const rows = buttons().map((b) => {
      const codes = Object.keys(km).filter((c) => km[c] === b.id);
      const k = capturing === b.id ? '<span class="scr-bwait">натисни клавішу… (Esc — скасувати)</span>'
        : codes.length ? codes.map((c) => `<kbd>${esc(keyName(c))}</kbd>`).join(' ') : '<span class="muted">без клавіші</span>';
      return `<div class="scr-brow"><span class="scr-kname">${esc(b.name)}</span> ${k}
        <button type="button" class="ghost sm" data-k="set" data-id="${esc(b.id)}">Призначити</button>
        ${codes.length ? `<button type="button" class="ghost sm" data-k="clear" data-id="${esc(b.id)}" aria-label="Без клавіші">✕</button>` : ''}</div>`;
    }).join('');
    el.innerHTML = `<h4>⌨ Клавіші</h4>${rows || '<span class="muted small">Спершу заведи кнопку.</span>'}
      <div class="muted small">Тиць «Призначити» й натисни кнопку на пристрої — сайт запам’ятає її клавішу (на цьому компі).
        Працює, поки відкрита вкладка Екрана і курсор не в полі вводу.</div>`;
  }

  function onKeyClick(e) {
    const b = e.target.closest('[data-k]');
    if (!b) return;
    if (b.dataset.k === 'set') capturing = capturing === b.dataset.id ? null : b.dataset.id;
    else {
      const km = keyMap();
      for (const c of Object.keys(km)) if (km[c] === b.dataset.id) delete km[c];
      pref('keys', km);
    }
    paintKeyBox();
  }

  function onKey(e) {
    if (capturing) {
      if (!open()) { capturing = null; return; }
      if (['Shift', 'Control', 'Alt', 'Meta'].includes(e.key)) return;
      e.preventDefault();
      e.stopPropagation();
      if (e.key !== 'Escape' && e.code) {
        const km = keyMap();
        for (const c of Object.keys(km)) if (km[c] === capturing) delete km[c];
        km[e.code] = capturing;
        pref('keys', km);
      }
      capturing = null;
      paintKeyBox();
      return;
    }
    if (!open() || e.repeat || e.ctrlKey || e.metaKey || e.altKey || !e.code) return;
    const t = e.target;
    if (t && (t.isContentEditable || /^(INPUT|TEXTAREA|SELECT)$/.test(t.tagName))) return;
    const id = keyMap()[e.code];
    if (!id) return;
    e.preventDefault();
    const el = q(`[data-press="${CSS.escape(id)}"]`);
    press(id, 'key', el);
  }

  function wire() {
    for (const [f, spec] of Object.entries(FIELDS)) {
      const r = q(`[data-f="${f}"]`);
      const n = q(`[data-n="${f}"]`);
      r.addEventListener('pointerdown', () => held.add(f));
      const release = () => { held.delete(f); };
      r.addEventListener('pointerup', release);
      r.addEventListener('pointercancel', release);
      r.addEventListener('blur', release);
      r.addEventListener('input', () => {
        const v = spec.toVal(+r.value);
        n.value = v;
        // по децибелах кілька позицій дають те саме ціле — шлемо лише справжню зміну
        if (!view || !view.state || view.state[f] !== v) push({ [f]: v });
      });
      r.addEventListener('change', release);
      n.addEventListener('change', () => {
        const v = Math.max(0, Math.min(spec.max, Math.round(+n.value || 0)));
        n.value = v;
        r.value = spec.toPos(v);
        push({ [f]: v });
      });
      n.addEventListener('keydown', (e) => { if (e.key === 'Enter') n.blur(); });
    }
    box.querySelectorAll('[data-br]').forEach((b) => b.addEventListener('click', () => push({ brightness: +b.dataset.br })));
    box.querySelectorAll('[data-preset]').forEach((b) => b.addEventListener('click', () => {
      const p = presets().find((x) => x.id === b.dataset.preset);
      if (p) push({ r: p.r, g: p.g, b: p.b });
    }));
    q('[data-el="cal"]').addEventListener('click', () => push({ calibration: !(view && view.state && view.state.calibration) }));
    const mb = q('[data-a="measure"]');
    mb.addEventListener('click', () => {
      const ask = view && view.state && view.state.measure;
      // довгий вимір легко перебити випадковим кліком — тоді все почнеться спочатку
      if (ask && !confirm(`Екран ще міряє (запит №${ask.id}, ${span(ask.at)}). Почати вимір заново?`)) return;
      o.busy(mb, 'питаю…', async () => {
        try { take(await o.api('POST', '/api/screen/measure')); } catch (e) { o.toast(e.message, 'err'); }
      }).then(() => paint());
    });
    const mc = q('[data-a="mcancel"]');
    mc.addEventListener('click', () => o.busy(mc, '…', async () => {
      try { take(await o.api('POST', '/api/screen/measure/cancel')); } catch (e) { o.toast(e.message, 'err'); }
    }).then(() => paint()));
    q('[data-el="btns"]').addEventListener('click', (e) => {
      const b = e.target.closest('[data-press]');
      if (b) press(b.dataset.press, 'site', b);
    });
    q('[data-a="bedit"]').addEventListener('click', () => {
      editing = editing ? null : buttons().map((b) => ({ id: b.id, name: b.name }));
      paintForm();
    });
    q('[data-el="bform"]').addEventListener('click', onFormClick);
    q('[data-el="bform"]').addEventListener('input', (e) => {
      const i = e.target.dataset.i;
      if (i != null && editing && editing[+i]) editing[+i].name = e.target.value;
    });
    const rem = q('[data-el="remote"]');
    rem.addEventListener('toggle', () => { if (rem.open) { loadTags().then(paintRemote); paintRemote(); } });
    q('[data-el="tagBox"]').addEventListener('click', onTagClick);
    q('[data-el="tagBox"]').addEventListener('change', onTagChange);
    q('[data-el="keyBox"]').addEventListener('click', onKeyClick);
    q('[data-a="eye"]').addEventListener('click', () => { showKey = !showKey; paint(); });
    box.querySelectorAll('[data-a="copy"]').forEach((b) => b.addEventListener('click', async () => {
      const text = urls(view && view.key)[b.dataset.what];
      try { await navigator.clipboard.writeText(text); o.toast('Скопійовано'); } catch { o.toast('Не вдалося скопіювати', 'err'); }
    }));
    const nk = q('[data-a="newkey"]');
    nk.addEventListener('click', () => {
      if (!confirm('Новий ключ екрана? Програма зі старим одразу відпаде — доведеться вписати новий.')) return;
      o.busy(nk, '…', async () => {
        try { take(await o.api('POST', '/api/screen/key')); showKey = true; paint(); o.toast('Новий ключ готовий'); } catch (e) { o.toast(e.message, 'err'); }
      });
    });
  }

  window.HScreen = {
    init(opts) {
      o = opts;
      document.addEventListener('keydown', onKey, true);
      // брелок уже під'єднували на цьому пристрої — підхоплюємо одразу, а не аж коли відкриють Екран
      if (pref('tags') && pref('tags').some(Boolean)) loadTags();
    },
    attach(conn) { conn.on('screen', take); },
    renderTab,
  };
})();
