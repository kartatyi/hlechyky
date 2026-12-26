import Toybox.Lang;
import Toybox.Graphics;
import Toybox.System;
import Toybox.WatchUi;

//! Табло на годиннику: верх — «Ми» (зелений), низ — «Вони» (червоний), як і кнопки праворуч: світла дуга показує, де яка.
//! Усе дрібне — в чорній смужці посередині. Кільце по краю: жовте — очко летить на сайт, зелене — вже на табло.
class PadelView extends WatchUi.View {
    hidden var _m as PadelModel;
    hidden var _big as Graphics.FontType = Graphics.FONT_NUMBER_THAI_HOT;
    hidden var _word as Graphics.FontType = Graphics.FONT_LARGE;

    const OURS = 0x1D5A33;
    const THEIRS = 0x5E1F22;
    const OURS_LIGHT = 0x5BE08A;
    const THEIRS_LIGHT = 0xFF8A80;
    const SERVE = 0xF4D03F;
    const LANDED = 0x45D67C;
    const HINT = 0xE08E0B;
    const GRAY = 0xAAAAAA;
    const STRIP = 0x0B0B0C;
    const MID = Graphics.TEXT_JUSTIFY_CENTER | Graphics.TEXT_JUSTIFY_VCENTER;

    function initialize(m as PadelModel) {
        View.initialize();
        _m = m;
        var v = Graphics.getVectorFont({ :face => ["RobotoRegular", "YantramanavRegular"], :size => 104 });
        if (v != null) { _word = v; }
    }

    function onUpdate(dc as Graphics.Dc) as Void {
        if (dc has :setAntiAlias) { dc.setAntiAlias(true); }
        dc.setColor(Graphics.COLOR_WHITE, Graphics.COLOR_BLACK);
        dc.clear();
        if (_m.ask != null) { question(dc); return; }
        if (_m.page > 0) { pairs(dc); return; }
        if (_m.mode == :match && _m.x != null) {
            if (_m.live()) { board(dc); } else { result(dc); }
        } else if (_m.mode == :pair) {
            code(dc);
        } else if (_m.mode == :wait) {
            waiting(dc);
        } else {
            center(dc, 0.42, Graphics.FONT_MEDIUM, "Падельня", Graphics.COLOR_WHITE);
            center(dc, 0.58, Graphics.FONT_XTINY, _m.offline ? "нема зв'язку" : "з'єднуюсь…", GRAY);
        }
        ring(dc);
    }

    // ------------------------------------------------------------------ табло

    hidden function board(dc as Graphics.Dc) as Void {
        var m = _m.match as Dictionary;
        var x = _m.x as Dictionary;
        var r = m["r"] as Dictionary;
        var w = dc.getWidth();
        var h = dc.getHeight();
        var a = (h * 0.436).toNumber();
        var b = h - a;
        var up = _m.topTeam();
        var mine = _m.myTeam() >= 0;
        var now = System.getTimer();
        var k = 1.0 - (now - _m.flashAt).toFloat() / _m.FLASH;
        if (k < 0 || k > 1) { k = 0.0; }
        var srv = PadelScore.teamAt(x, x["v"] as Number);

        half(dc, 0, a, OURS, OURS_LIGHT, _m.flashTeam == up ? k : 0.0);
        half(dc, b, h - b, THEIRS, THEIRS_LIGHT, _m.flashTeam == 1 - up ? k : 0.0);
        digits(dc, (h * 0.262).toNumber(), 0, a, PadelScore.label(x, r, up), _m.flashTeam == up ? k : 0.0);
        digits(dc, (h * 0.738).toNumber(), b, h - b, PadelScore.label(x, r, 1 - up), _m.flashTeam == 1 - up ? k : 0.0);

        // хто: «Ми» з напарником і «Вони» з іменами; коли лише керую — самі імена. Жовта крапка — подає
        var cx = (w * 0.2).toNumber();
        if (mine) {
            text(dc, cx, (h * 0.29).toNumber(), Graphics.FONT_SMALL, "Ми", Graphics.COLOR_WHITE);
            text(dc, cx, (h * 0.71).toNumber(), Graphics.FONT_SMALL, "Вони", Graphics.COLOR_WHITE);
        }
        dc.setColor(SERVE, SERVE);
        dc.fillCircle(cx, srv == up ? (h * 0.372).toNumber() : (h * 0.628).toNumber(), 7);
        var n = m["n"] as Array;
        center(dc, 0.082, Graphics.FONT_XTINY, mine ? "+ " + mate(n[up] as Array) : duo(dc, n[up] as Array, 190), Graphics.COLOR_WHITE);
        center(dc, 0.918, Graphics.FONT_XTINY, duo(dc, n[1 - up] as Array, 190), Graphics.COLOR_WHITE);

        strip(dc, a, b, x, r, up);
        buttons(dc);
    }

