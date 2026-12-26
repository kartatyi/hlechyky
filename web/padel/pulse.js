/* Падельня: графік пульсу з годинника (Padel.pulse) — один на матч (табло, «Статистика матчу») і один на вечір («Я»).
   Дані — удари за кожні 10 с; null — годинник не чув руки, там лінія рветься. Лінія одна, тож легенди нема. */
(() => {
  'use strict';
  const P = window.Padel;
  const NS = 'http://www.w3.org/2000/svg';
  const two = (n) => String(n).padStart(2, '0');
  const clock = (ms) => new Intl.DateTimeFormat('uk-UA', { timeZone: 'Europe/Kyiv', hour: '2-digit', minute: '2-digit' }).format(new Date(ms));
  const span = (s) => Math.floor(s / 60) + ':' + two(Math.floor(s % 60));

  function svg(tag, attrs, parent, text) {
    const e = document.createElementNS(NS, tag);
    for (const k in attrs) e.setAttribute(k, attrs[k]);
    if (text != null) e.textContent = text;
    if (parent) parent.appendChild(e);
    return e;
  }

  /// Рівні поділки часу: 5–6 на екран, кратні людським хвилинам; для вечора — на рівних хвилинах годинника.
  function ticks(from, to, start, n) {
    const step = [60, 120, 300, 600, 900, 1800, 3600, 7200].find((s) => (to - from) / s <= n) || 14400;
    const shift = start == null ? 0 : Math.round(start / 1000) % step, out = [];
    for (let s = Math.ceil((from + shift) / step) * step - shift; s <= to; s += step) out.push(s);
    return out;
  }

  /**
   * o: v — удари, step — крок у с, from — с від нуля осі до першого заміру, to — кінець осі, start — мс нуля осі (вечір:
   * підписи — години; без нього — хвилини матчу), avg / max, bands — [{ from, to, label }] матчі, points — [{ s, t }]
   * очки, total — гра на очки (підказка показує рахунок), label — для читача з екрана.
   */
  function chart(el, o) {
    const W = Math.max(260, el.clientWidth), pts = o.points || [], bands = o.bands || [];
    const L = 34, R = 10, T = bands.length ? 24 : 14, plot = 112, strip = pts.length ? 26 : 0, H = T + plot + strip + 22;
    const a = Math.min(0, o.from), b = Math.max(o.to || 0, o.from + (o.v.length - 1) * o.step, a + 60);
    const good = o.v.filter((x) => x != null);
    const lo = Math.floor((Math.min(...good) - 4) / 20) * 20, hi = Math.ceil((Math.max(...good) + 6) / 20) * 20;
    const X = (s) => L + (W - L - R) * (s - a) / (b - a), Y = (v) => T + plot * (1 - (v - lo) / (hi - lo));
    el.textContent = '';
    const g = svg('svg', { class: 'pls-svg', width: W, height: H, viewBox: '0 0 ' + W + ' ' + H, role: 'img', tabindex: 0, 'aria-label': o.label }, el);

    for (const m of bands) {
      const x = X(m.from), w = Math.max(2, X(m.to) - x);
      svg('rect', { class: 'pls-band', x, y: T, width: w, height: plot, rx: 4 }, g);
      if (w >= m.label.length * 6.4 + 2) svg('text', { class: 'pls-t s', x: x + w / 2, y: T - 8, 'text-anchor': 'middle' }, g, m.label);
    }
    const st = hi - lo > 80 ? 40 : 20;
    for (let v = lo; v <= hi; v += st) {
      svg('line', { class: 'pls-g', x1: L, x2: W - R, y1: Y(v), y2: Y(v) }, g);
      svg('text', { class: 'pls-t', x: L - 6, y: Y(v) + 4, 'text-anchor': 'end' }, g, v);
    }
    for (const s of ticks(a, b, o.start, Math.max(3, Math.floor((W - L) / 62)))) {
      const x = X(s); if (x > W - R - 4 && o.start == null) continue;
      svg('text', { class: 'pls-t', x: Math.min(W - 18, Math.max(L + 2, x)), y: H - 5, 'text-anchor': 'middle' }, g, o.start == null ? Math.round(s / 60) + ' хв' : clock(o.start + s * 1000));
    }
    // лінія й легка заливка — шматками між провалами
    let run = [];
    const flush = () => {
      if (run.length > 1) {
        const d = run.map((p, i) => (i ? 'L' : 'M') + p[0].toFixed(1) + ' ' + p[1].toFixed(1)).join('');
        svg('path', { class: 'pls-a', d: d + 'L' + run[run.length - 1][0].toFixed(1) + ' ' + (T + plot) + 'L' + run[0][0].toFixed(1) + ' ' + (T + plot) + 'Z' }, g);
        svg('path', { class: 'pls-l', d }, g);
      } else if (run.length) svg('circle', { class: 'pls-dot', cx: run[0][0], cy: run[0][1], r: 1.5 }, g);
      run = [];
    };
    o.v.forEach((v, i) => { if (v == null) flush(); else run.push([X(o.from + i * o.step), Y(v)]); });
    flush();
    if (o.avg) svg('line', { class: 'pls-avg', x1: L, x2: W - R, y1: Y(o.avg), y2: Y(o.avg) }, g);
    const top = o.v.indexOf(Math.max(...good)), tx = X(o.from + top * o.step);
    svg('circle', { class: 'pls-top', cx: tx, cy: Y(o.v[top]), r: 4 }, g);
    svg('text', { class: 'pls-t s', x: Math.min(W - R - 12, Math.max(L + 14, tx)), y: Y(o.v[top]) - 8, 'text-anchor': 'middle' }, g, o.v[top]);
    // очки: верхній рядок — перша команда, нижній — друга
    for (const p of pts) svg('rect', { class: 'pls-p ' + (p.t ? 'b' : 'a'), x: X(p.s) - 1.5, y: T + plot + (p.t ? 15 : 5), width: 3, height: 8, rx: 1.5 }, g);

    const cross = svg('line', { class: 'pls-x', y1: T, y2: T + plot + strip, x1: 0, x2: 0, visibility: 'hidden' }, g);
    const dot = svg('circle', { class: 'pls-top', r: 4, visibility: 'hidden' }, g);
    const tip = document.createElement('div'); tip.className = 'pls-tip'; tip.hidden = true; el.appendChild(tip);
    let at = -1;
    function show(i) {
      at = i = Math.max(0, Math.min(o.v.length - 1, i));
      const s = o.from + i * o.step, x = X(s), v = o.v[i];
      cross.setAttribute('x1', x); cross.setAttribute('x2', x); cross.setAttribute('visibility', 'visible');
      dot.setAttribute('visibility', v == null ? 'hidden' : 'visible');
      if (v != null) { dot.setAttribute('cx', x); dot.setAttribute('cy', Y(v)); }
      const n = [0, 0]; for (const p of pts) if (p.s <= s + o.step / 2) n[p.t]++;
      const m = bands.find((q) => s >= q.from && s <= q.to);
      tip.textContent = '';
      const big = document.createElement('b'); big.textContent = v == null ? 'нема заміру' : v; tip.appendChild(big);
      const sub = document.createElement('span');
      sub.textContent = [o.start == null ? span(Math.max(0, s)) : clock(o.start + s * 1000), pts.length && o.total ? n[0] + ' : ' + n[1] : '', m ? 'матч ' + m.label : ''].filter(Boolean).join(' · ');
      tip.appendChild(sub); tip.hidden = false;
      tip.style.left = Math.max(0, Math.min(W - tip.offsetWidth, x - tip.offsetWidth / 2)) + 'px';
    }
    const hide = () => { at = -1; tip.hidden = true; cross.setAttribute('visibility', 'hidden'); dot.setAttribute('visibility', 'hidden'); };
    const move = (e) => show(Math.round(((e.clientX - g.getBoundingClientRect().left - L) / (W - L - R) * (b - a) + a - o.from) / o.step));
    g.addEventListener('pointermove', move); g.addEventListener('pointerdown', move);
    g.addEventListener('pointerleave', hide); g.addEventListener('blur', hide);
    g.addEventListener('keydown', (e) => {
      const d = e.key === 'ArrowLeft' ? -1 : e.key === 'ArrowRight' ? 1 : 0; if (!d) return;
      e.preventDefault(); e.stopPropagation(); show(at < 0 ? top : at + d * (e.shiftKey ? 6 : 1));
    });
  }

  /// Намалювати в el і перемальовувати, коли міняється ширина.
  P.pulse = (el, o) => {
    if (!o.v || o.v.filter((x) => x != null).length < 2) return;
    let w = 0;
    const draw = () => { if (el.clientWidth && el.clientWidth !== w) { w = el.clientWidth; chart(el, o); } };
    el.classList.add('pls');
    new ResizeObserver(draw).observe(el); draw();
  };

  /// Вечір гравця: графік через усі матчі дня, під ним — матчі списком (те саме словами й числами).
  P.pulseEvening = async (el, day) => {
    let d; try { d = (await P.api('pulse' + (day ? '?day=' + encodeURIComponent(day) : ''))).evening; } catch { return false; }
    if (!d || !d.v) return false;
    const start = new Date(d.start).getTime(), i = d.days.indexOf(d.day);
    const name = new Intl.DateTimeFormat('uk-UA', { weekday: 'long', day: 'numeric', month: 'long' }).format(new Date(d.day + 'T12:00:00'));
    const btn = (to, s, t) => '<button type="button" class="btn xs ghost" data-pday="' + P.esc(to || '') + '" aria-label="' + t + '"' + (to ? '' : ' disabled') + '>' + s + '</button>';
    const mid = (m) => { const v = d.v.slice(Math.max(0, Math.floor(m.from / d.step)), Math.ceil(m.to / d.step) + 1).filter((x) => x != null); return v.length ? Math.round(v.reduce((x, y) => x + y, 0) / v.length) : null; };
    const min = Math.round(d.sec / 60), dur = min < 60 ? min + ' хв' : Math.floor(min / 60) + ' год ' + (min % 60 ? min % 60 + ' хв' : '');
    el.innerHTML = '<div class="pls-h">' + btn(d.days[i + 1], '‹', 'Попередній вечір') + '<b>' + P.esc(name) + '</b>' + btn(d.days[i - 1], '›', 'Наступний вечір') + '</div>'
      + '<div class="pls-sum"><span><b class="num">' + d.avg + '</b> середній</span><span><b class="num">' + d.max + '</b> найвищий</span>'
      + (d.kcal ? '<span><b class="num">' + d.kcal + '</b> ккал</span>' : '') + (min ? '<span><b class="num">' + dur + '</b> гри</span>' : '') + '</div><div class="pls-c"></div>'
      + '<div class="pls-ms">' + d.matches.map((m) => '<a href="#board/' + encodeURIComponent(m.id) + '"><span class="num muted">' + clock(start + m.from * 1000) + '</span><b class="num">' + P.esc(m.score) + '</b>'
        + '<span class="' + (m.won > 0 ? 'pos' : m.won < 0 ? 'neg' : 'muted') + '">' + (m.won > 0 ? 'виграв' : m.won < 0 ? 'програв' : 'нічия') + '</span><span class="pd-grow"></span>'
        + (mid(m) ? '<span class="num muted">сер. ' + mid(m) + '</span>' : '') + '</a>').join('') + '</div>';
    el.parentElement.hidden = false; // малюємо по ширині, а в схованого вона 0
    P.pulse(el.querySelector('.pls-c'), {
      v: d.v, step: d.step, from: 0, start, avg: d.avg, max: d.max, bands: d.matches.map((m) => ({ from: Math.max(0, m.from), to: m.to, label: m.score })),
      label: 'Пульс за вечір: середній ' + d.avg + ', найвищий ' + d.max,
    });
    el.onclick = (e) => { const b = e.target.closest('[data-pday]'); if (b && b.dataset.pday) P.pulseEvening(el, b.dataset.pday); };
    return true;
  };
})();
