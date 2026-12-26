'use strict';
// ✍ «Навчи Глека» (розділ у «Я»): своя фраза на рахунок чи подію — голосом Глека, жіночим або власним записом до 5 секунд.
// На корті вона звучить раз за вечір, коли випаде нагода; до того її бачать лише автор і адмін. Сервер — PadelTaught.cs.
(function () {
  const P = window.Padel, esc = P.esc;
  /// Подія: ключ сервера, коротка назва, «Прозвучить на корті, …»
  const EVENTS = [
    ['start', 'початок матчу', 'перед першою подачею'],
    ['run5', 'п’ять очок поспіль', 'коли хтось візьме п’ять очок поспіль'],
    ['broken', 'серію перервали', 'коли чиюсь довгу серію перервуть'],
    ['ace', 'подача: 4 з 4', 'коли подавач візьме всі чотири свої подачі'],
    ['zero', 'подача: 0 з 4', 'коли подавач програє всі чотири свої подачі'],
    ['last', 'останній розіграш', 'перед останнім розіграшем'],
    ['end', 'кінець матчу', 'коли матч скінчиться'],
    ['draw', 'нічия', 'коли матч скінчиться нічиєю'],
    ['rest', 'перерва між раундами', 'у перерві між раундами турніру'],
    ['hush', 'довго не подають', 'коли довго ніхто не бере очка'],
    ['undo', 'очко скасували', 'коли скасують очко'],
  ];
  const VOICES = [['glek', '🏺 Глек'], ['polina', '👩 жіночий'], ['own', '🎤 мій запис']];
  const ICON = { glek: '🏺', polina: '👩', own: '🎤' };
  const secs = (n) => String(n).replace('.', ',') + ' с';

  let host = null, data = null, form = null;
  let kind = 'score', voice = 'glek', rec = null;   // rec — свій запис, ще не доданий: { rec, sec, clip }

  // ---------------------------------------------------------------- послухати

  let audio = null, playing = null;   // playing — що грає: 'form' чи id фрази
  function hush() {
    if (audio) { try { audio.pause(); } catch { /* */ } audio = null; P.radio.duck(false); }
    playing = null; marks();
  }
  function marks() {
    if (!host) return;
    for (const b of host.querySelectorAll('[data-tplay]')) { const on = b.dataset.tplay === playing; b.classList.toggle('on', on); b.textContent = (on ? '■' : '▶') + (b.dataset.tplay === 'form' ? ' послухати' : ''); }
  }
  /// get() — посилання на кліп або null, поки сервер озвучує: тоді перепитуємо.
  async function listen(key, get) {
    if (playing === key) { hush(); return; }
    hush();
    playing = key; marks();
    for (let i = 0; i < 14 && playing === key; i++) {
      let clip; try { clip = await get(); } catch { hush(); return; }
      if (playing !== key) return;
      if (clip) {
        const a = audio = new Audio(clip);
        a.onended = a.onerror = () => { if (audio === a) hush(); };
        P.radio.duck(true);
        // айфон пускає звук лише невдовзі після дотику: поки озвучувалось — забув; удруге кліп уже готовий
        a.play().catch((e) => { if (audio !== a) return; hush(); if (e.name === 'NotAllowedError') P.toast('Готово — тицьни ▶ ще раз'); });
        return;
      }
      if (i === 1) P.toast('Глек прочищає горло…');
      await new Promise((r) => setTimeout(r, 700));
    }
    if (playing === key) { hush(); P.toast('Не озвучилось — спробуй ще раз', 'bad'); }
  }

  // ---------------------------------------------------------------- свій запис

  /// MediaRecorder пише в чому вміє браузер (webm/opus, у Safari mp4) — сервер сам обріже тишу й вирівняє гучність.
  const MIMES = ['audio/webm;codecs=opus', 'audio/webm', 'audio/mp4', 'audio/ogg;codecs=opus'];
  let taker = null;   // { stop(toss) }, поки пишемо
  let asked = 0;      // поки браузер питав про мікрофон, могли піти з вкладки чи тицьнути ще раз — тоді той запит уже не наш
  async function record() {
    if (taker) { taker.stop(); return; }
    if (!(navigator.mediaDevices && navigator.mediaDevices.getUserMedia && window.MediaRecorder)) { P.toast('Цей браузер не вміє писати звук', 'bad'); return; }
    hush();
    const my = ++asked;
    let stream;
    try { stream = await navigator.mediaDevices.getUserMedia({ audio: { echoCancellation: true, noiseSuppression: true } }); }
    catch (e) { P.toast(e.name === 'NotAllowedError' ? 'Мікрофон не дозволено — дозволь у браузері й спробуй ще' : 'Мікрофон не відкрився — спробуй ще раз', 'bad'); return; }
    if (my !== asked || voice !== 'own') { stream.getTracks().forEach((t) => t.stop()); return; }
    const type = MIMES.find((m) => MediaRecorder.isTypeSupported(m)), chunks = [], max = (data && data.maxSec) || 5;
    let r, tossed = false, at = Date.now(), tick = 0;
    const free = () => { clearInterval(tick); stream.getTracks().forEach((t) => t.stop()); P.radio.duck(false); taker = null; };
    const fail = () => { free(); paintRec(); P.toast('Запис не почався — спробуй ще раз', 'bad'); };
    try { r = new MediaRecorder(stream, type ? { mimeType: type, audioBitsPerSecond: 96000 } : undefined); }
    catch { try { r = new MediaRecorder(stream); } catch { fail(); return; } }
    r.ondataavailable = (e) => { if (e.data && e.data.size) chunks.push(e.data); };
    r.onstop = async () => {
      free();
      const blob = new Blob(chunks, { type: r.mimeType || 'audio/webm' });
      if (tossed) { paintRec(); return; }
      if (blob.size < 1024) { paintRec(); P.toast('Нічого не записалось — ану ще раз', 'bad'); return; }
      paintRec('обробляю…');
      try { rec = await P.api('phrases/rec', blob); } catch { /* тост уже був */ }
      paintRec();
    };
    taker = { stop(toss) { tossed = !!toss; try { r.stop(); } catch { /* уже стало */ } } };
    P.radio.duck(true);
    rec = null;
    try { r.start(); } catch { fail(); return; }
    paintRec();
    // пів секунди понад міру: тишу на початку сервер однаково зріже
    tick = setInterval(() => {
      const s = (Date.now() - at) / 1000, bar = host && host.querySelector('.tc-bar i');
      if (bar) { bar.style.width = Math.min(100, s / max * 100) + '%'; host.querySelector('.tc-sec').textContent = secs(Math.min(max, s).toFixed(1)); }
      if (s >= max + 0.5 && taker) taker.stop();
    }, 100);
  }
  function paintRec(busy) {
    const el = host && host.querySelector('.tc-rec'); if (!el) return;
    el.innerHTML = '<button type="button" class="btn sm' + (taker ? ' on' : '') + '" data-trec' + (busy ? ' disabled' : '') + '>' + (taker ? '■ Готово' : rec ? '🎤 Ще раз' : '🎤 Записати') + '</button>'
      + (taker ? '<span class="tc-bar"><i></i></span><span class="num muted small tc-sec">0,0 с</span>'
        : '<span class="muted small">' + (busy || (rec ? 'Є запис, ' + secs(rec.sec) : 'до ' + ((data && data.maxSec) || 5) + ' секунд')) + '</span>');
  }

  // ---------------------------------------------------------------- форма

  function mount(el) {
    host = el;
    const seg = (attr, list, on) => '<div class="seg">' + list.map(([k, l]) => '<button type="button" data-' + attr + '="' + k + '" class="' + (k === on ? 'on' : '') + '">' + l + '</button>').join('') + '</div>';
    const line = (label, html, cls) => '<div class="tc-r' + (cls ? ' ' + cls : '') + '"><span class="tc-l">' + label + '</span><div class="tc-c">' + html + '</div></div>';
    el.innerHTML = '<form class="stack tc-form">'
      + line('Коли', seg('tk', [['score', 'рахунок'], ['event', 'подія']], kind)
      + '<span class="tc-sc num"><input class="inp num" name="a" inputmode="numeric" autocomplete="off" maxlength="2" placeholder="7" aria-label="Рахунок одних">:'
      + '<input class="inp num" name="b" inputmode="numeric" autocomplete="off" maxlength="2" placeholder="6" aria-label="Рахунок других"></span>'
      + '<select class="inp tc-ev" name="ev" aria-label="Подія">' + EVENTS.map(([k, l]) => '<option value="' + k + '">' + l + '</option>').join('') + '</select>')
      + line('Хто', seg('tv', VOICES, voice)) + line('', '<div class="row tc-rec"></div>', 'tc-own')
      + line('Що', '<input class="inp tc-text" name="text" autocomplete="off" maxlength="120" aria-label="Що казати">')
      + line('', '<button type="button" class="btn" data-tplay="form">▶ послухати</button><button type="submit" class="btn pri">Додати</button>')
      + '<div class="muted small tc-note"></div></form><div class="tc-list"></div>';
    form = el.querySelector('form');
    el.addEventListener('click', (e) => {
      const k = e.target.closest('[data-tk]'); if (k) { kind = k.dataset.tk; paintForm(); return; }
      const v = e.target.closest('[data-tv]');
      if (v) { voice = v.dataset.tv; if (voice !== 'own' && taker) taker.stop(true); hush(); paintForm(); return; }
      if (e.target.closest('[data-trec]')) { record(); return; }
      const p = e.target.closest('[data-tplay]');
      if (p) { if (p.dataset.tplay === 'form') tryOut(); else { const id = p.dataset.tplay; listen(id, () => clipOf(id)); } return; }
      const d = e.target.closest('[data-tdel]'); if (d) drop(+d.dataset.tdel);
    });
    form.addEventListener('input', note);
    form.addEventListener('submit', add);
    paintForm();
  }

  function paintForm() {
    for (const b of form.querySelectorAll('[data-tk]')) b.classList.toggle('on', b.dataset.tk === kind);
    for (const b of form.querySelectorAll('[data-tv]')) b.classList.toggle('on', b.dataset.tv === voice);
    form.querySelector('.tc-sc').hidden = kind !== 'score';
    form.ev.hidden = kind !== 'event';
    form.querySelector('.tc-own').hidden = voice !== 'own';
    form.text.placeholder = voice === 'own' ? 'Підпис на табло, якщо хочеш' : 'Хто програє — миє пательню';
    paintRec();
    note();
  }
  const digit = (s) => String(s || '').replace(/\D/g, '');
  function note() {
    const a = digit(form.a.value) || '7', b = digit(form.b.value) || '6';
    const when = kind === 'score' ? 'коли випаде ' + a + ':' + b : EVENTS.find((x) => x[0] === form.ev.value)[2];
    form.querySelector('.tc-note').textContent = 'Прозвучить на корті раз за вечір, ' + when + '. До того бачиш її лише ти й адмін. Після\u00a0— видно, чия.';
  }
  const at = () => kind === 'score' ? digit(form.a.value) + ':' + digit(form.b.value) : form.ev.value;

  function tryOut() {
    if (voice === 'own') {
      if (!rec) { P.toast('Спершу запиши голос'); return; }
      listen('form', async () => rec && rec.clip); return;
    }
    const text = form.text.value.trim();
    if (!text) { P.toast('Спершу напиши, що казати'); form.text.focus(); return; }
    const body = { voice, text };
    listen('form', async () => (await P.api('phrases/preview', body)).clip);
  }

  async function add(e) {
    e.preventDefault();
    const text = form.text.value.trim();
    if (kind === 'score' && !(digit(form.a.value) && digit(form.b.value))) { P.toast('На який рахунок? Впиши два числа'); (digit(form.a.value) ? form.b : form.a).focus(); return; }
    if (voice === 'own' && !rec) { P.toast('Спершу запиши голос'); return; }
    if (voice !== 'own' && !text) { P.toast('Спершу напиши, що казати'); form.text.focus(); return; }
    const btn = form.querySelector('[type=submit]'); btn.disabled = true;
    try { await P.api('phrases', { at: at(), voice, text, rec: voice === 'own' ? rec.rec : null }); }
    catch { return; } finally { btn.disabled = false; }
    P.toast('✍ Глек запам’ятав. Тепер — чекаємо нагоди на корті');
    hush();
    form.text.value = ''; rec = null;
    paintForm();
    load();
  }

  // ---------------------------------------------------------------- список

  async function load() {
    try { data = await P.api('phrases'); } catch { return; }
    paintList();
    if (!taker) paintRec();
  }
  async function clipOf(id) {
    const find = () => (data ? data.list : []).find((p) => String(p.id) === id);
    if (find() && !find().clip) await load();
    return find() ? find().clip : null;
  }
  async function drop(id) {
    const p = data.list.find((x) => x.id === id);
    if (!p || !confirm('Прибрати ' + (p.text ? '«' + p.text + '»' : 'запис') + '?')) return;
    if (playing === String(id)) hush();
    try { await P.api('phrases/' + id + '/delete', {}); } catch { return; }
    P.toast('Глек забув'); load();
  }

  const day = (iso) => new Intl.DateTimeFormat('uk-UA', { timeZone: 'Europe/Kyiv', day: 'numeric', month: 'short' }).format(new Date(iso));
  function row(p) {
    const ev = EVENTS.find((x) => x[0] === p.at);
    const info = [p.mine ? '' : '✍ ' + esc(p.by), p.voice === 'own' ? 'запис, ' + secs(p.sec) : '',
      p.heard ? 'звучала ' + p.heard + ' ' + P.plural(p.heard, 'раз', 'рази', 'разів') + ', востаннє ' + esc(day(p.heardAt)) : 'ще не звучала'].filter(Boolean).join(' · ');
    return '<div class="tc-p"><span class="tc-at' + (ev ? '' : ' num') + '">' + esc(ev ? ev[1] : p.at.split(':').reverse().join(':')) + '</span>'
      + '<div class="tc-t"><span>' + ICON[p.voice] + ' ' + (p.text ? '«' + esc(p.text) + '»' : 'своїм голосом') + '</span><span class="muted small">' + info + '</span></div>'
      + '<button type="button" class="btn xs" data-tplay="' + p.id + '" title="Послухати">▶</button>'
      + (p.can ? '<button type="button" class="btn xs ghost bad" data-tdel="' + p.id + '" title="Прибрати">✕</button>' : '') + '</div>';
  }
  function paintList() {
    const el = host && host.querySelector('.tc-list'); if (!el) return;
    const mine = data.list.filter((p) => p.mine), known = data.list.filter((p) => !p.mine && p.heard), secret = data.list.filter((p) => !p.mine && !p.heard);
    const open = el.querySelector('details') && el.querySelector('details').open;
    el.innerHTML = (mine.length ? '<div class="lbl">Мої</div>' + mine.map(row).join('') : '')
      + (known.length ? '<div class="lbl">Уже звучали на корті</div>' + known.map(row).join('') : '')
      // лише в адміна: чужі ще не звучали — не показуємо одразу, щоб і йому лишилась несподіванка
      + (secret.length ? '<details' + (open ? ' open' : '') + '><summary class="muted small">🙈 Чужі, ще не звучали: ' + secret.length + '. Відкриєш — несподіванки не буде</summary>' + secret.map(row).join('') + '</details>' : '');
    marks();
  }

  P.teach = { mount, show: load, hide() { asked++; if (taker) taker.stop(true); hush(); } };
})();