    //! Половина екрана; k — скільки ще світитись після натиску (1 → 0).
    hidden function half(dc as Graphics.Dc, y as Number, hh as Number, base as Number, light as Number, k as Float) as Void {
        var c = mix(base, light, k * 0.8);
        dc.setColor(c, c);
        dc.fillRectangle(0, y, dc.getWidth(), hh);
    }

    //! Цифра посередині половини; щойно натиснули — нова виїздить знизу, стара йде вгору.
    hidden function digits(dc as Graphics.Dc, y as Number, top as Number, hh as Number, label as String, k as Float) as Void {
        var cx = (dc.getWidth() * 0.55).toNumber();
        var go = (1.0 - k) * 2.6;
        if (k <= 0 || go >= 1.0) { number(dc, cx, y, label); return; }
        go = 1.0 - (1.0 - go) * (1.0 - go);
        dc.setClip(0, top, dc.getWidth(), hh);
        number(dc, cx, y - (hh * go).toNumber(), _m.flashOld);
        number(dc, cx, y + (hh * (1.0 - go)).toNumber(), label);
        dc.clearClip();
    }

    //! Числа — великим числовим шрифтом, «AD» — звичайним: у числовому нема літер.
    hidden function number(dc as Graphics.Dc, x as Number, y as Number, label as String) as Void {
        text(dc, x, y, "AD".equals(label) ? _word : _big, label, Graphics.COLOR_WHITE);
    }

    hidden function strip(dc as Graphics.Dc, a as Number, b as Number, x as Dictionary, r as Dictionary, up as Number) as Void {
        var note = _m.noteNow();
        var hint = PadelScore.hint(x, r);
        var bg = STRIP;
        var fg = 0xE8E8E8;
        var s;
        if (note != null) {
            s = note;
        } else if (_m.offline && _m.waiting() > 0) {
            s = "без зв'язку · чекають " + _m.waiting();
            fg = SERVE;
        } else if (hint != null) {
            var t = hint[1];
            s = hint[0] + (t == -1 || _m.myTeam() < 0 ? "" : t == up ? " · наш" : " · їхній");
            if (r["m"] != 1) { s = games(x, up) + "  " + s; }
            bg = HINT;
            fg = Graphics.COLOR_BLACK;
        } else if (r["m"] == 1) {
            var p = x["p"] as Array;
            s = r["n"] != null ? (p[0] + p[1]) + " з " + r["n"] + server(x) : "розіграш " + (p[0] + p[1] + 1) + server(x);
        } else {
            s = games(x, up) + server(x);
        }
        dc.setColor(bg, bg);
        dc.fillRectangle(0, a, dc.getWidth(), b - a);
        text(dc, dc.getWidth() / 2, (a + b) / 2, Graphics.FONT_XTINY, s, fg);
        if (_m.workout.on()) {
            dc.setColor(0xFF4136, 0xFF4136);
            dc.fillCircle((dc.getWidth() * 0.05).toNumber(), (a + b) / 2, 5);
        }
    }

