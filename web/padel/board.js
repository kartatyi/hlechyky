'use strict';
// Табло Падельні: живі й недавні матчі, «+ Новий матч», саме табло (3 теми, повний екран, клавіші й пад, хвиля матчу,
// бульбашка Глека, голос на цьому пристрої, годинник оренди, статистика після кінця). Рахунок, подачу, бік, підказки
// й тексти дій рахує сервер (PadelScore) — тут лише показуємо його вид: так два телефони біля корту не розійдуться.
(function () {
  const P = window.Padel, esc = P.esc, T = P.tags;
  const pickOne = (a) => a[Math.floor(Math.random() * a.length)];
  const THEMES = [['glek', 'Глечики', '🏺'], ['court', 'Корт', '🎾'], ['led', 'LED', '💡']];
  const SIDE = { right: 'подає справа', left: 'подає зліва', choice: 'бік обирають приймаючі' };
  // Жарти Глека з макета — на події кроку (гейм із брейком, сет, матч, вирішальне, тайбрейк, серія), не на кожне очко
  const GL = {
    decider: ['Золоте очко! Хто зараз злякається — той миє глеки.', 'Одне очко на все. Дихайте, пательні.', 'Приймаючі, обирайте бік — і не кажіть потім, що сонце заважало.'],
    brk: ['Брейк! Подача — це не гарантія, а пропозиція.', 'Ого, взяли чужу подачу. Глек аплодує ручками.', 'Брейк! Хтось на подачі замріявся про шаурму.'],
    set: ['Сет! Глек наливає компоту переможцям.', 'Сет закрито. Переможені — по воду.', 'Сет! Записую в літопис Глечиків.'],
    match: ['Матч! {w} — сьогодні ви королі пательні.', 'Кінець! {l}, реванш у суботу — Глек уже записав.', 'Матч! {w}, з вас історія для балачок.'],
    streak: ['{w}: {n} очок поспіль. Хтось їх зупиніть.', '{n} підряд! Це вже не падел, це конвеєр.'],
    bagel: ['{l}, на горизонті «бублик». Глек тримає за вас кулачки.'],
    tb: ['Тайбрейк. Нерви — на стіл.', 'Тайбрейк! Тепер кожне очко — як останнє.'],
    clock10: ['Десять хвилин оренди. Останній гейм — грайте так, ніби пательня гаряча.', 'Годинник цокає: ще гейм — і віддаємо корт.'],
    clock0: ['Оренда скінчилась. Глек уже чує, як адміністратор дзвенить ключами.', 'Час вийшов. Дограєте — лише якщо корт ніхто не чекає.'],
  };

  let host = null;
  let mode = 'list';          // list | board
  let curId = null, cur = null, seq = 0;
  let lists = { live: [], recent: [] };
  let tickT = 0, msgT = 0, statsFor = '';
  let gpRun = false;
  const gpPrev = {};

  const $ = (s) => host && host.querySelector(s);
  const visible = () => !!(P.current && P.current.tab && P.current.tab.id === 'board');
  const teamName = (m, t) => ((m.teams && m.teams[t]) || []).map((p) => p.name).join(' і ');
  const slotName = (m, k) => { const p = m.teams[k[0] === 'A' ? 0 : 1][+k[1]]; return p ? p.name : '?'; };
  const canCtl = (m) => !!m && (P.me.admin || (!!P.me.pid && (m.ctl || []).includes(P.me.pid)));
  const fill = (m, s, w, n) => s.replace('{w}', teamName(m, w)).replace('{l}', teamName(m, 1 - w)).replace('{n}', n == null ? '' : n);

  // ------------------------------------------------------------------ список

  async function loadLists() {
    try {
      const [l, r] = await Promise.all([P.api('matches?live=1'), P.api('matches?recent=12')]);
      lists = { live: l.matches || [], recent: r.matches || [] };
    } catch { /* тост уже був */ }
    P.badge('board', lists.live.length || '');
    if (mode === 'list' && host) renderList();
  }

  function cardHtml(m) {
    const over = m.status !== 'live', s = m.state || {};
    const tm = (t) => '<div class="bd-tm' + (over && s.winner === t ? ' w' : '') + '"><span class="tdot ' + (t ? 'b' : 'a') + '"></span><span>'
      + esc(teamName(m, t)) + '</span>' + (over && s.winner === t ? ' 🏆' : '') + '</div>';
    const meta = m.status === 'live'
      ? '<span class="bd-dot"></span>наживо' + (m.startedAt ? ' · ' + P.span(Date.now() - new Date(m.startedAt).getTime()) : ' · ще не почали')
      : m.status === 'abandoned' ? 'скасовано' : (s.winner < 0 ? 'нічия' : 'дограли') + (m.endedAt ? ' · ' + P.when(m.endedAt) : '');
    return '<button type="button" class="bd-card' + (over ? '' : ' live') + '" data-id="' + esc(m.id) + '">' + tm(0) + tm(1)
      + '<div class="bd-sc">' + esc(m.score || '0:0') + '</div><div class="bd-meta">' + meta
      + (m.tour ? ' · 🏆 турнір, корт ' + m.tour.court : '') + (m.by ? ' · веде ' + esc(m.by) : '') + '</div></button>';
  }

  function renderList() {
    const { live, recent } = lists;
    host.innerHTML = '<div class="bd-head"><h2>🎾 Табло</h2><button class="btn pri" data-new>+ Новий матч</button></div>'
      + '<div class="bd-sec"><h3>Зараз на корті</h3>' + (live.length ? '<div class="bd-list">' + live.map(cardHtml).join('') + '</div>'
        : '<div class="card empty"><span class="e">🍳</span>На корті тихо. Глек гріє пательню — заводь матч, а рахунок він покаже великими цифрами.</div>')
      + '</div>'
      + (recent.length ? '<div class="bd-sec"><h3>Нещодавно</h3><div class="bd-list">' + recent.map(cardHtml).join('') + '</div></div>' : '');
  }

  // ------------------------------------------------------------------ новий матч

  function seg(key, opts, val) {
    return '<div class="seg" data-k="' + key + '">' + opts.map(([v, l]) => '<button type="button" data-v="' + esc(v) + '" class="'
      + (String(v) === String(val) ? 'on' : '') + '">' + esc(l) + '</button>').join('') + '</div>';
  }
  /// «19:30» → ISO; час, що вже давно минув, — це завтра (оренда за північ)
  function untilIso(hhmm) {
    if (!hhmm) return null;
    const [h, mi] = hhmm.split(':').map(Number);
    const d = new Date(); d.setHours(h, mi, 0, 0);
    if (d.getTime() < Date.now() - 6 * 3600e3) d.setDate(d.getDate() + 1);
    return d.toISOString();
  }
  const hhmm = (iso) => iso ? new Intl.DateTimeFormat('uk-UA', { timeZone: 'Europe/Kyiv', hour: '2-digit', minute: '2-digit' }).format(new Date(iso)) : '';

  async function openNew(gid) {
    if (!P.me.account && !P.me.admin) { P.toast('Вести рахунок можуть лише акаунти — увійди на головній'); return; }
    const saved = P.pref('rules') || {};
    const R = { mode: saved.mode || 'match', deuce: saved.deuce || 'adv', sets: saved.sets || '1', setTo: saved.setTo || 6, total: saved.total === undefined ? 24 : saved.total };
    let gath = [], g = null, pre = [], first = 'A0';
    try { gath = (await P.api('gatherings')).upcoming || []; } catch { /* без зборів — теж можна */ }
    if (gid) {
      try { g = await P.api('gatherings/' + encodeURIComponent(gid)); } catch { g = null; }
      if (g) { pre = (g.going || []).map((x) => x.pid).slice(0, 4); if (!gath.some((x) => x.id === g.id)) gath.unshift(g); }
    } else {
      // найближчий збір, якщо він сьогодні-зараз — матч, найпевніше, з нього
      const n = gath[0];
      if (n && new Date(n.start).getTime() - Date.now() < 6 * 3600e3) g = n;
    }
    const gOpt = (x) => '<option value="' + esc(x.id) + '"' + (g && g.id === x.id ? ' selected' : '') + '>' + esc(P.when(x.start) + ' · ' + x.place) + '</option>';
    const sh = P.sheet('🎾 Новий матч', '<div class="bd-new">'
      + '<div class="field"><label>Хто грає</label><div id="bnPick"></div></div>'
      + '<div class="bd-teams" id="bnTeams"></div>'
      + '<div class="field" id="bnFirstF"><label>Хто подає першим</label><div id="bnFirst"></div></div>'
      + '<div class="field"><label>Режим</label>' + seg('mode', [['match', 'Матч 15‑30‑40'], ['points', 'Очки (американо)']], R.mode) + '</div>'
      + '<div class="bd-rules">'
      + '<div class="field m-only"><label>При 40:40</label>' + seg('deuce', [['adv', 'Більше‑менше'], ['golden', 'Золоте очко'], ['star', 'Star point']], R.deuce) + '</div>'
      + '<div class="field m-only"><label>Сетів</label>' + seg('sets', [['1', '1'], ['3', '2 з 3'], ['3s', '2 з 3 + СТБ'], ['free', 'Скільки влізе']], R.sets) + '</div>'
      + '<div class="field m-only"><label>Сет до</label>' + seg('setTo', [[6, '6 геймів'], [4, '4 (швидкий)']], R.setTo) + '</div>'
      + '<div class="field p-only"><label>Гра до</label>' + seg('total', [[16, '16'], [21, '21'], [24, '24'], [32, '32'], ['', '⏱ на час']], R.total == null ? '' : R.total) + '</div>'
      + '</div>'
      + '<div class="bd-rules"><div class="field"><label>Збір</label><select class="inp" id="bnG"><option value="">без збору</option>' + gath.map(gOpt).join('') + '</select></div>'
      + '<div class="field"><label>Корт до</label><input class="inp" type="time" id="bnUntil"><span class="muted small" id="bnUntilH"></span></div></div>'
      + '<div class="bd-go"><button type="button" class="btn pri big" id="bnGo">Поїхали →</button></div></div>',
    () => { if (location.hash.startsWith('#board/new')) history.replaceState(null, '', '#board'); });
    const el = sh.el, q = (s) => el.querySelector(s);
    let pids = pre.slice();
    const vis = () => {
      for (const x of el.querySelectorAll('.m-only')) x.hidden = R.mode !== 'match';
      for (const x of el.querySelectorAll('.p-only')) x.hidden = R.mode !== 'points';
      const gs = gath.find((x) => x.id === q('#bnG').value);
      q('#bnUntilH').textContent = gs && !q('#bnUntil').value ? 'як у зборі — до ' + hhmm(gs.until) : '';
    };
    const teams = async () => {
      if (pids.some((p) => P.name(p) === '?')) await P.players.load(true);
      const nm = (i) => pids[i] ? esc(P.name(pids[i])) : '<span class="muted">…</span>';
      q('#bnTeams').innerHTML = '<span class="tdot a"></span>' + nm(0) + ' і ' + nm(1) + '<span class="vs">проти</span><span class="tdot b"></span>' + nm(2) + ' і ' + nm(3);
      const slots = ['A0', 'A1', 'B0', 'B1'], idx = { A0: 0, A1: 1, B0: 2, B1: 3 };
      q('#bnFirstF').hidden = pids.length < 4;
      if (pids.length === 4) {
        q('#bnFirst').innerHTML = '<div class="seg">' + slots.map((s) => '<button type="button" data-first="' + s + '" class="' + (s === first ? 'on' : '') + '">'
          + esc(P.name(pids[idx[s]])) + '</button>').join('') + '</div>';
      }
    };
    const pk = await P.pick(q('#bnPick'), { value: pids, max: 4, numbered: true, hint: 'Перші двоє — одна команда, наступні двоє — друга.', onChange: (v) => { pids = v; teams(); } });
    el.addEventListener('click', (e) => {
      const b = e.target.closest('.seg[data-k] button');
      if (b) {
        const k = b.parentElement.dataset.k, v = b.dataset.v;
        R[k] = k === 'setTo' ? +v : k === 'total' ? (v === '' ? null : +v) : v;
        for (const x of b.parentElement.children) x.classList.toggle('on', x === b);
        vis(); return;
      }
      const f = e.target.closest('[data-first]');
      if (f) { first = f.dataset.first; teams(); }
    });
    q('#bnG').addEventListener('change', vis);
    q('#bnUntil').addEventListener('input', vis);
    q('#bnGo').addEventListener('click', async () => {
      const v = pk.get();
      if (v.length !== 4) { P.toast('Треба четверо: перші двоє — одна команда'); return; }
      P.pref('rules', R);
      const rules = R.mode === 'points' ? { mode: 'points', total: R.total } : { mode: 'match', deuce: R.deuce, sets: R.sets, setTo: +R.setTo };
      const body = { teams: [[v[0], v[1]], [v[2], v[3]]], rules, first };
      if (q('#bnG').value) body.gathering = q('#bnG').value;
      const u = untilIso(q('#bnUntil').value);
      if (u) body.courtUntil = u;
      const go = q('#bnGo'); go.disabled = true;
      let r; try { r = await P.api('matches', body); } catch { go.disabled = false; return; }
      sh.close();
      P.go('board', r.match.id);
    });
    vis(); teams();
  }

  // ------------------------------------------------------------------ табло

  function shell() {
    const th = P.pref('theme') || 'glek';
    // На телефоні рядок керування — іконками (.tx ховається, .ic з'являється), щоб табло влізло в екран
    host.innerHTML = '<div class="bd-bar"><a class="btn sm ghost" href="#board" title="До матчів">←<span class="tx"> Матчі</span></a><span class="grow bd-title" id="bdTitle"></span>'
      + '<span class="bd-watch" id="bdWatch" hidden title="Ти дивишся — керують гравці">👀<span class="tx"> дивишся</span></span>'
      + '<div class="seg" id="bdTheme">' + THEMES.map(([v, l, ic]) => '<button type="button" data-theme="' + v + '" title="' + l + '" class="' + (v === th ? 'on' : '') + '"><span class="ic">' + ic + '</span><span class="tx">' + l + '</span></button>').join('') + '</div>'
      + (T.ok ? '<button type="button" class="btn sm" data-act="tags" id="bdTags" title="Брелоки-пульти біля корту: натиск — очко"></button>' : '')
      + (P.radio.framed ? '<button type="button" class="btn sm" data-act="radio" id="bdRadio"></button>' : '')
      + '<button type="button" class="btn sm" data-act="voice" id="bdVoice"></button>'
      + '<button type="button" class="btn sm" data-act="fs" title="На весь екран — для планшета біля корту">⛶</button></div>'
      + '<div class="board theme-' + esc(th) + '" id="bdBoard">'
      + '<div class="b-top"><div id="bTab"></div><span class="b-status" id="bStatus"></span>'
      + '<span class="b-right"><span class="b-tags" id="bTags"></span><span class="b-clock" id="bClock"></span><span class="b-time" id="bTime">0:00</span></span></div>'
      + '<div class="halves"><div class="half a" data-t="0"><div class="tn" id="tn0"></div><div class="pts" id="pts0">0</div><div class="gms" id="gm0"></div></div>'
      + '<div class="net"></div>'
      + '<div class="half b" data-t="1"><div class="tn" id="tn1"></div><div class="pts" id="pts1">0</div><div class="gms" id="gm1"></div></div></div>'
      + '<div class="b-msg" id="bMsg"></div><div class="b-bar" id="bBar"></div><div class="b-next" id="bNext" hidden></div></div>'
      + '<div class="under"><div class="card glek"><div class="glek-av" id="bdAv">🏺</div><div><b id="bdWho">Дядько Глек</b><div id="bdGlek" class="bd-glek muted"></div></div></div>'
      + '<div class="card"><div class="mom-h"><b>Хвиля матчу</b><span id="bdStreak" class="muted small"></span></div><div id="bdMom" class="mom-bars"></div></div></div>'
      + '<div id="bdAfter"></div>';
    paintRadio();
    paintVoice();
    paintTags();
  }

  /// 📻 Ефір Глечиків під табло (грає головна, над якою Падельня): під голос Глека він тихішає сам (duck).
  function paintRadio() {
    const b = $('#bdRadio'); if (!b) return;
    const s = P.radio.state;
    b.innerHTML = (s === 'connecting' ? '⏳' : '📻') + '<span class="tx"> Радіо</span>';
    b.title = s === 'live' ? 'Радіо Глечиків грає — тиць, щоб вирубити. Коли Глек говорить, воно тихішає'
      : s === 'connecting' ? 'Радіо підключається… Тиць — вирубити' : 'Врубити радіо Глечиків — під голос Глека воно тихішатиме';
    b.classList.toggle('on', s !== 'idle');
  }

  function paintVoice() {
    const b = $('#bdVoice'); if (!b) return;
    const on = !!P.pref('voice');
    b.innerHTML = (on ? '🎙' : '🔇') + '<span class="tx"> Глек</span>';
    b.title = on ? 'Глек говорить на цьому телефоні — що саме казати' : 'Глек мовчить на цьому телефоні — тиць, щоб увімкнути й налаштувати';
    b.classList.toggle('on', on);
  }

  function paint(flash) {
    const m = cur, r = m.rules, s = m.state, pts = r.mode === 'points', log = m.log || [];
    const ctl = canCtl(m), board = $('#bdBoard');
    board.classList.toggle('ro', !ctl);
    $('#bdWatch').hidden = ctl;
    // На телефоні поруч із темами влазить хіба слово — раунд і корт пишемо в рядку правил нижче
    $('#bdTitle').innerHTML = m.tour
      ? '<a href="#tour/' + esc(m.tour.id) + '" title="До турніру" aria-label="До турніру">🏆</a>'
      : '<span class="muted">веде</span> ' + esc(m.by || '');
    let tab;
    if (pts) tab = '<div class="b-info">' + (m.tour ? '🏆 Раунд ' + m.tour.round + ' · корт ' + m.tour.court + ' · ' + (r.total ? 'гра до ' + r.total : 'гра на час')
      : (r.total ? 'Гра до ' + r.total : 'Гра на час') + ' · подача — кожні 4 очки') + '</div>';
    else {
      const open = !s.over;
      const head = s.sets.map((x, i) => '<th>' + (x.stb ? 'СТБ' : 'С' + (i + 1)) + '</th>').join('') + (open ? '<th>' + (s.superTb ? 'СТБ' : 'С' + (s.sets.length + 1)) + '</th>' : '');
      const row = (t) => '<tr><td class="tl"><span class="tdot ' + (t ? 'b' : 'a') + '"></span>' + esc(teamName(m, t)) + '</td>'
        + s.sets.map((x) => '<td>' + x.g[t] + (x.tb ? '<sup>' + x.tb[t] + '</sup>' : '') + '</td>').join('')
        + (open ? '<td class="cur">' + (s.superTb ? s.pts[t] : s.games[t]) + '</td>' : '') + '</tr>';
      tab = '<table class="b-tab"><tr><th></th>' + head + '</tr>' + row(0) + row(1) + '</table>';
    }
    $('#bTab').innerHTML = tab;
    let st = '', sc = '';
    if (m.status === 'abandoned') st = 'Скасовано';
    else if (s.over) st = s.winner < 0 ? 'Нічия' : '🏆 Кінець';
    else if (!log.length) st = ctl && m.server ? 'Подає ' + slotName(m, m.server.slot) + ' · не той — тиць на ім’я' : 'Зараз почнуть';
    else if (m.hint) { st = m.hint.text; sc = m.hint.team === 0 ? 'ta' : m.hint.team === 1 ? 'tb' : ''; }
    else if (!pts && m.label.includes('AD')) { const t = m.label.indexOf('AD'); st = 'Перевага'; sc = t ? 'tb' : 'ta'; }
    else if (s.superTb) st = 'Супертайбрейк';
    else if (s.tb) st = 'Тайбрейк';
    const bs = $('#bStatus'); bs.textContent = st; bs.className = 'b-status ' + sc;
    const srv = m.server;
    for (const t of [0, 1]) {
      const ks = t ? ['B0', 'B1'] : ['A0', 'A1'];
      $('#tn' + t).innerHTML = ks.map((k) => {
        const on = !!srv && srv.slot === k;
        return '<span class="pn' + (on ? ' srv' : '') + '" data-slot="' + k + '"' + (ctl ? ' title="Тиць — цей подає"' : '') + '>'
          + (on ? '<i class="ball"></i>' : '') + '<span>' + esc(slotName(m, k)) + '</span></span>';
      }).join('') + (srv && srv.slot[0] === (t ? 'B' : 'A') ? '<span class="side-txt">' + (SIDE[srv.side] || '') + '</span>' : '');
      // Після кінця матчу очки гейму порожні («0:0») — великими цифрами показуємо сам підсумок: гейми сету або сети
      const fin = s.over && !pts && s.sets.length > 0, multi = s.sets.length > 1;
      const big = fin ? String(multi ? s.won[t] : s.sets[s.sets.length - 1].g[t]) : m.label[t];
      const el = $('#pts' + t), old = el.textContent;
      el.textContent = big;
      if (flash && old !== big) { el.classList.remove('flash'); void el.offsetWidth; el.classList.add('flash'); }
      $('#gm' + t).innerHTML = pts
        ? '<span class="lbl">' + (r.total ? 'очок із ' + r.total : 'очок') + '</span>'
        : fin ? '<span class="lbl">' + (multi ? 'сетів' : 'геймів') + '</span>'
          : '<span class="lbl">гейми</span><b>' + s.games[t] + '</b><span class="dots">' + '●'.repeat(s.won[t] || 0) + '</span>';
      board.querySelector('.half.' + (t ? 'b' : 'a')).classList.toggle('won', s.over && s.winner === t);
    }
    const btn = (a, l, cls, title) => '<button type="button" class="btn sm' + (cls ? ' ' + cls : '') + '" data-act="' + a + '"' + (title ? ' title="' + title + '"' : '') + '>' + l + '</button>';
    let bar = '';
    // ⏳ і ✕ на телефоні — лише значком (.tx ховається): чотири кнопки в один рядок
    if (ctl && m.status === 'live') bar = btn('undo', '↶ Скасувати') + btn('recap', '🗣<span class="tx"> Скільки?</span>', 'ico', 'Глек скаже весь рахунок і хто подає')
      + btn('finish', '🏁<span class="tx"> Завершити</span>', 'ico', 'Завершити матч') + btn('until', '⏳<span class="tx"> Оренда</span>', 'ico', 'Оренда корту')
      + btn('abandon', '✕<span class="tx"> Скасувати матч</span>', 'bad ico', 'Скасувати матч');
    else if (ctl && m.status === 'done' && m.tour) {
      // Матч турніру скінчився: не тупик — назад до таблиці або одразу наступний раунд цього корту на табло
      const nx = nextFor(m);
      bar = btn('undo', '↶<span class="tx"> Повернути матч</span>', 'ico', 'Повернути матч') + btn('tour', '🏆 Таблиця')
        + (nx ? btn('next', '▶ ' + esc(nx.label) + ' на табло', 'pri') : '');
    } else if (ctl && m.status === 'done') bar = btn('undo', '↶ Повернути матч') + btn('again', '↺ Ще раз');
    $('#bBar').innerHTML = bar + '<button type="button" class="btn sm b-fs-only" data-act="fs">⛶ Вийти</button>';
    paintMom();
    clock();
    fit();
    after();
    holdWake();
    autoNext();
  }

  /// Екран не гасне, поки ведеш живий матч: між розіграшами телефон лежить у руці, і будити його перед кожним очком
  /// не годиться. Повний екран і брелоки тримають його й так.
  function holdWake() {
    if (mode === 'board' && visible() && !document.hidden && cur && cur.status === 'live' && canCtl(cur)) P.wake(true);
    else if (!inFs()) unwake();
  }

  // ------------------------------------------------------------------ турнір: наступний раунд цього корту

  let tourOf = null;          // { id, t } — останній вид турніру, з якого цей матч
  /// Наступний раунд на тому самому корті, якщо він уже складений і ще без рахунку: { round, court, label }
  function nextFor(m) {
    const tr = m.tour;
    if (!tourOf || tourOf.id !== tr.id) { loadTour(tr.id); return null; }
    const t = tourOf.t;
    if (!t || t.status !== 'live') return null;
    for (let i = tr.round; i < t.rounds.length; i++) {
      const r = t.rounds[i];
      if (!r.ready) return null;   // мексикано, король, плей-оф — чекають, поки дограють інші корти
      const x = r.matches.find((y) => y.court === tr.court);
      if (x && (x.sa == null || x.sb == null)) {
        const st = { semi: '½ фіналу', final: 'Фінал', third: 'За 3-тє' }[x.stage || r.stage];
        return { round: i + 1, court: tr.court, label: st || 'Раунд ' + (i + 1) };
      }
    }
    return null;
  }
  async function loadTour(id) {
    tourOf = { id, t: null };   // поки вантажиться (чи не вдалось) — лише «🏆 Таблиця», без повторних запитів
    let t; try { t = await P.api('tournaments/' + encodeURIComponent(id)); } catch { return; }
    if (!tourOf || tourOf.id !== id) return;
    if (!tourOf.t) tourOf.t = t;   // подія хаба могла прийти свіжішою
    if (mode === 'board' && cur && cur.tour && cur.tour.id === id && cur.status === 'done') paint(false);
  }
  P.on('tournament', (t) => {
    if (!t || !t.id || !t.rounds || !cur || !cur.tour || cur.tour.id !== t.id) return;
    tourOf = { id: t.id, t };
    if (mode === 'board' && cur.status === 'done') paint(false);
  });

  // ------------------------------------------------------------------ наступний раунд сам

  /// Матч турніру скінчився на очах цього телефона, а раунд дограли всі корти: за 20 с табло саме відкриває наступний
  /// матч цього корту (Глек оголосить пари й подавача) — щоб весь турнір не підходити до телефона. «Стоп» — лишається
  /// кнопка, як раніше.
  const AUTO_S = 20;
  let autoKey = '', autoAt = 0, autoT = 0, endedHere = '';
  function autoNext() {
    const box = $('#bNext'); if (!box) return;
    const m = cur, stop = () => { clearInterval(autoT); autoT = 0; autoAt = 0; box.hidden = true; box.innerHTML = ''; };
    const key = m && m.last ? m.id + ':' + m.last.seq : '';
    const t = tourOf && tourOf.t, tr = m && m.tour;
    const nx = m && tr && m.status === 'done' && canCtl(m) && endedHere === m.id && mode === 'board' ? nextFor(m) : null;
    const round = nx && t && t.rounds[tr.round - 1];
    if (!nx || !round || !round.matches.every((x) => x.sa != null && x.sb != null) || autoKey === 'stop:' + key) { stop(); return; }
    if (autoKey !== key) { autoKey = key; autoAt = Date.now() + AUTO_S * 1000; }
    const x = t.rounds[nx.round - 1].matches.find((y) => y.court === nx.court);
    const nm = (pid) => { const p = (t.players || []).find((q) => q.pid === pid); return p ? p.name : P.name(pid); };
    const side = (u, c) => u.map((pid) => '<span class="nx-p ' + c + '">' + esc(nm(pid)) + '</span>').join('');
    const left = Math.max(0, Math.ceil((autoAt - Date.now()) / 1000));
    box.hidden = false;
    box.innerHTML = '<div class="nx-h"><b>▶ ' + esc(nx.label) + ' через <span id="bNxS">' + left + '</span> с</b>'
      + '<span class="nx-btns"><button type="button" class="btn sm pri" data-auto="now">Зараз ▶</button><button type="button" class="btn sm" data-auto="stop">Стоп</button></span></div>'
      + '<div class="nx-bar"><i id="bNxBar" style="width:' + Math.round(100 * left / AUTO_S) + '%"></i></div>'
      + (x ? '<div class="nx-vs">' + side(x.a, 'a') + '<span class="vs">проти</span>' + side(x.b, 'b') + '</div>' : '');
    clearInterval(autoT);
    autoT = setInterval(() => {
      if (mode !== 'board' || !cur || cur.id !== m.id || !$('#bNext')) { stop(); return; }   // пішли з табло — не тягнемо назад
      const s = Math.max(0, Math.ceil((autoAt - Date.now()) / 1000)), el = $('#bNxS'), bar = $('#bNxBar');
      if (el) el.textContent = s;
      if (bar) bar.style.width = Math.round(100 * s / AUTO_S) + '%';
      // Глек ще договорює (ставка, перерва, хто веде) — хай скінчить, але не довше 15 с
      if (s <= 0 && (audio || vq.length) && Date.now() - autoAt < 15000) return;
      if (s <= 0) { stop(); autoKey = 'stop:' + key; nextOnBoard(); }
    }, 250);
  }
  async function nextOnBoard() {
    const nx = cur && cur.tour && nextFor(cur); if (!nx) return;
    const b = $('#bBar [data-act="next"]'); if (b) b.disabled = true;
    let r; try { r = await P.api('tournaments/' + encodeURIComponent(cur.tour.id) + '/live', { round: nx.round, court: nx.court }); }
    catch { if (b) b.disabled = false; return; }
    P.go('board', r.match.id);
  }

  /// Телефон стоячи: табло — рівно в екран між шапкою й нижніми вкладками (CSS бере --bd-top — де табло починається)
  function fit() {
    const b = $('#bdBoard'); if (!b) return;
    b.style.setProperty('--bd-top', Math.round(b.getBoundingClientRect().top + window.scrollY) + 'px');
  }
  window.addEventListener('resize', () => { if (mode === 'board') fit(); });

  function paintMom() {
    const log = cur.log || [], L = log.slice(-110);
    $('#bdMom').innerHTML = L.length ? L.map((t) => '<i class="' + (t ? 'b' : 'a') + '"></i>').join('')
      : '<span class="muted small">тут видно, хто тисне: жовті вгору, блакитні вниз</span>';
    let n = 0; const last = log[log.length - 1];
    for (let i = log.length - 1; i >= 0 && log[i] === last; i--) n++;
    $('#bdStreak').textContent = log.length ? 'серія ' + n + ' · ' + teamName(cur, last) : '';
  }

  /// Секундомір матчу й годинник оренди — раз на секунду, поки табло на екрані
  function clock() {
    if (!cur || mode !== 'board') return;
    const t = $('#bTime'), c = $('#bClock');
    if (!t) return;
    const a = cur.startedAt ? new Date(cur.startedAt).getTime() : 0;
    if (!a) t.textContent = '0:00';
    else {
      const sec = Math.max(0, Math.floor(((cur.endedAt ? new Date(cur.endedAt).getTime() : Date.now()) - a) / 1000)), p = (x) => String(x).padStart(2, '0');
      t.textContent = sec >= 3600 ? Math.floor(sec / 3600) + ':' + p(Math.floor(sec / 60) % 60) + ':' + p(sec % 60) : Math.floor(sec / 60) + ':' + p(sec % 60);
    }
    if (cur.courtUntil && cur.status === 'live') {
      const left = new Date(cur.courtUntil).getTime() - Date.now();
      // Оренда ще не сьогодні (матч поза збором) — «до кінця оренди 26 год» лише лякає: дрібно, коли саме
      if (left > 3 * 3600e3) { c.textContent = 'оренда до ' + dayTime(cur.courtUntil); c.className = 'b-clock far'; return; }
      c.innerHTML = left > 0 ? '⏳<span class="tx"> до кінця оренди</span> ' + P.span(left) : '⏰ оренда скінчилась';
      c.className = 'b-clock' + (left <= 0 ? ' over' : left <= 10 * 60000 ? ' soon' : '');
    } else { c.textContent = ''; c.className = 'b-clock'; }
  }
  /// «сб 19:30» (київський час)
  function dayTime(iso) {
    const d = new Date(iso);
    return new Intl.DateTimeFormat('uk-UA', { timeZone: 'Europe/Kyiv', weekday: 'short' }).format(d) + ' ' + hhmm(iso);
  }

  function boardMsg(text, ms) {
    const el = $('#bMsg'); if (!el || !text) return;
    el.textContent = text; el.classList.add('show');
    clearTimeout(msgT); msgT = setTimeout(() => el.classList.remove('show'), ms || 2300);
  }
  /// p — частина фрази з сервера: v — чий голос (w — жіночий, r — чийсь запис), by — хто навчив цього Глека
  function glek(text, p) {
    const el = $('#bdGlek'); if (!el) return;
    const v = p && p.v, by = (p && p.by) || '', s = text || '…своїм голосом', wh = $('#bdWho');
    const who = v === 'r' ? by : (v === 'w' ? 'З трибуни' : 'Дядько Глек') + (by ? ' · ✍ ' + by : '');
    if (el.textContent === s && wh.textContent === who) return;
    el.textContent = s; el.classList.remove('pop'); void el.offsetWidth; el.classList.add('pop');
    $('#bdAv').textContent = v === 'w' ? '👩' : v === 'r' ? '🎤' : '🏺';
    wh.textContent = who;
  }
  function glekHello() {
    const m = cur;
    glek(m.status === 'abandoned' ? 'Цей матч скасували. Буває: пательня ще не розігрілась.'
      : m.state.over ? 'Матч скінчено. Цифри — нижче, висновки — кожен сам.'
        : !(m.log || []).length ? (canCtl(m) ? 'Першим подає ' + (m.server ? slotName(m, m.server.slot) : 'хтось') + ' — я вибрав по черзі. Не той — тицни на ім’я.' : 'Зараз почнуть. Сідай зручніше — рахунок оновлюється сам.')
          : canCtl(m) ? 'Рахую разом з вами. Тиць по половині — очко їй.' : 'Дивишся наживо — рахунок оновлюється сам.');
  }

  /// Нова дія (last.seq більший за бачений): повідомлення на табло, жарт Глека, голос. Той самий seq ще раз — це
  /// сервер дослав кліпи, що запізнились, або турнір дописав своє (перерва, хто веде): тоді лише голос.
  function onLast(m, initial) {
    const l = m.last;
    if (!l) return;
    if (initial || l.seq < seq) {
      seq = Math.max(seq, l.seq);
      // Щойно відкритий матч (наступний раунд відкрився сам чи «▶ на табло»): Глек оголошує пари й подавача
      const fresh = initial && l.seq === 1 && (l.events || []).includes('start') && m.createdAt && Date.now() - new Date(m.createdAt).getTime() < 90e3;
      if (fresh) say(l, true); else { vSeq = l.seq; vTaken = partsOf(l).length; }
      return;
    }
    if (l.seq === seq) {
      // Турнір дописав своє до кінця матчу (перерва, хто веде, п’єдестал) — жарт і в бульбашку
      const nj = l.seq === vSeq ? partsOf(l).slice(vTaken).find((p) => p.k === 'joke' || p.k === 'table') : null;
      if (nj) glek(nj.text, nj);
      say(l, false); return;
    }
    seq = l.seq;
    const ev = l.events || [];
    if (ev.includes('match') && m.tour) endedHere = m.id;
    if (ev.length && l.text && !ev.includes('recap')) {
      const long = ev.includes('match') || ev.includes('clock10') || ev.includes('clock0') || ev.includes('abandon');
      boardMsg(l.text, long ? 4200 : ev.includes('undo') ? 1200 : 2300);
    }
    react(m, ev, l.text || '');
    const g = gset(), jokes = partsOf(l).filter((p) => p.k === 'joke' && (p.lv || 1) <= Math.max(1, g.jokes)), joke = jokes.find((p) => p.by) || jokes[0];
    if (joke) glek(joke.text, joke);
    say(l, true);
  }

  function react(m, ev, text) {
    const s = m.state, log = m.log || [], lt = log.length ? log[log.length - 1] : -1;
    const has = (k) => ev.includes(k);
    let gl = null;
    if (has('start')) gl = 'Нова гра! Першим подає ' + (m.server ? slotName(m, m.server.slot) : 'хтось') + '. Не той — тиць на ім’я.';
    else if (has('abandon')) gl = 'Матч скасовано. Глек нічого не бачив і в літопис не пише.';
    else if (has('clock0')) gl = pickOne(GL.clock0);
    else if (has('clock10')) gl = pickOne(GL.clock10);
    else if (has('server')) {
      const o = s.order || [], i = s.srv || 0;
      gl = text + '. Далі по колу: ' + o.slice(i).concat(o.slice(0, i)).map((k) => slotName(m, k)).join(' → ') + '.';
    } else if (has('match')) gl = s.winner < 0 ? 'Нічия. Глек задоволений: ніхто не плаче.' : fill(m, pickOne(GL.match), s.winner);
    else if (has('set') && lt >= 0) gl = fill(m, pickOne(GL.set), lt);
    else if (has('game') && lt >= 0 && /брейк/i.test(text)) gl = fill(m, pickOne(GL.brk), lt);
    if (!gl && has('deuce') && /золоте|star/i.test(text)) gl = pickOne(GL.decider);
    if (!gl && (has('tb') || has('stb'))) gl = pickOne(GL.tb);
    if (!gl && lt >= 0 && !has('undo') && !has('until')) {
      let n = 0; for (let i = log.length - 1; i >= 0 && log[i] === lt; i--) n++;
      if (n === 6 || n === 10) gl = fill(m, pickOne(GL.streak), lt, n);
    }
    if (!gl && has('game') && lt >= 0 && m.rules.mode === 'match' && !s.tb && s.games[1 - lt] === 0 && s.games[lt] === m.rules.setTo - 1) gl = fill(m, pickOne(GL.bagel), lt);
    if (!gl && log.length === 1 && !has('undo')) gl = 'Поїхали! Рахую разом з вами — тиць по половині, і очко її.';
    if (gl) glek(gl);
  }

  // ------------------------------------------------------------------ голос: Глек на корті

  /// Що казати — налаштування цього телефона (говорить один, його й налаштовують). Частини фрази сервер позначає
  /// видом (pt, srv, game…); жарт — ще й рівнем: 1 — і «Коментатор», 2 — лише «На повну». gap — жарт не частіше ніж раз
  /// на стільки очок; must (сікс севен, ооу май, не чує баба, ставка на сметану, чого навчили) паузи не чекає.
  const GK = [['pt', 'Рахунок після кожного очка'], ['srv', 'Хто подає'], ['game', 'Гейм і сет із рахунком'], ['ends', 'Зміна сторін'],
    ['hint', 'Матч-бол, сет-бол, брейк-пойнт'], ['match', 'Старт і кінець матчу, п’єдестал'], ['pairs', 'Нові пари й хто відпочиває'],
    ['table', 'Хто веде після раунду'], ['clock', 'Оренда: «10 хвилин», «скінчилась»']];
  const PRESETS = [['judge', '⚖ Суддя', 0, ['table'], 3], ['comm', '🎙 Коментатор', 1, ['table'], 3], ['full', '🏺 На повну', 2, [], 1]];
  const GAPS = [[1, 'щоочка'], [3, 'раз на 3'], [5, 'раз на 5'], [8, 'раз на 8']];
  function gset() {
    const g = P.pref('glek') || {}, jokes = g.jokes == null ? 1 : +g.jokes;
    return { jokes, off: Array.isArray(g.off) ? g.off : ['table'], gap: +g.gap || (jokes === 2 ? 1 : 3), w: g.w !== false, fan: g.fan !== false };
  }
  const presetOf = (g) => (PRESETS.find((x) => x[2] === g.jokes && x[3].length === g.off.length && x[3].every((k) => g.off.includes(k))) || [])[0] || '';
  const wants = (p, g) => p.k === 'ask' || (p.k === 'joke' ? (p.lv || 1) <= g.jokes && (g.w || p.v !== 'w') && due(p, g) : !g.off.includes(p.k));
  /// Чи минула пауза від минулого жарту. Кличемо раз на жарт: дозволений — той, від якого рахуємо далі.
  let jokeAt = -99;
  function due(p, g) {
    const n = ((cur && cur.log) || []).length;
    if (jokeAt > n) jokeAt = n;   // очко скасували
    if (!p.must && g.gap > 1 && n - jokeAt < g.gap) return false;
    jokeAt = n;
    return true;
  }
  const partsOf = (l) => !l || !l.say ? [] : l.say.parts || [{ k: 'pt', text: l.say.text, clip: l.say.clip }];

  /// Черга частин: грають по одній, щойно кліп є (сервер досилає той самий seq з кліпами). Нова дія перебиває стару
  /// фразу (крім годинника оренди — той стає в чергу); частина без кліпа довше 7 с — пропускаємо.
  let audio = null, vq = [], vSeq = 0, vTaken = 0, vHead = 0, vT = 0;
  function stopVoice() { vq = []; clearTimeout(vT); vT = 0; hushWake(); if (audio) { try { audio.pause(); } catch { /* */ } audio = null; duck(false); } }

  /// Слабка Bluetooth-колонка: після кількох секунд тиші телефон закриває потік до неї й відкриває знову за 0,5–1,5 с —
  /// якраз на перших складах Глека. Налаштування цього телефона (pref 'wake'): knock / chime — за 2 с до фрази стук по
  /// глечику чи «дінь-дон», колонка прокидається на ньому, а тоді вже Глек. Тихий шум («не засинати», «шелест») не
  /// допоміг: колонка має його за тишу, тож у кого він стояв — тепер стук. Телефон закриває потік десь за 3 с тиші,
  /// тому між частинами фрази, одразу після Глека й під радіо будильник мовчить.
  const WAKES = [['off', 'Ні'], ['knock', 'Стук'], ['chime', 'Дзвіночок']];
  const WAKE_LEAD = 2000, WAKE_QUIET = 2500;
  const wakeMode = () => { const w = P.pref('wake'); return w === 'keep' || w === 'hush' ? 'knock' : WAKES.some((x) => x[0] === w) ? w : 'off'; };
  let actx = null, wakeSrc = [], lastSound = 0;
  /// Звук через WebAudio, а не другий <audio>: так він змішується з Глеком, а не перебиває його. Браузер пускає звук
  /// лише після дотику — тому ctx() кличемо й на кожен дотик до табло (там він і «розмерзає»).
  function ctx() {
    if (!actx) {
      const C = window.AudioContext || window.webkitAudioContext;
      if (!C) return null;
      try { actx = new C(); } catch { return null; }
    }
    if (actx.state === 'suspended') actx.resume().catch(() => { /* ще не було дотику */ });
    return actx.state === 'closed' ? null : actx;
  }
  function noise(c, sec, amp) {
    const b = c.createBuffer(1, Math.round(c.sampleRate * sec), c.sampleRate), d = b.getChannelData(0);
    for (let i = 0; i < d.length; i++) d[i] = (Math.random() * 2 - 1) * amp;
    return b;
  }
  function hushWake() { for (const s of wakeSrc) { try { s.stop(); } catch { /* */ } } wakeSrc = []; }
  /// Будильник перед фразою: скільки мс чекати з голосом (0 — не треба).
  function wakeLead() {
    const w = wakeMode();
    if (w === 'off' || P.radio.state === 'live' || Date.now() - lastSound < WAKE_QUIET) return 0;
    const c = ctx(); if (!c) return 0;
    hushWake();
    const t0 = c.currentTime, sec = WAKE_LEAD / 1000;
    // під усім — шелест із м’яким наростом: колонка прокидається вже на ньому
    const n = c.createBufferSource(), ng = c.createGain();
    n.buffer = noise(c, sec, 0.004);
    ng.gain.setValueAtTime(0.0001, t0); ng.gain.exponentialRampToValueAtTime(1, t0 + 0.3);
    ng.gain.setValueAtTime(1, t0 + sec - 0.25); ng.gain.exponentialRampToValueAtTime(0.0001, t0 + sec);
    n.connect(ng); ng.connect(c.destination); n.start(t0); n.stop(t0 + sec);
    wakeSrc.push(n);
    if (w === 'knock') {
      // стук по глині: глухий низ і короткий дзвінкий верх, що швидко гаснуть. Перший будить колонку (його може й не
      // бути чути), решта — «тук… тук-тук» перед самим Глеком
      [[0.03, 0.8], [0.75, 1], [1.2, 0.85], [1.42, 1]].forEach(([at, vol]) => {
        for (const [f, amp, dur] of [[233, 0.5, 0.2], [612, 0.22, 0.11], [1480, 0.1, 0.05]]) {
          const o = c.createOscillator(), g = c.createGain(), t1 = t0 + at;
          o.frequency.setValueAtTime(f * 1.12, t1); o.frequency.exponentialRampToValueAtTime(f, t1 + 0.03);
          g.gain.setValueAtTime(0.0001, t1); g.gain.exponentialRampToValueAtTime(amp * vol, t1 + 0.004);
          g.gain.exponentialRampToValueAtTime(0.0001, t1 + dur);
          o.connect(g); g.connect(c.destination); o.start(t1); o.stop(t1 + dur + 0.02);
          wakeSrc.push(o);
        }
      });
    }
    if (w === 'chime') {
      // «дінь-дон» — мі і до, як оголошення на вокзалі; пізно, бо перші пів секунди колонка ще може спати
      [[659.25, 0.6], [523.25, 1.1]].forEach(([f, at]) => {
        const o = c.createOscillator(), o2 = c.createOscillator(), g = c.createGain(), g2 = c.createGain();
        o.frequency.value = f; o2.frequency.value = f * 2; g2.gain.value = 0.25;
        g.gain.setValueAtTime(0.0001, t0 + at); g.gain.exponentialRampToValueAtTime(0.22, t0 + at + 0.015);
        g.gain.exponentialRampToValueAtTime(0.0001, t0 + at + 0.85);
        o.connect(g); o2.connect(g2); g2.connect(g); g.connect(c.destination);
        o.start(t0 + at); o2.start(t0 + at); o.stop(t0 + at + 0.9); o2.stop(t0 + at + 0.9);
        wakeSrc.push(o, o2);
      });
    }
    return WAKE_LEAD;
  }
  /// Радіо головної під Глеком: «тихіше» — на кожну частину (головна стишує за 0,2 с, тож перша частина чекає ці 0,2 с,
  /// якщо радіо грає); «годі» — за 0,7 с після останньої, щоб між частинами однієї фрази музика не підскакувала.
  let ducked = false, duckT = 0;
  function duck(on) {
    clearTimeout(duckT); duckT = 0;
    if (on) { const lead = ducked || P.radio.state !== 'live' ? 0 : 220; ducked = true; P.radio.duck(true); return lead; }
    if (ducked) duckT = setTimeout(() => { duckT = 0; ducked = false; P.radio.duck(false); }, 700);
    return 0;
  }
  function say(l, fresh) {
    if (fresh && l.seq !== vSeq) {
      if (!(l.events || []).every((e) => /^clock/.test(e))) stopVoice();
      vSeq = l.seq; vTaken = 0;
    }
    if (l.seq !== vSeq) return;
    const parts = partsOf(l);
    for (const it of vq) if (it.seq === l.seq && parts[it.i] && parts[it.i].clip) it.clip = parts[it.i].clip;
    if (P.pref('voice')) {
      const g = gset();
      for (let i = vTaken; i < parts.length; i++) {
        if (wants(parts[i], g)) vq.push({ seq: l.seq, i, clip: parts[i].clip, p: parts[i] });
        // Матч виграно — фанфари одразу за «Перемогли …»
        if (!i && g.fan && (l.events || []).includes('match') && cur.state.winner >= 0) vq.push({ seq: l.seq, i: -1, fan: true });
      }
    }
    vTaken = Math.max(vTaken, parts.length);
    pump();
  }
  function pump() {
    clearTimeout(vT); vT = 0;
    if (audio || !vq.length) return;
    const it = vq[0];
    if (it.fan) { vq.shift(); fanfare(() => pump()); return; }
    if (!it.clip) {
      if (!vHead || vHead.it !== it) vHead = { it, at: Date.now() };
      if (Date.now() - vHead.at > 7000) { vq.shift(); pump(); return; }
      vT = setTimeout(pump, 400); return;
    }
    vq.shift();
    if (it.p && it.p.k === 'joke') glek(it.p.text, it.p);
    play(it.clip, () => pump());
  }
  function play(clip, done) {
    let a = null;
    const end = () => { lastSound = Date.now(); if (audio === a) { audio = null; duck(false); } done(); };
    try {
      a = audio = new Audio(clip);
      a.onended = end; a.onerror = end;
      const go = () => { if (audio !== a) return; lastSound = Date.now(); try { const p = a.play(); if (p && p.catch) p.catch(end); } catch { end(); } };
      const lead = Math.max(duck(true), wakeLead());
      if (lead) setTimeout(go, lead); else go();
    } catch { audio = null; duck(false); done(); }
  }

  /// 🎺 «Та-та-та — таа!»: три соль і до-мажор. Мідь — пилка крізь фільтр, що відкривається й гасне; гучність — як у Глека.
  /// Без дотику до сторінки WebAudio мовчить — тоді просто йдемо далі.
  const FAN = [[392, 0, 0.13, 1], [494, 0, 0.13, 0.6], [392, 0.16, 0.13, 1], [494, 0.16, 0.13, 0.6], [392, 0.32, 0.13, 1], [494, 0.32, 0.13, 0.6],
    [523.3, 0.5, 1.35, 0.75], [659.3, 0.5, 1.35, 0.75], [784, 0.5, 1.35, 0.75]];
  function brass(c, out, t0) {
    return FAN.flatMap(([f, at, d, vol]) => {
      const t = t0 + at, g = c.createGain(), lp = c.createBiquadFilter();
      lp.type = 'lowpass';
      lp.frequency.setValueAtTime(500, t); lp.frequency.linearRampToValueAtTime(3200, t + 0.08); lp.frequency.exponentialRampToValueAtTime(900, t + d);
      g.gain.setValueAtTime(0, t); g.gain.linearRampToValueAtTime(vol, t + 0.03);
      g.gain.setValueAtTime(vol, t + d - 0.06); g.gain.linearRampToValueAtTime(0, t + d);
      lp.connect(g); g.connect(out);
      return [-4, 4].map((cents) => {
        const o = c.createOscillator();
        o.type = 'sawtooth'; o.frequency.value = f; o.detune.value = cents;
        o.connect(lp); o.start(t); o.stop(t + d);
        return o;
      });
    });
  }
  function fanfare(done) {
    const c = ctx();
    if (!c || c.state !== 'running') { done(); return; }
    const lead = Math.max(duck(true), wakeLead()) + 30, out = c.createGain();
    out.gain.value = 0.1; out.connect(c.destination);
    const src = brass(c, out, c.currentTime + lead / 1000);
    const a = audio = { pause() { for (const o of src) { try { o.stop(); } catch { /* */ } } } };
    setTimeout(() => { if (audio !== a) return; lastSound = Date.now(); audio = null; duck(false); done(); }, lead + 1900);
  }

  const WAKE_NOTE = {
    off: 'Колонка чує все з першого складу — нічого не треба.',
    knock: 'За 2 с до фрази — «тук… тук-тук» по глечику: колонка прокидається на ньому, і рахунок чути з першого складу.',
    chime: 'За 2 с до фрази — «дінь-дон», а тоді Глек: колонка прокидається на дзвіночку.',
  };
  function glekSheet() {
    leaveFs();
    const sh = P.sheet('🎙 Глек на корті', '<div class="gk-sheet" id="gkBody"></div>');
    const el = sh.el;
    let lastNote = '';
    const draw = () => {
      const g = gset(), on = !!P.pref('voice'), pr = presetOf(g), wk = wakeMode();
      const sw = (k, label, val) => '<label class="gk-sw"><span>' + label + '</span><input type="checkbox" data-gk="' + k + '"' + (val ? ' checked' : '') + '><i></i></label>';
      el.querySelector('#gkBody').innerHTML = sw('voice', '<b>Говорити на цьому телефоні</b>', on)
        + '<div class="gk-rest' + (on ? '' : ' off') + '"><div class="seg gk-pre">' + PRESETS.map(([k, l]) => '<button type="button" data-pre="' + k + '" class="' + (pr === k ? 'on' : '') + '">' + l + '</button>').join('') + '</div>'
        + '<div class="muted small gk-note">' + (g.jokes === 0 ? 'Лише рахунок і оголошення — без жартів.' : g.jokes === 1 ? 'Жарт — на яскравому: мем на рахунок, серія, камбек, подача на всі чотири, глек сметани.' : 'Підколює майже на кожній події, з іменами.') + '</div>'
        + '<div class="gk-gap' + (g.jokes ? '' : ' off') + '"><span>Жарти — не частіше ніж</span><div class="seg gk-pre">'
        + GAPS.map(([k, l]) => '<button type="button" data-gap="' + k + '" class="' + (g.gap === k ? 'on' : '') + '">' + l + '</button>').join('') + '</div>'
        + '<div class="muted small gk-note">«Сікс севен», «ооу май» і «не чує баба» звучать завжди. Придумав свою фразу? <a href="#me/teach" data-teach>Навчи Глека ›</a></div></div>'
        + GK.map(([k, l]) => sw(k, l, !g.off.includes(k))).join('') + sw('joke', 'Жарти й підколки', g.jokes > 0)
        + sw('w', '👩 Жіночий голос', g.w) + sw('fan', '🎺 Фанфари переможцям', g.fan)
        + '<div class="gk-wake"><span>🔈 Колонка з’їдає початок фрази?</span><div class="seg gk-pre">'
        + WAKES.map(([k, l]) => '<button type="button" data-wake="' + k + '" class="' + (wk === k ? 'on' : '') + '">' + l + '</button>').join('') + '</div>'
        + '<div class="muted small gk-note">' + WAKE_NOTE[wk] + '</div></div>'
        + '<div class="gk-test"><button type="button" class="btn sm" data-gktest>▶ Перевірити голос</button><span class="muted small" id="gkTest">' + esc(lastNote) + '</span></div></div>'
        + '<div class="muted small gk-note">Говорить лише той телефон, де це ввімкнено, — тримайте його біля корту гучніше. «🗣 Скільки?» на табло — весь рахунок і хто подає.</div>';
    };
    const save = (g) => { P.pref('glek', g); draw(); };
    el.addEventListener('change', (e) => {
      const c = e.target.closest('[data-gk]'); if (!c) return;
      const k = c.dataset.gk, g = gset();
      if (k === 'voice') { P.pref('voice', c.checked); paintVoice(); if (c.checked) test(); else stopVoice(); draw(); return; }
      if (k === 'joke') { g.jokes = c.checked ? 1 : 0; save(g); return; }
      if (k === 'w' || k === 'fan') { g[k] = c.checked; save(g); return; }
      g.off = c.checked ? g.off.filter((x) => x !== k) : g.off.concat(k);
      save(g);
    });
    el.addEventListener('click', (e) => {
      if (e.target.closest('[data-teach]')) { sh.close(); return; }
      const b = e.target.closest('[data-pre]');
      if (b) { const x = PRESETS.find((y) => y[0] === b.dataset.pre); save(Object.assign(gset(), { jokes: x[2], off: x[3].slice(), gap: x[4] })); return; }
      const gp = e.target.closest('[data-gap]');
      if (gp) { save(Object.assign(gset(), { gap: +gp.dataset.gap })); return; }
      const w = e.target.closest('[data-wake]');
      if (w) {
        // одразу й перевірка: чути, як звучить, а «тиша перед» — щоб шелест чи дзвіночок теж заграли
        P.pref('wake', w.dataset.wake); lastSound = 0; draw();
        if (w.dataset.wake !== 'off') { ctx(); test(); }
        return;
      }
      if (e.target.closest('[data-gktest]')) test();
    });
    let tries = 0;
    // підпис шукаємо щоразу: шторка могла перемалюватись, поки чекали відповідь
    const note = (x) => { lastNote = x; const o = el.querySelector('#gkTest'); if (o) o.textContent = x; };
    async function test() {
      let r; try { r = await (await fetch('/api/padel/voice-test', { credentials: 'same-origin' })).json(); } catch { r = null; }
      if (!r || !r.on) { note(r ? 'Голос на сервері вимкнено' : 'Сервер не відповів'); return; }
      if (!r.clip) {
        note('Глек прочищає горло…');
        if (++tries < 12) setTimeout(test, 700); else note('Не озвучилось — спробуй ще раз');
        return;
      }
      tries = 0;
      note('«' + r.text + '»');
      stopVoice();
      play(r.clip, () => pump());
    }
    draw();
  }

  function apply(m) {
    if (!cur || m.id !== cur.id) return;
    if (cur.last && m.last && m.last.seq < cur.last.seq) return;   // запізнілий старий вид
    cur = m;
    paint(true);
    onLast(m, false);
  }

  /// Дія на табло. Шлемо seq виду, який бачимо: друге «очко» з того самого виду (подвійний тиць, два телефони) сервер
  /// не кладе, а вертає 409 зі свіжим видом — тихо показуємо його (тому свій fetch, а не P.api з тостом). Ту саму дію
  /// ще й блокуємо на час запиту + 350 мс.
  const SEQ_ACTS = ['point', 'undo', 'serve'], busy = {};
  async function act(a, extra) {
    if (!cur || !canCtl(cur)) return null;
    const key = a + ':' + (extra && extra.t != null ? extra.t : '');
    if (busy[key]) return null;
    busy[key] = true;
    const body = Object.assign({ a }, extra || {});
    if (SEQ_ACTS.includes(a) && cur.last) body.seq = cur.last.seq;
    try {
      let res, data = null;
      try {
        res = await fetch('/api/padel/matches/' + encodeURIComponent(cur.id) + '/act', {
          method: 'POST', headers: { 'Content-Type': 'application/json' }, credentials: 'same-origin', body: JSON.stringify(body),
        });
      } catch { P.toast('Нема зв\'язку з сервером', 'bad'); return null; }
      try { data = await res.json(); } catch { /* порожня відповідь */ }
      if (res.status === 409 && data && data.match) { apply(data.match); return null; }
      if (!res.ok || !data || data.ok === false) {
        const msg = (data && data.message) || (res.status === 403 ? 'Це може лише той, хто має право' : 'Щось пішло не так');
        P.toast(msg, 'bad');
        if (inFs()) boardMsg(msg, 2600);
        return null;
      }
      apply(data.match);
      return data.match;
    } finally { setTimeout(() => { delete busy[key]; }, 350); }
  }
  function point(t) {
    if (!cur || !canCtl(cur)) return;
    if (cur.status !== 'live' || cur.state.over) { boardMsg('Гру скінчено: ↶ повернути або ← до матчів'); return; }
    act('point', { t });
  }

  const inFs = () => !!document.fullscreenElement || !!($('#bdBoard') && $('#bdBoard').classList.contains('fake-fs'));
  async function toggleFs() {
    const b = $('#bdBoard'); if (!b) return;
    if (document.fullscreenElement) { try { await document.exitFullscreen(); } catch { /* уже вийшли */ } return; }
    if (b.classList.contains('fake-fs')) { b.classList.remove('fake-fs'); unwake(); return; }
    try { if (!b.requestFullscreen) throw new Error('нема'); await b.requestFullscreen(); }
    catch { b.classList.add('fake-fs'); }   // айфон і вбудовані вікна — табло просто на весь екран сторінки
    P.wake(true);
  }
  async function leaveFs() {
    if (document.fullscreenElement) { try { await document.exitFullscreen(); } catch { /* */ } }
    const b = $('#bdBoard'); if (b) b.classList.remove('fake-fs');
  }

  function confirmSheet(title, text, ok, fn) {
    leaveFs();
    const sh = P.sheet(title, '<p style="margin-top:0">' + text + '</p><div class="bd-go"><button type="button" class="btn" data-no>Ні</button>'
      + '<button type="button" class="btn pri" data-yes>' + esc(ok) + '</button></div>');
    sh.el.querySelector('[data-no]').onclick = sh.close;
    sh.el.querySelector('[data-yes]').onclick = () => { sh.close(); fn(); };
  }

  function untilSheet() {
    leaveFs();
    const sh = P.sheet('⏳ Оренда корту', '<div class="stack"><div class="field"><label>Корт до</label><input class="inp" type="time" id="buT" value="' + esc(hhmm(cur.courtUntil)) + '"></div>'
      + '<p class="muted small" style="margin:0">За 10 хвилин до кінця табло скаже «останній гейм», а на нулі — що оренда скінчилась.</p>'
      + '<div class="bd-go"><button type="button" class="btn" data-off>Вимкнути</button><button type="button" class="btn pri" data-ok>Зберегти</button></div></div>');
    sh.el.querySelector('[data-off]').onclick = () => { sh.close(); act('until', { until: null }); };
    sh.el.querySelector('[data-ok]').onclick = () => { const u = untilIso(sh.el.querySelector('#buT').value); sh.close(); act('until', { until: u }); };
  }

  async function again() {
    const m = cur;
    const body = { teams: m.teams.map((t) => t.map((p) => p.pid)), rules: m.rules };
    if (m.gathering) body.gathering = m.gathering;
    if (m.courtUntil && new Date(m.courtUntil).getTime() > Date.now()) body.courtUntil = m.courtUntil;
    let r; try { r = await P.api('matches', body); } catch { return; }
    P.go('board', r.match.id);
  }

  /// Після кінця — статистика матчу з журналу (сервер рахує): подача/прийом, серії, брейки, вирішальні
  async function after() {
    const box = $('#bdAfter'); if (!box) return;
    if (!cur || cur.status !== 'done') { box.innerHTML = ''; statsFor = ''; return; }
    const key = cur.id + ':' + (cur.last ? cur.last.seq : 0) + ':' + (cur.hr || 0);
    if (statsFor === key) return;
    statsFor = key;
    let st; try { st = await P.api('matches/' + encodeURIComponent(cur.id) + '/stats'); } catch { return; }
    if (!cur || cur.id + ':' + (cur.last ? cur.last.seq : 0) + ':' + (cur.hr || 0) !== key) return;
    const m = cur, pct = (x) => x && x.of ? x.won + ' з ' + x.of + ' <span class="muted small">(' + Math.round(100 * x.won / x.of) + '%)</span>' : '–';
    const val = (x) => typeof x === 'object' ? (x && x.of ? x.won / x.of : -1) : x;
    const row = (label, arr, f) => {
      const a = arr && arr[0], b = arr && arr[1];
      return '<tr><td>' + label + '</td><td class="' + (val(a) > val(b) ? 'w' : '') + '">' + f(a) + '</td><td class="' + (val(b) > val(a) ? 'w' : '') + '">' + f(b) + '</td></tr>';
    };
    const num = (x) => x == null ? '–' : String(x);
    box.innerHTML = '<div class="card bd-stats"><div class="mom-h"><b>📊 Статистика матчу</b><span class="muted small">' + esc(m.score || '') + '</span></div>'
      + '<table class="tbl"><thead><tr><th></th><th><span class="tdot a"></span> ' + esc(teamName(m, 0)) + '</th><th><span class="tdot b"></span> ' + esc(teamName(m, 1)) + '</th></tr></thead><tbody>'
      + row('Взяли на своїй подачі', st.serve, pct) + row('Взяли на прийомі', st.recv, pct) + row('Найдовша серія', st.streak, num)
      + (m.rules.mode === 'match' ? row('Брейки', st.breaks, num) + row('Вирішальні очки', st.golden, num) : '')
      + '</tbody></table>' + heart(st.hr) + '</div>';
    lines(box, st);
  }

  /// ⌚ Пульс із годинників гравців: середній, найвищий і калорії — хто найбільше вкалував
  function heart(list) {
    if (!list || !list.length) return '';
    return '<div class="bd-hr"><div class="muted small">❤️ Пульс за матч — з годинників</div>' + list.map((h) => '<div class="bd-hr-r">'
      + '<span class="tdot ' + (h.team === 1 ? 'b' : 'a') + '"></span><span class="bd-hr-n">' + esc(h.name) + '</span>'
      + '<span class="num">' + h.avg + ' <span class="muted small">сер.</span> · ' + h.max + ' <span class="muted small">макс.</span>'
      + (h.kcal != null ? ' · ' + h.kcal + ' <span class="muted small">ккал</span>' : '') + '</span></div>' + (h.line ? '<div class="bd-hr-c"></div>' : '')).join('') + '</div>';
  }
  /// Під кожним, у кого був годинник, — його лінія, а під нею очки: верхні риски — перша команда, нижні — друга
  function lines(box, st) {
    const has = (st.hr || []).filter((h) => h.line), at = box.querySelectorAll('.bd-hr-c');
    has.forEach((h, i) => P.pulse(at[i], {
      v: h.line.v, step: h.line.step, from: h.line.from, avg: h.avg, max: h.max, points: st.points || [], total: cur.rules.mode === 'points',
      to: st.points && st.points.length ? st.points[st.points.length - 1].s : 0, label: 'Пульс за матч, ' + h.name + ': середній ' + h.avg + ', найвищий ' + h.max,
    }));
  }

  async function openMatch(id) {
    mode = 'board';
    if (curId !== id) { stopVoice(); curId = id; cur = null; seq = 0; statsFor = ''; tourOf = null; vSeq = 0; vTaken = 0; jokeAt = -99; }
    shell();
    let m;
    try { m = await P.api('matches/' + encodeURIComponent(id)); }
    catch { host.innerHTML = '<div class="card empty"><span class="e">🤷</span>Такого матчу нема — може, його вже скасували.<br><a href="#board">← До матчів</a></div>'; return; }
    if (curId !== id || mode !== 'board') return;
    cur = m;
    paint(false);
    onLast(m, true);
    glekHello();
    clearInterval(tickT); tickT = setInterval(clock, 1000);
    if (T.live()) P.wake(true);
  }

  function onClick(e) {
    if (e.target.closest('[data-new]')) { openNew(); return; }
    const card = e.target.closest('.bd-card[data-id]');
    if (card) { P.go('board', card.dataset.id); return; }
    const th = e.target.closest('[data-theme]');
    if (th) {
      P.pref('theme', th.dataset.theme);
      const b = $('#bdBoard'); if (b) b.className = b.className.replace(/theme-\w+/, 'theme-' + th.dataset.theme);
      for (const x of th.parentElement.children) x.classList.toggle('on', x === th);
      return;
    }
    const a = e.target.closest('[data-act]');
    if (a) {
      const k = a.dataset.act;
      if (k === 'fs') toggleFs();
      else if (k === 'tags') tagsSheet();
      else if (k === 'voice') glekSheet();
      else if (k === 'radio') P.radio.toggle();
      else if (k === 'undo') act('undo');
      else if (k === 'recap') act('recap');
      else if (k === 'until') untilSheet();
      else if (k === 'again') again();
      else if (k === 'tour') { if (cur && cur.tour) P.go('tour', cur.tour.id); }
      else if (k === 'next') nextOnBoard();
      else if (k === 'finish') confirmSheet('🏁 Завершити матч?', 'Рахунок ляже як є: перемагає той, у кого більше сетів, далі — геймів (у грі на очки — більше очок). Нічия теж буває. Передумаєте — «↶ Повернути матч».', '🏁 Завершити', () => act('finish'));
      else if (k === 'abandon') confirmSheet('✕ Скасувати матч?', 'Без результату: у рейтинг і статистику він не піде. Це — для матчу, заведеного помилково.', 'Скасувати матч', () => act('abandon'));
      return;
    }
    if (mode !== 'board' || !cur || !canCtl(cur)) return;
    const au = e.target.closest('[data-auto]');
    if (au) {
      const key = cur.last ? cur.id + ':' + cur.last.seq : '';
      autoKey = 'stop:' + key; autoNext();
      if (au.dataset.auto === 'now') nextOnBoard();
      return;
    }
    const pn = e.target.closest('.pn[data-slot]');
    if (pn) { if (cur.status === 'live') act('serve', { slot: pn.dataset.slot }); return; }
    const half = e.target.closest('.half[data-t]');
    if (half) point(+half.dataset.t);
  }

  // Клавіші (кліккер для презентацій — це теж клавіатура): ←/PageUp — першим, →/PageDown — другим, Z — скасувати
  document.addEventListener('keydown', (e) => {
    if (mode !== 'board' || !cur || !visible() || e.repeat) return;
    if (e.key === 'Escape') { const b = $('#bdBoard'); if (b && b.classList.contains('fake-fs')) { b.classList.remove('fake-fs'); unwake(); } return; }
    if (document.querySelector('.pd-sheet-bg') || (e.target.closest && e.target.closest('input,textarea,select'))) return;
    if (e.ctrlKey || e.metaKey || e.altKey) return;
    if (e.key === 'ArrowLeft' || e.key === 'PageUp') { e.preventDefault(); point(0); }
    else if (e.key === 'ArrowRight' || e.key === 'PageDown') { e.preventDefault(); point(1); }
    else if (e.code === 'KeyZ') { e.preventDefault(); act('undo'); }
    else if (e.code === 'KeyS') { e.preventDefault(); act('recap'); }
  });
  document.addEventListener('fullscreenchange', () => { if (!document.fullscreenElement) unwake(); });
  /// Екран можна гасити, лише коли на табло не тиснуть брелоки: згаслий телефон їх не чує
  function unwake() { if (!(mode === 'board' && T.live())) P.wake(false); }

  // Геймпад: LB — очко першим, RB — другим (і хрестовина ←/→), B — скасувати, Y — «Скільки?»
  function gpLoop() {
    const pads = [...(navigator.getGamepads ? navigator.getGamepads() : [])].filter(Boolean);
    if (!pads.length) { gpRun = false; return; }
    const map = [[4, 0], [5, 1], [14, 0], [15, 1], [1, 'undo'], [3, 'recap']];
    // Кермо (передачі КПП — ті самі кнопки 12–18) і пад, коли вікно не в фокусі, очок не дають
    const off = !document.hasFocus();
    for (const p of pads) {
      if (/wheel|racing|pedal|shifter/i.test(p.id || '')) continue;
      for (const [i, a] of map) {
        const pr = !!(p.buttons[i] && p.buttons[i].pressed), k = p.index + ':' + i;
        if (pr && !gpPrev[k] && !off && mode === 'board' && visible() && !document.querySelector('.pd-sheet-bg')) { if (a === 'undo' || a === 'recap') act(a); else point(a); }
        gpPrev[k] = pr;
      }
    }
    requestAnimationFrame(gpLoop);
  }
  window.addEventListener('gamepadconnected', () => { if (!gpRun) { gpRun = true; requestAnimationFrame(gpLoop); } });

  // ------------------------------------------------------------------ брелоки (tags.js)
  // Брелок — пульт команди: натиск — очко їй, два швидкі — скасувати останнє. У відповідь пищить: раз — очко є,
  // двічі — скасовано, довго — не пройшло (табло не відкрите, нема права, матч скінчено, хтось устиг раніше).

  const TEAMS_OF = ['жовтих', 'блакитних'];
  let tagSh = null, allDev = false;
  const hits = {};

  function paintTags() {
    const b = $('#bdTags'), ind = $('#bTags');
    const ss = [T.slot(0), T.slot(1)], on = ss.filter((s) => s && s.state === 'on').length;
    if (b) {
      b.innerHTML = '🔘' + (on ? '<sup class="tg-n">' + on + '</sup>' : '') + '<span class="tx"> Брелоки</span>';
      b.classList.toggle('on', on > 0);
    }
    if (ind) {
      const tip = { on: 'на зв’язку', link: 'під’єднується', lost: 'відпав — шукаю', saved: 'не під’єднано' };
      ind.innerHTML = ss.map((s, t) => s ? '<i class="tg ' + (t ? 'b' : 'a') + ' ' + s.state + '" title="Брелок ' + TEAMS_OF[t] + ': ' + (tip[s.state] || '') + '"></i>' : '').join('');
    }
  }

  function tagsSheet() {
    leaveFs();
    const sh = tagSh = P.sheet('🔘 Брелоки', '<div class="tg-sheet"><div id="tgRows"></div><div class="tg-no" id="tgNo" hidden></div>'
      + '<div class="tg-tools"><button type="button" class="btn sm" data-tg="swap">⇄ Поміняти брелоки командами</button></div>'
      + '<label class="tg-chk"><input type="checkbox" data-tg="beep"' + (P.pref('tagBeep') === false ? '' : ' checked') + '>'
      + '<span>Пікати у відповідь: раз — очко є, двічі — скасовано, довго — не пройшло</span></label>'
      + '<label class="tg-chk"><input type="checkbox" data-tg="all"' + (allDev ? ' checked' : '') + '>'
      + '<span>Свого брелока нема в списку? Показувати всі пристрої поруч</span></label>'
      + '<ul class="tg-help muted small">'
      + '<li>Один натиск — очко своїй команді, два швидкі — скасувати останнє.</li>'
      + '<li>Кнопку не тримай: за ~3 секунди брелок вимкнеться (так само й вмикається).</li>'
      + '<li>Телефон — біля корту, Падельня відкрита на табло: екран сам не згасне. Згаслий телефон брелоків не чує.</li>'
      + '<li>Перезавантажиш сторінку — брелоки, найпевніше, доведеться під’єднати знову.</li>'
      + '<li>Поки це віконце відкрите, натиск лише перевіряє брелок — очок не дає.</li></ul></div>',
    () => { tagSh = null; });
    tagRows();
    T.avail().then((ok) => {
      const no = sh.el.querySelector('#tgNo'); if (!no || ok) return;
      no.hidden = false; no.textContent = 'Bluetooth вимкнений або його нема на цьому пристрої — увімкни його й відкрий віконце ще раз.';
    });
    sh.el.addEventListener('change', (e) => {
      const k = e.target.dataset && e.target.dataset.tg;
      if (k === 'beep') P.pref('tagBeep', e.target.checked);
      else if (k === 'all') allDev = e.target.checked;
    });
    sh.el.addEventListener('click', async (e) => {
      const b = e.target.closest('button[data-tg]'); if (!b) return;
      const k = b.dataset.tg, row = b.closest('[data-t]'), t = row ? +row.dataset.t : 0;
      if (k === 'pair') {
        b.disabled = true;
        try { if (await T.pair(t, allDev)) P.toast('Брелок ' + TEAMS_OF[t] + ' на зв’язку — тисни, перевір'); }
        catch (err) { P.toast(err.message, 'bad'); }
        finally { b.disabled = false; }
      } else if (k === 'drop') T.drop(t);
      else if (k === 'beep1') T.beep(t, 'hi', true);
      else if (k === 'swap') T.swap();
    });
  }

  function tagRows() {
    const box = tagSh && tagSh.el.querySelector('#tgRows'); if (!box) return;
    const b = (k, l, cls) => '<button type="button" class="btn sm' + (cls ? ' ' + cls : '') + '" data-tg="' + k + '">' + l + '</button>';
    box.innerHTML = [0, 1].map((t) => {
      const s = T.slot(t), who = cur ? esc(teamName(cur, t)) : (t ? 'Друга команда' : 'Перша команда');
      let st, btns;
      if (!s) { st = '<span class="muted">без брелока</span>'; btns = b('pair', 'Під’єднати', 'pri'); }
      else if (s.state === 'saved') { st = '<span class="muted">був «' + esc(s.name) + '» — під’єднай знову</span>'; btns = b('pair', 'Під’єднати', 'pri') + b('drop', '✕'); }
      else if (s.state === 'on') { st = '<b class="tg-ok">на зв’язку</b> · «' + esc(s.name) + '»' + (s.bat != null ? ' · 🔋 ' + s.bat + '%' : ''); btns = b('beep1', '🔔<span class="tx"> Пікнути</span>') + b('drop', '✕'); }
      else { st = '<span class="tg-wait">шукаю «' + esc(s.name) + '»…</span>'; btns = b('drop', '✕'); }
      return '<div class="tg-row' + (hits[t] ? ' hit' : '') + '" data-t="' + t + '"><span class="tdot ' + (t ? 'b' : 'a') + '"></span>'
        + '<div class="grow"><b>' + who + '</b><div class="small">' + st + '</div>' + (hits[t] ? '<div class="tg-hit small">👆 ' + hits[t] + '</div>' : '') + '</div>'
        + '<div class="tg-btns">' + btns + '</div></div>';
    }).join('');
  }

  T.onChange = (t, what) => {
    paintTags(); tagRows();
    if (mode !== 'board' || !visible()) return;
    if (what === 'lost') boardMsg('🔘 Брелок ' + TEAMS_OF[t] + ' відпав — шукаю…', 2600);
    else if (what === 'back') boardMsg('🔘 Брелок ' + TEAMS_OF[t] + ' знову на зв’язку', 1600);
    if (what === 'on' || what === 'back') P.wake(true);
  };

  T.onPress = async (t, two) => {
    if (tagSh) {   // віконце брелоків відкрите — лише перевірка, котрий тиснуть
      hits[t] = two ? 'два натиски — на табло це «скасувати»' : 'натиск — на табло це очко';
      tagRows(); T.beep(t, two ? 'undo' : 'ok');
      clearTimeout(hits['t' + t]); hits['t' + t] = setTimeout(() => { delete hits[t]; tagRows(); }, 1800);
      return;
    }
    const no = (msg) => { T.beep(t, 'err'); if (msg) { P.toast(msg); boardMsg(msg, 2400); } };
    if (mode !== 'board' || !cur || !visible()) return no('Брелок: спершу відкрий табло матчу');
    if (document.querySelector('.pd-sheet-bg')) return no('Брелок: спершу закрий віконце на табло');
    if (!canCtl(cur)) return no('Рахунок цього матчу ведуть гравці — тут брелок не рахує');
    if (two) { const m = await act('undo'); T.beep(t, m ? 'undo' : 'err'); return; }
    if (cur.status !== 'live' || cur.state.over) return no('Гру скінчено: ↶ повернути або ← до матчів');
    const m = await act('point', { t });
    T.beep(t, m ? 'ok' : 'err');
  };

  // Браузер відпускає блокування екрана, коли сторінку сховали, — повертаємо, щойно знову видно
  document.addEventListener('visibilitychange', () => {
    if (document.hidden || mode !== 'board' || !visible()) return;
    if (T.live()) P.wake(true); else holdWake();
  });

  P.on('match', (m) => {
    if (!m || !m.id) return;
    const up = (arr) => { const i = arr.findIndex((x) => x.id === m.id); if (i >= 0) arr[i] = m; else arr.unshift(m); };
    if (m.status === 'live') { lists.recent = lists.recent.filter((x) => x.id !== m.id); up(lists.live); }
    else { lists.live = lists.live.filter((x) => x.id !== m.id); up(lists.recent); }
    P.badge('board', lists.live.length || '');
    if (mode === 'list' && host && visible()) renderList();
    if (mode === 'board' && cur && m.id === cur.id) apply(m);
  });
  P.on('radio', paintRadio);
  P.on('reconnected', () => { if (mode === 'board' && curId && visible()) openMatch(curId); else loadLists(); });

  P.tab({
    id: 'board', icon: '🎾', title: 'Табло', order: 1,
    mount(h) {
      host = h; host.addEventListener('click', onClick);
      // дотик — єдиний момент, коли браузер дозволяє звук: тоді й будимо WebAudio для колонки й фанфар (айфону треба click)
      for (const ev of ['pointerdown', 'click']) host.addEventListener(ev, () => { if (P.pref('voice') && (wakeMode() !== 'off' || gset().fan)) ctx(); });
    },
    show(h, arg) {
      host = h;
      if (!arg || arg.startsWith('new')) {
        mode = 'list'; clearInterval(tickT);
        renderList(); loadLists();
        if (arg && arg.startsWith('new')) openNew(arg.startsWith('new:') ? arg.slice(4) : null);
      } else openMatch(arg);
    },
    hide() { mode = 'list'; clearInterval(tickT); leaveFs(); P.wake(false); },
  });
  // Позначка «скільки зараз на корті» — одразу, навіть якщо відкрили іншу вкладку
  setTimeout(loadLists, 0);
})();
