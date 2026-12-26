import Toybox.Lang;

//! Рушій рахунку на годиннику — той самий, що на сервері (src/Hlechyky/Padel/PadelScore.cs, Step / Hint / Label), щоб
//! рахувати одразу й без зв'язку. Стан — словник «x» з відповіді сервера: p — очки, g — гейми, w — сети, s — зіграні
//! сети, tb / to / sb — тайбрейк, d — «рівно», o — черга подачі, v — хто подає, v0 — хто починав тайбрейк, over, win.
//! Правила — «r»: m — 1 гра на очки, d — рівно, s — сети, to — до скількох геймів, n — скільки очок у матчі.
//! Міняєш правила на сервері — міняй і тут; звірка — watch/README.md, розділ «Звірка рушія».
module PadelScore {
    function copy(x as Dictionary) as Dictionary {
        var sets = x["s"] as Array;
        return {
            "p" => pair(x["p"]), "g" => pair(x["g"]), "w" => pair(x["w"]), "s" => sets.slice(0, null),
            "tb" => x["tb"], "to" => x["to"], "sb" => x["sb"], "d" => x["d"], "o" => x["o"], "v" => x["v"],
            "v0" => x["v0"], "over" => x["over"], "win" => x["win"]
        };
    }

    function pair(a) as Array { return [a[0], a[1]]; }

    function decLimit(r as Dictionary) as Number {
        var d = r["d"];
        return "golden".equals(d) ? 1 : "star".equals(d) ? 3 : 1000000;
    }

    function isDecider(x as Dictionary, r as Dictionary) as Boolean {
        var p = x["p"] as Array;
        return r["m"] != 1 && x["tb"] != true && p[0] == p[1] && p[0] >= 3 && (x["d"] as Number) >= decLimit(r);
    }

    //! Очко команді t. Повертає події: "game", "brk", "set", "match", "ends"…
    function step(x as Dictionary, t as Number, r as Dictionary) as Array {
        var ev = [] as Array;
        if (x["over"] == true) { return ev; }
        var o = 1 - t;
        var p = x["p"] as Array;
        if (r["m"] == 1) {
            p[t] = p[t] + 1;
            var k = p[0] + p[1];
            var total = r["n"];
            if (total != null && k >= total) {
                x["over"] = true;
                x["win"] = p[0] == p[1] ? -1 : p[0] > p[1] ? 0 : 1;
                ev.add("match");
                return ev;
            }
            if (k % 4 == 0) { turn(x); ev.add("serve"); }
            return ev;
        }
        if (x["tb"] == true) {
            p[t] = p[t] + 1;
            var n = p[0] + p[1];
            if (p[t] >= x["to"] && p[t] - p[o] >= 2) { winSet(x, t, r, ev); return ev; }
            if (n % 2 == 1) { turn(x); }
            if (n % 6 == 0) { ev.add("ends"); }
            return ev;
        }
        if (isDecider(x, r)) { winGame(x, t, r, ev); return ev; }
        p[t] = p[t] + 1;
        if (p[t] >= 4 && p[t] - p[o] >= 2) { winGame(x, t, r, ev); return ev; }
        if (p[0] == p[1] && p[0] >= 3) {
            x["p"] = [3, 3];
            x["d"] = (x["d"] as Number) + 1;
            ev.add("deuce");
        }
        return ev;
    }

    function turn(x as Dictionary) as Void { x["v"] = ((x["v"] as Number) + 1) % 4; }

    function teamAt(x as Dictionary, i as Number) as Number {
        var s = (x["o"] as Array)[i] as String;
        return s.substring(0, 1).equals("A") ? 0 : 1;
    }