    //! «6:4 · 3:2» — зіграні сети й гейми цього, моя команда перша.
    hidden function games(x as Dictionary, up as Number) as String {
        var s = "";
        var sets = x["s"] as Array;
        for (var i = 0; i < sets.size(); i++) { s += sets[i][up] + ":" + sets[i][1 - up] + " · "; }
        var g = x["g"] as Array;
        return s + g[up] + ":" + g[1 - up];
    }

    //! « · Оля» — хто подає: слот черги «A1» → команда A, другий гравець.
    hidden function server(x as Dictionary) as String {
        var slot = (x["o"] as Array)[x["v"] as Number] as String;
        var side = (_m.match["n"] as Array)[slot.substring(0, 1).equals("A") ? 0 : 1] as Array;
        var i = slot.substring(1, 2).equals("0") ? 0 : 1;
        if (i >= side.size()) { return ""; }
        return side[i].equals(_m.shortName()) ? " · подаєш ти" : " · подає " + side[i];
    }

    //! Світлі дуги навпроти кнопок: верхня — ми, нижня — вони.
    hidden function buttons(dc as Graphics.Dc) as Void {
        var c = dc.getWidth() / 2;
        dc.setPenWidth(12);
        dc.setColor(OURS_LIGHT, Graphics.COLOR_TRANSPARENT);
        dc.drawArc(c, c, c - 14, Graphics.ARC_COUNTER_CLOCKWISE, 22, 56);
        dc.setColor(THEIRS_LIGHT, Graphics.COLOR_TRANSPARENT);
        dc.drawArc(c, c, c - 14, Graphics.ARC_COUNTER_CLOCKWISE, 304, 338);
        dc.setPenWidth(1);
    }

    //! Кільце по краю: жовте добігає кола, поки очко летить; дійшло — зелене й гасне; нема зв'язку — лишається жовтим.
    hidden function ring(dc as Graphics.Dc) as Void {
        var now = System.getTimer();
        var c = dc.getWidth() / 2;
        dc.setPenWidth(7);
        if (_m.waiting() > 0) {
            var part = (now - _m.sentAt) * 340 / 1200;
            dc.setColor(SERVE, Graphics.COLOR_TRANSPARENT);
            if (_m.offline || part >= 340) { dc.drawCircle(c, c, c - 4); }
            else if (part > 4) { dc.drawArc(c, c, c - 4, Graphics.ARC_CLOCKWISE, 90, (450 - part) % 360); }
        } else if (now - _m.landedAt < _m.LANDED) {
            dc.setColor(LANDED, Graphics.COLOR_TRANSPARENT);
            dc.drawCircle(c, c, c - 4);
        }
        dc.setPenWidth(1);
    }

    // ------------------------------------------------------------------ решта екранів

    hidden function result(dc as Graphics.Dc) as Void {
        var m = _m.match as Dictionary;
        var x = _m.x as Dictionary;
        var mt = _m.myTeam();
        var win = x["win"];
        var title = "Кінець";
        var color = Graphics.COLOR_WHITE;
        if ("abandoned".equals(m["status"])) {
            title = "Скасовано";
        } else if (win == -1) {
            title = "Нічия";
        } else if (mt >= 0) {
            title = win == mt ? "Перемога!" : "Поразка";
            color = win == mt ? OURS_LIGHT : THEIRS_LIGHT;
        }
        center(dc, 0.15, Graphics.FONT_SMALL, title, color);
        center(dc, 0.29, Graphics.FONT_MEDIUM, score(x, m["r"] as Dictionary, _m.topTeam()), Graphics.COLOR_WHITE);
        next(dc, 0.44);
        foot(dc, "вниз — скасувати");
    }

