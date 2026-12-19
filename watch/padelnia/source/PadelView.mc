import Toybox.Lang;
import Toybox.Graphics;
import Toybox.WatchUi;

//! Табло на годиннику: ліва половина — «Ми» (зелена), права — «Вони» (червона). Тиць у половину — очко їй.
class PadelView extends WatchUi.View {
    hidden var _m as PadelModel;

    const OURS = 0x1D5A33;
    const THEIRS = 0x5E1F22;
    const SERVE = 0xF4D03F;
    const HINT = 0xE08E0B;
    const GRAY = 0xAAAAAA;

    function initialize(m as PadelModel) {
        View.initialize();
        _m = m;
    }

    function onUpdate(dc as Graphics.Dc) as Void {
        dc.setColor(Graphics.COLOR_WHITE, Graphics.COLOR_BLACK);
        dc.clear();
        var mode = _m.mode;
        if (mode == :match && _m.match != null) {
            if (_m.live()) { board(dc); } else { result(dc); }
        } else if (mode == :pair) {
            pair(dc);
        } else if (mode == :wait) {
            waiting(dc);
        } else {
            center(dc, 0.42, Graphics.FONT_MEDIUM, "Падельня", Graphics.COLOR_WHITE);
            center(dc, 0.58, Graphics.FONT_XTINY, "з'єднуюсь…", GRAY);
        }
        status(dc);
    }

    // ------------------------------------------------------------------ екрани

    hidden function board(dc as Graphics.Dc) as Void {
        var m = _m.match as Dictionary;
        var w = dc.getWidth();
        var h = dc.getHeight();
        var l = _m.leftTeam();
        var r = 1 - l;
        var mine = _m.myTeam() >= 0;

        dc.setColor(OURS, OURS);
        dc.fillRectangle(0, 0, w / 2, h);
        dc.setColor(THEIRS, THEIRS);
        dc.fillRectangle(w / 2, 0, w - w / 2, h);
        dc.setColor(Graphics.COLOR_BLACK, Graphics.COLOR_BLACK);
        dc.fillRectangle(w / 2 - 1, 0, 3, h);

        // сети й гейми — зверху, з мого боку
        var sets = m["s"] as Array;
        if (sets.size() > 0) {
            var t = "";
            for (var i = 0; i < sets.size(); i++) {
                var g = sets[i] as Array;
                t += (i > 0 ? "  " : "") + g[l] + ":" + g[r];
            }
            center(dc, 0.11, Graphics.FONT_XTINY, t, Graphics.COLOR_WHITE);
        }
        if (m["pts"] != true) {
            var g = m["g"] as Array;
            center(dc, 0.21, Graphics.FONT_MEDIUM, g[l] + " : " + g[r], Graphics.COLOR_WHITE);
        }

        // очки
        var p = m["p"] as Array;
        side(dc, w / 4, h, p[l] as String);
        side(dc, w * 3 / 4, h, p[r] as String);

        // хто: «Ми» / «Вони», або імена, коли я лише керую; жовта крапка — подає
        var n = m["n"] as Array;
        var capL = mine ? "Ми" : (n[l] as Array)[0] as String;
        var capR = mine ? "Вони" : (n[r] as Array)[0] as String;
        var srv = m["srv"];
        caption(dc, w / 4, (h * 0.67).toNumber(), capL, srv == l);
        caption(dc, w * 3 / 4, (h * 0.67).toNumber(), capR, srv == r);
        var sv = m["sv"];
        if (sv instanceof String) {
            center(dc, 0.765, Graphics.FONT_XTINY, "подає " + sv, Graphics.COLOR_WHITE);
        }

        // сет-бол, матч-бол, тайбрейк — плашкою з боку тих, кого це стосується
        var hint = m["hint"];
        if (hint instanceof String) {
            var ht = m["ht"];
            var x = ht == l ? w / 4 : ht == r ? w * 3 / 4 : w / 2;
            plaque(dc, x, (h * 0.32).toNumber(), hint);
        }
    }

    hidden function result(dc as Graphics.Dc) as Void {
        var m = _m.match as Dictionary;
        var mt = _m.myTeam();
        var win = m["win"];
        var title = "Кінець";
        var color = Graphics.COLOR_WHITE;
        if ("abandoned".equals(m["status"])) {
            title = "Скасовано";
        } else if (mt >= 0 && win == mt) {
            title = "Перемога!";
            color = 0x58D68D;
        } else if (mt >= 0 && win instanceof Number && win >= 0) {
            title = "Поразка";
            color = 0xEC7063;
        }
        center(dc, 0.26, Graphics.FONT_MEDIUM, title, color);
        var l = _m.leftTeam();
        var r = 1 - l;
        var sets = m["s"] as Array;
        var t = "";
        for (var i = 0; i < sets.size(); i++) {
            var g = sets[i] as Array;
            t += (i > 0 ? "  " : "") + g[l] + ":" + g[r];
        }
        if (m["pts"] == true || t.length() == 0) {
            var p = m["p"] as Array;
            t = p[l] + ":" + p[r];
        }
        center(dc, 0.45, Graphics.FONT_MEDIUM, t, Graphics.COLOR_WHITE);
        center(dc, 0.62, Graphics.FONT_XTINY, "чекаю наступний матч", GRAY);
        center(dc, 0.70, Graphics.FONT_XTINY, "вниз — скасувати кінець", GRAY);
    }