    function winGame(x as Dictionary, t as Number, r as Dictionary, ev as Array) as Void {
        var g = x["g"] as Array;
        if (teamAt(x, x["v"] as Number) != t) { ev.add("brk"); }
        g[t] = g[t] + 1;
        x["p"] = [0, 0];
        x["d"] = 0;
        turn(x);
        ev.add("game");
        var to = r["to"] as Number;
        if (g[t] >= to && g[t] - g[1 - t] >= 2) {
            winSet(x, t, r, ev);
        } else if (g[0] == to && g[1] == to) {
            x["tb"] = true;
            x["to"] = 7;
            x["v0"] = x["v"];
            ev.add("tb");
        } else if ((g[0] + g[1]) % 2 == 1) {
            ev.add("ends");
        }
    }

    function winSet(x as Dictionary, t as Number, r as Dictionary, ev as Array) as Void {
        var wasTb = x["tb"] == true;
        var stb = x["sb"] == true;
        var g = x["g"] as Array;
        if (!stb && wasTb) { g[t] = g[t] + 1; }
        (x["s"] as Array).add(stb ? pair(x["p"]) : pair(g));
        var w = x["w"] as Array;
        w[t] = w[t] + 1;
        if (wasTb) { x["v"] = ((x["v0"] as Number) + 1) % 4; }
        x["p"] = [0, 0];
        x["g"] = [0, 0];
        x["tb"] = false;
        x["sb"] = false;
        x["d"] = 0;
        var sets = r["s"];
        var need = "1".equals(sets) ? 1 : "free".equals(sets) ? 1000000 : 2;
        if (w[t] >= need) {
            x["over"] = true;
            x["win"] = t;
            ev.add("match");
            return;
        }
        ev.add("set");
        if ("3s".equals(sets) && w[0] == 1 && w[1] == 1) {
            x["tb"] = true;
            x["sb"] = true;
            x["to"] = 10;
            x["v0"] = x["v"];
            ev.add("stb");
        }
    }

    //! Напис очок команди: 0/15/30/40/AD або число.
    function label(x as Dictionary, r as Dictionary, t as Number) as String {
        var p = x["p"] as Array;
        if (r["m"] == 1 || x["tb"] == true) { return p[t].toString(); }
        if (p[t] >= 3 && p[1 - t] >= 3) { return p[t] > p[1 - t] ? "AD" : "40"; }
        return (["0", "15", "30", "40"] as Array<String>)[p[t] > 3 ? 3 : p[t]];
    }

    //! Підказка: [текст, команда (-1 — нічия)] або null.
    function hint(x as Dictionary, r as Dictionary) as Array? {
        if (x["over"] == true) { return null; }
        var p = x["p"] as Array;
        if (r["m"] == 1) {
            var total = r["n"];
            return total != null && p[0] + p[1] == total - 1 ? ["Останній розіграш", -1] : null;
        }
        var ev = [null, null] as Array;
        var win = [false, false] as Array;
        for (var t = 0; t < 2; t++) {
            var c = copy(x);
            ev[t] = step(c, t, r);
            win[t] = c["over"] == true && c["win"] == t;
        }
        for (var t = 0; t < 2; t++) { if (win[t]) { return ["Матч-бол", t]; } }
        for (var t = 0; t < 2; t++) { if (hit(ev[t], "set")) { return ["Сет-бол", t]; } }
        if (isDecider(x, r)) { return ["star".equals(r["d"]) ? "Star point" : "Золоте очко", -1]; }
        for (var t = 0; t < 2; t++) { if (hit(ev[t], "brk")) { return ["Брейк-пойнт", t]; } }
        if (x["tb"] == true) { return [x["sb"] == true ? "Супертайбрейк" : "Тайбрейк", -1]; }
        return null;
    }

    function hit(ev, k as String) as Boolean {
        for (var i = 0; i < ev.size(); i++) { if (k.equals(ev[i])) { return true; } }
        return false;
    }

    //! Наскільки велика подія: 3 — матч чи сет, 2 — гейм, 1 — очко.
    function strength(ev as Array) as Number {
        return hit(ev, "match") || hit(ev, "set") ? 3 : hit(ev, "game") ? 2 : 1;
    }
}