    hidden function waiting(dc as Graphics.Dc) as Void {
        center(dc, 0.15, Graphics.FONT_SMALL, "Падельня", Graphics.COLOR_WHITE);
        if (_m.tour != null) {
            center(dc, 0.28, Graphics.FONT_XTINY, "нема живого матчу", GRAY);
            next(dc, 0.42);
            foot(dc, "почни на табло");
        } else {
            center(dc, 0.40, Graphics.FONT_SMALL, "Нема живого матчу", Graphics.COLOR_WHITE);
            center(dc, 0.53, Graphics.FONT_XTINY, "почни на табло —", GRAY);
            center(dc, 0.61, Graphics.FONT_XTINY, "я підхоплю сам", GRAY);
            var n = _m.name;
            foot(dc, n != null ? n : "");
        }
    }

    //! Низ екрана: що сталось, запис тренування чи підказка.
    hidden function foot(dc as Graphics.Dc, s as String) as Void {
        var note = _m.noteNow();
        if (note != null) { s = note; }
        else if (_m.offline) { s = _m.waiting() > 0 ? "без зв'язку · чекають " + _m.waiting() : "нема зв'язку"; }
        center(dc, 0.82, Graphics.FONT_XTINY, fit(dc, s, 290), note == null && _m.offline ? SERVE : GRAY);
        if (_m.workout.on()) {
            center(dc, 0.92, Graphics.FONT_XTINY, _m.workout.time(), 0xFF6B6B);
        }
    }

    //! З ким і проти кого далі: мій найближчий незіграний матч турніру.
    hidden function next(dc as Graphics.Dc, y as Float) as Void {
        var t = _m.tour;
        if (t == null) { center(dc, y + 0.1, Graphics.FONT_XTINY, "чекаю наступний матч", GRAY); return; }
        var cur = t["cur"] as Dictionary?;
        if (cur == null) { center(dc, y + 0.1, Graphics.FONT_XTINY, "турнір дограно", GRAY); return; }
        var rd = cur;
        var g = mineIn(cur);
        if (g == null && !(cur["rest"] == true && _m.match == null)) { rd = t["nxt"] as Dictionary?; g = rd == null ? null : mineIn(rd); }
        if (rd == null) {
            var last = cur["n"] == t["of"];
            center(dc, y + 0.1, Graphics.FONT_XTINY, last ? "це був останній раунд" : "пари — після рахунку", GRAY);
            return;
        }
        center(dc, y, Graphics.FONT_XTINY, "Раунд " + rd["n"] + " з " + t["of"] + (g != null && court(g).length() > 0 ? " · " + court(g) : ""), GRAY);
        if (g == null) {
            center(dc, y + 0.13, Graphics.FONT_SMALL, rd["rest"] == true ? "відпочиваєш" : "без тебе", Graphics.COLOR_WHITE);
            return;
        }
        var a = (g["me"] == 1 ? g["b"] : g["a"]) as Array;
        var b = (g["me"] == 1 ? g["a"] : g["b"]) as Array;
        center(dc, y + 0.115, Graphics.FONT_TINY, "ти + " + mate(a), OURS_LIGHT);
        center(dc, y + 0.235, Graphics.FONT_TINY, duo(dc, b, 300), THEIRS_LIGHT);
    }

    //! Мій ще не зіграний матч раунду.
    hidden function mineIn(rd as Dictionary) as Dictionary? {
        var ms = rd["m"] as Array;
        for (var i = 0; i < ms.size(); i++) {
            var g = ms[i] as Dictionary;
            if ((g["me"] as Number) >= 0 && g["s"] == null) { return g; }
        }
        return null;
    }