    hidden function pair(dc as Graphics.Dc) as Void {
        center(dc, 0.22, Graphics.FONT_SMALL, "Код для сайту", Graphics.COLOR_WHITE);
        var c = _m.code;
        center(dc, 0.42, Graphics.FONT_NUMBER_MEDIUM, c != null ? c : "…", SERVE);
        center(dc, 0.62, Graphics.FONT_XTINY, "hlechyky.pp.ua", GRAY);
        center(dc, 0.70, Graphics.FONT_XTINY, "Падельня > Я > Годинник", GRAY);
    }

    hidden function waiting(dc as Graphics.Dc) as Void {
        center(dc, 0.30, Graphics.FONT_MEDIUM, "Падельня", Graphics.COLOR_WHITE);
        center(dc, 0.46, Graphics.FONT_SMALL, "Нема живого матчу", Graphics.COLOR_WHITE);
        center(dc, 0.58, Graphics.FONT_XTINY, "почни на табло —", GRAY);
        center(dc, 0.65, Graphics.FONT_XTINY, "я підхоплю сам", GRAY);
        var n = _m.name;
        if (n != null) { center(dc, 0.78, Graphics.FONT_XTINY, n, GRAY); }
    }

    //! Низ екрана: що сталось (на 3 с), «нема зв'язку» або підказка.
    hidden function status(dc as Graphics.Dc) as Void {
        var note = _m.noteNow();
        if (note != null) {
            center(dc, 0.855, Graphics.FONT_XTINY, note, _m.noteBad ? 0xFF6B6B : Graphics.COLOR_WHITE);
        } else if (_m.offline) {
            center(dc, 0.855, Graphics.FONT_XTINY, "нема зв'язку", 0xFF6B6B);
        } else if (_m.busy && _m.live()) {
            center(dc, 0.855, Graphics.FONT_XTINY, "• • •", Graphics.COLOR_WHITE);
        } else if (_m.live()) {
            center(dc, 0.855, Graphics.FONT_XTINY, "вниз — скасувати", GRAY);
        }
    }

    // ------------------------------------------------------------------ дрібне

    hidden function center(dc as Graphics.Dc, y as Float, font as Graphics.FontType, text as String, color as Number) as Void {
        dc.setColor(color, Graphics.COLOR_TRANSPARENT);
        dc.drawText(dc.getWidth() / 2, (dc.getHeight() * y).toNumber(), font, text,
            Graphics.TEXT_JUSTIFY_CENTER | Graphics.TEXT_JUSTIFY_VCENTER);
    }

    //! Очки: цифри — великим числовим шрифтом, «AD» та інше — звичайним (у числовому нема літер).
    hidden function side(dc as Graphics.Dc, x as Number, h as Number, label as String) as Void {
        var digits = true;
        var cs = label.toCharArray();
        for (var i = 0; i < cs.size(); i++) {
            if (cs[i] < '0' || cs[i] > '9') { digits = false; }
        }
        dc.setColor(Graphics.COLOR_WHITE, Graphics.COLOR_TRANSPARENT);
        dc.drawText(x, (h * 0.49).toNumber(), digits ? Graphics.FONT_NUMBER_HOT : Graphics.FONT_LARGE, label,
            Graphics.TEXT_JUSTIFY_CENTER | Graphics.TEXT_JUSTIFY_VCENTER);
    }

    hidden function caption(dc as Graphics.Dc, x as Number, y as Number, text as String, serves as Boolean) as Void {
        dc.setColor(Graphics.COLOR_WHITE, Graphics.COLOR_TRANSPARENT);
        dc.drawText(x, y, Graphics.FONT_SMALL, text, Graphics.TEXT_JUSTIFY_CENTER | Graphics.TEXT_JUSTIFY_VCENTER);
        if (serves) {
            var tw = dc.getTextWidthInPixels(text, Graphics.FONT_SMALL);
            dc.setColor(SERVE, SERVE);
            dc.fillCircle(x - tw / 2 - 12, y, 7);
        }
    }

    hidden function plaque(dc as Graphics.Dc, x as Number, y as Number, text as String) as Void {
        var tw = dc.getTextWidthInPixels(text, Graphics.FONT_XTINY);
        var th = dc.getFontHeight(Graphics.FONT_XTINY);
        dc.setColor(HINT, HINT);
        dc.fillRoundedRectangle(x - tw / 2 - 10, y - th / 2 - 2, tw + 20, th + 4, 8);
        dc.setColor(Graphics.COLOR_BLACK, Graphics.COLOR_TRANSPARENT);
        dc.drawText(x, y, Graphics.FONT_XTINY, text, Graphics.TEXT_JUSTIFY_CENTER | Graphics.TEXT_JUSTIFY_VCENTER);
    }
}