    //! Сторінка «Пари»: 1 — раунд, що йде, 2 — наступний.
    hidden function pairs(dc as Graphics.Dc) as Void {
        var t = _m.tour;
        var rd = t == null ? null : (_m.page == 1 ? t["cur"] : t["nxt"]) as Dictionary?;
        if (t == null || rd == null) {
            center(dc, 0.42, Graphics.FONT_SMALL, t == null ? "Турніру нема" : _m.page == 1 ? "Турнір дограно" : "Далі", Graphics.COLOR_WHITE);
            if (t != null && _m.page == 2) {
                var c = t["cur"] as Dictionary?;
                center(dc, 0.55, Graphics.FONT_XTINY, c != null && c["n"] == t["of"] ? "це останній раунд" : "пари — після рахунку", GRAY);
            }
            return;
        }
        center(dc, 0.10, Graphics.FONT_XTINY, _m.page == 1 ? "зараз" : "далі", _m.page == 1 ? SERVE : GRAY);
        center(dc, 0.185, Graphics.FONT_XTINY, "Раунд " + rd["n"] + " з " + t["of"], Graphics.COLOR_WHITE);
        // мій матч — першим, на екран влазить два
        var ms = rd["m"] as Array;
        var order = [] as Array<Dictionary>;
        for (var i = 0; i < ms.size(); i++) { if ((ms[i]["me"] as Number) >= 0) { order.add(ms[i] as Dictionary); } }
        for (var i = 0; i < ms.size(); i++) { if ((ms[i]["me"] as Number) < 0) { order.add(ms[i] as Dictionary); } }
        var one = order.size() == 1;
        var y = one ? 0.36 : 0.29;
        for (var i = 0; i < order.size() && i < 2; i++) {
            var g = order[i];
            var who = g["me"] as Number;
            var f = one ? Graphics.FONT_TINY : Graphics.FONT_XTINY;
            var step = one ? 0.12 : 0.085;
            center(dc, y, f, duo(dc, (who == 1 ? g["b"] : g["a"]) as Array, 330), who >= 0 ? OURS_LIGHT : Graphics.COLOR_WHITE);
            center(dc, y + step, Graphics.FONT_XTINY, middle(g), GRAY);
            center(dc, y + step * 2, f, duo(dc, (who == 1 ? g["a"] : g["b"]) as Array, 330), who >= 0 ? THEIRS_LIGHT : Graphics.COLOR_WHITE);
            y += 0.28;
        }
        var sit = rd["sit"] as Array;
        if (order.size() > 2) {
            center(dc, 0.88, Graphics.FONT_XTINY, "і ще " + (order.size() - 2), GRAY);
        } else if (sit.size() > 0) {
            center(dc, 0.86, Graphics.FONT_XTINY, rd["rest"] == true ? "відпочиваєш" : fit(dc, (sit.size() > 1 ? "відпочивають " : "відпочиває ") + sit[0] + (sit.size() > 1 ? ", " + sit[1] : ""), 260), GRAY);
        }
    }

    hidden function middle(g as Dictionary) as String {
        var s = g["s"];
        if (s instanceof String) { return s; }
        var c = court(g);
        return c.length() > 0 ? c : "проти";
    }

    hidden function court(g as Dictionary) as String {
        var k = g["k"];
        return k == null ? "" : k instanceof Number ? "корт " + k : k.toString();
    }

    hidden function code(dc as Graphics.Dc) as Void {
        center(dc, 0.22, Graphics.FONT_SMALL, "Код для сайту", Graphics.COLOR_WHITE);
        var c = _m.code;
        center(dc, 0.42, Graphics.FONT_NUMBER_MEDIUM, c != null ? c : "…", SERVE);
        center(dc, 0.62, Graphics.FONT_XTINY, "hlechyky.pp.ua", GRAY);
        center(dc, 0.70, Graphics.FONT_XTINY, "Падельня > Я > Годинник", GRAY);
    }

    //! Питання: дві відповіді — навпроти двох кнопок, тиць у половину теж рахується.
    hidden function question(dc as Graphics.Dc) as Void {
        var q = _m.question();
        var h = dc.getHeight();
        var a = (h * 0.30).toNumber();
        dc.setColor(q[:warn] == true ? THEIRS : OURS, OURS);
        dc.fillRectangle(0, 0, dc.getWidth(), a);
        dc.setColor(0x2A2C30, 0x2A2C30);
        dc.fillRectangle(0, h - a, dc.getWidth(), a);
        center(dc, 0.18, Graphics.FONT_TINY, q[:top] as String, Graphics.COLOR_WHITE);
        center(dc, 0.82, Graphics.FONT_TINY, q[:bottom] as String, Graphics.COLOR_WHITE);
        var ls = q[:lines] as Array<String>;
        for (var i = 0; i < ls.size(); i++) {
            center(dc, 0.5 + (i - (ls.size() - 1) / 2.0) * 0.095, i == 0 ? Graphics.FONT_TINY : Graphics.FONT_XTINY, ls[i], i == 0 ? Graphics.COLOR_WHITE : GRAY);
        }
        buttonsGray(dc, q[:warn] == true ? THEIRS_LIGHT : OURS_LIGHT);
    }

    hidden function buttonsGray(dc as Graphics.Dc, c1 as Number) as Void {
        var c = dc.getWidth() / 2;
        dc.setPenWidth(12);
        dc.setColor(c1, Graphics.COLOR_TRANSPARENT);
        dc.drawArc(c, c, c - 14, Graphics.ARC_COUNTER_CLOCKWISE, 28, 56);
        dc.setColor(0xCCCCCC, Graphics.COLOR_TRANSPARENT);
        dc.drawArc(c, c, c - 14, Graphics.ARC_COUNTER_CLOCKWISE, 304, 332);
        dc.setPenWidth(1);
    }

    // ------------------------------------------------------------------ дрібне

    //! Рахунок для підсумку й питання: сети або очки, спершу моя команда.
    static function score(x as Dictionary, r as Dictionary, up as Number) as String {
        var p = x["p"] as Array;
        if (r["m"] == 1) { return p[up] + " : " + p[1 - up]; }
        var sets = x["s"] as Array;
        var s = "";
        for (var i = 0; i < sets.size(); i++) { s += (i > 0 ? "  " : "") + sets[i][up] + ":" + sets[i][1 - up]; }
        if (x["over"] != true) {
            var g = x["g"] as Array;
            s += (s.length() > 0 ? "  " : "") + g[up] + ":" + g[1 - up] + "  " + PadelScore.label(x, r, up) + ":" + PadelScore.label(x, r, 1 - up);
        }
        return s;
    }

    //! Напарник — той із пари, хто не я. Сервер не каже, котрий з двох я, тож звіряємо з моїм іменем.
    hidden function mate(side as Array) as String {
        if (side.size() < 2) { return "сам"; }
        return side[0].equals(_m.shortName()) ? side[1] as String : side[0] as String;
    }

    hidden function duo(dc as Graphics.Dc, side as Array, max as Number) as String {
        var mine = _m.shortName();
        var s = side.size() < 2 ? side[0] as String : side[0].equals(mine) || side[1].equals(mine) ? "ти + " + mate(side) : side[0] + " + " + side[1];
        return fit(dc, s, max);
    }

    hidden function fit(dc as Graphics.Dc, s as String, max as Number) as String {
        while (s.length() > 4 && dc.getTextWidthInPixels(s, Graphics.FONT_XTINY) > max) {
            s = s.substring(0, s.length() - 2) + "…";
        }
        return s;
    }

    hidden function mix(a as Number, b as Number, k as Float) as Number {
        var c = 0;
        for (var sh = 16; sh >= 0; sh -= 8) {
            var u = (a >> sh) & 0xFF;
            var v = (b >> sh) & 0xFF;
            c = c | ((u + (v - u) * k).toNumber() << sh);
        }
        return c;
    }

    hidden function center(dc as Graphics.Dc, y as Float, font as Graphics.FontType, s as String, color as Number) as Void {
        text(dc, dc.getWidth() / 2, (dc.getHeight() * y).toNumber(), font, s, color);
    }

    hidden function text(dc as Graphics.Dc, x as Number, y as Number, font as Graphics.FontType, s as String, color as Number) as Void {
        dc.setColor(color, Graphics.COLOR_TRANSPARENT);
        dc.drawText(x, y, font, s, MID);
    }
}
