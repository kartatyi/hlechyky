import Toybox.Lang;
import Toybox.Communications;
import Toybox.Application.Storage;
import Toybox.Timer;
import Toybox.Time;
import Toybox.WatchUi;
import Toybox.Attention;
import Toybox.Sensor;
import Toybox.System;

//! Усе, що знає годинник: ключ, режим (код / чекаю / матч), рахунок і черга дій, які ще не на сайті.
//! Натиск міняє рахунок одразу — рахує сам (PadelScore), а сайт наздоганяє: кожна дія має номер, тож надіслана двічі
//! ляже раз. Без зв'язку черга чекає й переживає навіть вихід із застосунку. Сервер — src/Hlechyky/Padel/PadelWatch.cs.
class PadelModel {
    //! :start — з'єднуюсь, :pair — показую код, :wait — нема матчу, :match — табло
    var mode as Symbol = :start;
    var code as String? = null;
    var name as String? = null;
    //! Матч, яким його востаннє бачив сервер, і стан поверх нього — з діями, що ще летять.
    var match as Dictionary? = null;
    var x as Dictionary? = null;
    //! Пари турніру: of — раундів, cur / nxt — раунд, що йде, і наступний.
    var tour as Dictionary? = null;
    //! На табло інший рахунок, ніж той, від якого рахував годинник: чекаємо рішення людини.
    var clash as Boolean = false;
    //! Питання на весь екран: :clash, :workout, :idle, :leave, :drop — або null. Сторінка: 0 — табло, 1 і 2 — пари.
    var ask as Symbol? = null;
    var page as Number = 0;
    var offline as Boolean = false;
    var note as String? = null;
    var workout as PadelWorkout = new PadelWorkout();

    //! Спалах половини після натиску: чия, коли, яка була цифра. Кільце: коли полетіло й коли дійшло.
    var flashTeam as Number = -1;
    var flashAt as Number = -100000;
    var flashOld as String = "";
    var sentAt as Number = -100000;
    var landedAt as Number = -100000;

    //! Як часто питати сервер, мс: під час матчу, поки чекаємо матчу, і знову — коли не дійшло.
    const POLL = 3000;
    const IDLE = 5000;
    const RETRY = 2000;
    //! Довше не чекаємо: відповідь через телефон або приходить за кілька секунд, або не прийде.
    const PATIENCE = 12000;
    //! Друге очко тій самій команді за стільки мс не рахується: два розіграші так швидко не бувають.
    const TAP_GAP = 2000;
    //! Пульс збираємо, поки грають, і ще стільки секунд після (перерви між матчами турніру).
    const PULSE_AFTER = 2400;
    //! Стільки мс нове питання не слухає натисків: могли саме бити по табло.
    const ASK_GUARD = 700;
    const FLASH = 650;
    const LANDED = 900;

    hidden var _key as String? = null;
    hidden var _pend as Array<Dictionary> = [];    // n — номер, a — p0/p1/u/r, at — коли натиснули (unix), sent — уже летіла
    hidden var _back as Array<Dictionary?> = [];   // попередні стани, щоб «скасувати» було видно одразу
    hidden var _n as Number = 0;
    hidden var _th as String = "";
    hidden var _timer as Timer.Timer = new Timer.Timer();
    hidden var _anim as Timer.Timer = new Timer.Timer();
    hidden var _animOn as Boolean = false;
    hidden var _req as Number = 0;
    hidden var _busy as Symbol? = null;            // :poll, :ops або :pair
    hidden var _askedAt as Number = -100000;
    hidden var _lastPoint as Array<Number> = [-100000, -100000];
    hidden var _noteUntil as Number = 0;
    hidden var _liveAt as Number = 0;
    hidden var _pulse as PadelPulse = new PadelPulse();
    hidden var _force as Boolean = false;
    hidden var _askSince as Number = 0;
    hidden var _seen as Boolean = false;

    function initialize() {
        var k = Storage.getValue("key");
        _key = k instanceof String ? k : null;
        var n = Storage.getValue("n");
        _n = n instanceof Number ? n : 0;
        restore();
    }

    function start() as Void {
        _timer.start(method(:tick), 1000, true);
        Sensor.setEnabledSensors([Sensor.SENSOR_HEARTRATE]);
        Sensor.enableSensorEvents(method(:onSensor));
        tick();
    }

    function stop() as Void {
        _timer.stop();
        _anim.stop();
        Sensor.enableSensorEvents(null);
        // систему не питаємо: закрили годинник — тренування краще зберегти, ніж загубити
        workout.save();
        keep();
    }

    // ------------------------------------------------------------------ що бачить екран

    function live() as Boolean {
        var s = x;
        return mode == :match && match != null && s != null && s["over"] != true && !"abandoned".equals(match["status"]);
    }

    //! Моя команда (0/1) або -1 — я не граю, лише керую.
    function myTeam() as Number {
        var m = match;
        if (m == null) { return -1; }
        var v = m["me"];
        return v instanceof Number ? v : -1;
    }

    //! Хто вгорі: моя команда; якщо не граю — перша.
    function topTeam() as Number { return myTeam() == 1 ? 1 : 0; }

    //! Скільки очок ще не на сайті («Скільки?» — не рахунок).
    function waiting() as Number {
        var n = 0;
        for (var i = 0; i < _pend.size(); i++) { if (!"r".equals(_pend[i]["a"])) { n += 1; } }
        return n;
    }

    //! Моє ім'я так, як сервер пише його в парах (PadelMatches.Short).
    function shortName() as String {
        var n = name;
        return n == null ? "" : n.length() <= 10 ? n : n.substring(0, 9) + "…";
    }

    //! Сторінки по колу: табло → пари зараз → пари далі → табло.
    function turn(to as Number) as Void {
        page = tour == null ? 0 : (to + 3) % 3;
        WatchUi.requestUpdate();
    }

    function noteNow() as String? {
        if (note != null && System.getTimer() > _noteUntil) { note = null; }
        return note;
    }

    function say(text as String) as Void {
        note = text;
        _noteUntil = System.getTimer() + 2000;
    }

    // ------------------------------------------------------------------ питання

    function put(what as Symbol) as Void {
        ask = what;
        page = 0;
        _askSince = System.getTimer();
        WatchUi.requestUpdate();
    }

    //! Що питаємо: lines — текст, top / bottom — відповіді навпроти верхньої й нижньої кнопок, warn — верхня небезпечна.
    function question() as Dictionary {
        if (ask == :clash) {
            var m = match as Dictionary;
            return { :lines => ["На табло " + PadelView.score(m["x"] as Dictionary, m["r"] as Dictionary, topTeam()), "рахунок змінили без тебе",
                "твоїх натисків: " + waiting()], :top => "Ні, вже є", :bottom => "Додати мої" };
        }
        if (ask == :workout) { return { :lines => ["Писати тренування?", "«Падел» у Garmin Connect"], :top => "Писати", :bottom => "Ні" }; }
        if (ask == :idle) { return { :lines => ["Дограли?", "тренування " + workout.time()], :top => "Зберегти", :bottom => "Ще граємо" }; }
        if (ask == :leave) { return { :lines => ["Вийти?", "тренування " + workout.time() + " збережу"], :top => "Вийти", :bottom => "Лишитись" }; }
        return { :lines => ["Викинути запис?", workout.time() + " зникне назавжди"], :top => "Викинути", :bottom => "Грати далі", :warn => true };
    }

    function answer(top as Boolean) as Void {
        if (System.getTimer() - _askSince < ASK_GUARD) { return; }
        var q = ask;
        ask = null;
        buzz(1);
        if (q == :clash) { resolve(!top); }
        else if (q == :workout) { if (top) { record(); } else { workout.no(); } }
        else if (q == :idle) { if (top) { saved(); } else { _liveAt = Time.now().value(); } }
        else if (q == :leave) { if (top) { saved(); System.exit(); } }
        else if (q == :drop && top) { workout.drop(); say("запис викинуто"); }
        WatchUi.requestUpdate();
    }

    function record() as Void {
        var id = live() && myTeam() >= 0 ? match["id"] as String : null;
        _liveAt = Time.now().value();
        say(workout.begin(id) ? "тренування пишеться" : "запис не почався");
        WatchUi.requestUpdate();
    }

    function saved() as Void { say(workout.save() ? "тренування збережено" : "не збереглось"); }

    function leave() as Void { if (workout.on()) { put(:leave); } else { System.exit(); } }

    //! Коли питати самим: перший мій матч вечора і довга тиша після гри.
    hidden function maybeAsk() as Void {
        if (ask != null) { return; }
        if (clash) { put(:clash); return; }
        if (live() && myTeam() >= 0 && workout.shouldAsk()) { workout.asked(); put(:workout); buzz(2); }
        else if (workout.on() && !live() && Time.now().value() - _liveAt > PULSE_AFTER) { put(:idle); buzz(-1); }
    }

    // ------------------------------------------------------------------ дії

    //! Очко команді t (0/1): видно й чутно тієї ж миті.
    function point(t as Number) as Void {
        var s = x;
        if (!live() || s == null || clash) { return; }
        var now = System.getTimer();
        if (now - _lastPoint[t] < TAP_GAP) { say("уже зараховано"); WatchUi.requestUpdate(); return; }
        _lastPoint[t] = now;
        var r = match["r"] as Dictionary;
        flashOld = PadelScore.label(s, r, t);
        _back.add(PadelScore.copy(s));
        var ev = PadelScore.step(s, t, r);
        flashTeam = t;
        flashAt = now;
        buzz(PadelScore.strength(ev));
        push(t == 0 ? "p0" : "p1");
    }

    function undo() as Void {
        if (mode != :match || match == null || clash) { return; }
        var last = _pend.size() > 0 ? _pend[_pend.size() - 1] : null;
        _lastPoint = [-100000, -100000];
        flashTeam = -1;
        buzz(2);
        if (_back.size() > 0) {
            x = _back[_back.size() - 1];
            _back = _back.slice(0, _back.size() - 1);
            say("скасовано");
        } else {
            say("скасовую…");
        }
        // очко ще нікуди не летіло — просто забуваємо його
        if (last != null && last["sent"] != true && ("p0".equals(last["a"]) || "p1".equals(last["a"]))) {
            _pend = _pend.slice(0, _pend.size() - 1);
            keep();
            animate();
            return;
        }
        push("u");
    }

    function recap() as Void {
        if (mode != :match || match == null || clash) { return; }
        say("Глек каже рахунок");
        buzz(1);
        push("r");
    }

    //! Рішення, коли на табло інший рахунок: додати мої дії поверх чи забути їх.
    hidden function resolve(add as Boolean) as Void {
        clash = false;
        if (!add) { _pend = []; }
        rebase();
        keep();
        tick();
        WatchUi.requestUpdate();
    }

    function refresh() as Void {
        _askedAt = -100000;
        _th = "";
        tick();
    }

    hidden function push(a as String) as Void {
        _n += 1;
        Storage.setValue("n", _n);
        _pend.add({ "n" => _n, "a" => a, "at" => Time.now().value() });
        sentAt = System.getTimer();
        keep();
        // порожній запит, що саме летить, дії не варті: кидаємо його й шлемо одразу
        if (_busy == :poll) { abandon(); }
        if (_busy == null) { send(); }
        animate();
    }

    // ------------------------------------------------------------------ стан поверх сервера

    //! Стан сервера + дії, що ще не дійшли.
    hidden function rebase() as Void {
        var m = match;
        if (m == null || !(m["x"] instanceof Dictionary)) { x = null; return; }
        var r = m["r"] as Dictionary;
        var s = PadelScore.copy(m["x"] as Dictionary);
        _back = m["u"] instanceof Dictionary ? [PadelScore.copy(m["u"] as Dictionary)] : [];
        for (var i = 0; i < _pend.size(); i++) {
            var a = _pend[i]["a"];
            if ("p0".equals(a) || "p1".equals(a)) {
                _back.add(PadelScore.copy(s));
                PadelScore.step(s, "p0".equals(a) ? 0 : 1, r);
            } else if ("u".equals(a) && _back.size() > 0) {
                s = _back[_back.size() - 1];
                _back = _back.slice(0, _back.size() - 1);
            }
        }
        x = s;
    }

    //! Черга й останній матч — у пам'ять годинника: застосунок закрили без зв'язку — дійде після відкриття.
    hidden function keep() as Void {
        if (_pend.size() == 0 || match == null) { Storage.deleteValue("q"); return; }
        Storage.setValue("q", { "m" => match, "p" => _pend });
    }

    hidden function restore() as Void {
        var q = Storage.getValue("q");
        if (!(q instanceof Dictionary) || !(q["m"] instanceof Dictionary) || !(q["p"] instanceof Array)) { return; }
        match = q["m"] as Dictionary;
        _pend = q["p"] as Array<Dictionary>;
        mode = :match;
        rebase();
    }

    // ------------------------------------------------------------------ мережа

    function tick() as Void {
        var now = System.getTimer();
        if (_busy != null && now - _askedAt > PATIENCE) { abandon(); offline = true; }
        if (_busy == null) {
            var wait = _pend.size() > 0 && !clash ? (offline ? RETRY : 0) : mode == :match ? POLL : IDLE;
            if (now - _askedAt >= wait) { send(); }
        }
        maybeAsk();
        WatchUi.requestUpdate();
    }

    //! Кинути запит, що летить: його відповідь уже не слухаємо (номер інший). Дії це не губить — вони в черзі.
    hidden function abandon() as Void {
        _req += 1;
        _busy = null;
        _pulse.lost();
        Communications.cancelAllRequests();
    }

    hidden function send() as Void {
        if (_key == null) { call("watch/pair", {}, :pair); return; }
        if (mode == :pair) { call("watch/me", null, :pair); return; }
        var body = { "t" => _th } as Dictionary;
        var ops = false;
        var m = match;
        if (m != null && _pend.size() > 0 && !clash) {
            var now = Time.now().value();
            var s = "";
            for (var i = 0; i < _pend.size() && i < 60; i++) {
                var p = _pend[i];
                var ago = now - (p["at"] as Number);
                s += (i > 0 ? " " : "") + p["n"] + p["a"] + "@" + (ago > 0 ? ago : 0);
                p["sent"] = true;
            }
            body["id"] = m["id"];
            body["base"] = m["j"];
            body["ops"] = s;
            ops = true;
        }
        _pulse.fill(body, _force);
        call("watch/sync", body, ops ? :ops : :poll);
    }

    hidden function call(path as String, body as Dictionary?, kind as Symbol) as Void {
        _req += 1;
        _busy = kind;
        _askedAt = System.getTimer();
        var h = {} as Dictionary;
        if (body != null) { h["Content-Type"] = Communications.REQUEST_CONTENT_TYPE_JSON; }
        if (_key != null) { h["X-Watch"] = _key; }
        Communications.makeWebRequest(BASE_URL + "/api/padel/" + path, body, {
            :method => body == null ? Communications.HTTP_REQUEST_METHOD_GET : Communications.HTTP_REQUEST_METHOD_POST,
            :headers => h,
            :responseType => Communications.HTTP_RESPONSE_CONTENT_TYPE_JSON
        }, new PadelReply(self, _req).method(:got));
    }

    function onAnswer(code as Number, data as Dictionary or String or Null, req as Number) as Void {
        if (req != _req) { return; }
        var kind = _busy;
        _busy = null;
        // 200 і 401 каже лише наш сервер; решта (телефона нема, сайт саме оновлюється, чужа сторінка) — «нема зв'язку»:
        // черга чекає, нічого не губимо
        offline = code != 200 && code != 401;
        if (offline) {
            _pulse.lost();
        } else if (_key == null) {
            onPair(code, data);
        } else if (mode == :pair) {
            onMe(code, data);
        } else if (code == 401) {
            forget();
        } else if (code == 200 && data instanceof Dictionary) {
            onSync(data, kind == :ops);
        } else {
            _pulse.lost();
            offline = true;
        }
        WatchUi.requestUpdate();
        // натиснули, поки летіло, — решту одразу
        if (!offline && _busy == null && _pend.size() > 0 && !clash && mode == :match) { send(); }
    }

    hidden function onPair(code as Number, data) as Void {
        if (code == 200 && data instanceof Dictionary) {
            _key = data["key"] as String;
            Storage.setValue("key", _key);
            self.code = data["code"] as String;
            mode = :pair;
        } else {
            say("Сервер не дав коду");
        }
    }

    hidden function onMe(code as Number, data) as Void {
        if (code != 200 || !(data instanceof Dictionary)) { return; }
        var st = data["state"];
        if ("ok".equals(st)) {
            name = data["name"] as String?;
            mode = :wait;
            buzz(2);
            _askedAt = -100000;
        } else if ("gone".equals(st)) {
            forget();
        }
    }

    hidden function forget() as Void {
        _key = null;
        Storage.deleteValue("key");
        mode = :start;
        match = null;
        x = null;
        _pend = [];
        keep();
    }

    hidden function onSync(d as Dictionary, ops as Boolean) as Void {
        _pulse.sent();
        _force = false;
        name = d["name"] as String?;
        if (d["th"] instanceof String && !_th.equals(d["th"])) {
            _th = d["th"] as String;
            tour = d["tour"] instanceof Dictionary ? d["tour"] as Dictionary : null;
        }
        var done = d["done"];
        if (done instanceof Number && done > 0) {
            var rest = [] as Array<Dictionary>;
            for (var i = 0; i < _pend.size(); i++) { if ((_pend[i]["n"] as Number) > done) { rest.add(_pend[i]); } }
            _pend = rest;
        }
        var was = match;
        var m = d["match"];
        // дії ще чекають, а сервер показує інший матч (мій уже скінчили на табло) — спершу віддаємо чергу
        if (_pend.size() > 0 && !ops && was != null && (!(m instanceof Dictionary) || !(was["id"] as String).equals(m["id"]))) { return; }
        if (m instanceof Dictionary) {
            var fresh = was == null || !(m["id"] as String).equals(was["id"]);
            match = m;
            mode = :match;
            if (fresh) {
                _lastPoint = [-100000, -100000];
                flashTeam = -1;
                page = 0;
                if (m["over"] != true && _seen) { buzz(2); }
            }
        } else {
            match = null;
            mode = :wait;
        }
        _seen = true;
        // питання чекає на людину: звичайне опитування його не знімає, лише освіжає рахунок на табло
        var clashWas = clash;
        clash = (clash || d["clash"] == true) && _pend.size() > 0;
        var overWas = x != null && x["over"] == true;
        rebase();
        if (x != null && x["over"] == true && !overWas) { _force = true; }   // кінець — підсумок пульсу одразу
        if (live() && myTeam() >= 0) {
            _liveAt = Time.now().value();
            workout.match(match["id"] as String);
        }
        if (ops && !clash && waiting() == 0) { landedAt = System.getTimer(); }
        if (d["message"] instanceof String) { say(d["message"] as String); }
        if (clash && !clashWas) { buzz(-1); }
        maybeAsk();
        keep();
        animate();
    }

    // ------------------------------------------------------------------ рух на екрані

    //! Плавно — лише поки триває спалах чи кільце, далі вистачає секундного кроку.
    hidden function animate() as Void {
        if (!_animOn) { _animOn = true; _anim.start(method(:onAnim), 60, true); }
        WatchUi.requestUpdate();
    }

    function onAnim() as Void {
        var now = System.getTimer();
        if (now - flashAt > FLASH && now - landedAt > LANDED && now - sentAt > 1500) {
            _anim.stop();
            _animOn = false;
        }
        WatchUi.requestUpdate();
    }

    //! 1 — очко, 2 — гейм чи «скасовано», 3 — сет чи матч, -1 — треба глянути на екран.
    function buzz(kind as Number) as Void {
        if (!(Attention has :vibrate)) { return; }
        var p;
        if (kind == 1) {
            p = [new Attention.VibeProfile(75, 110)];
        } else if (kind == 2) {
            p = [new Attention.VibeProfile(75, 110), new Attention.VibeProfile(0, 90), new Attention.VibeProfile(75, 110)];
        } else if (kind == 3) {
            p = [new Attention.VibeProfile(100, 600)];
        } else {
            p = [new Attention.VibeProfile(100, 70), new Attention.VibeProfile(0, 60), new Attention.VibeProfile(100, 70),
                 new Attention.VibeProfile(0, 60), new Attention.VibeProfile(100, 70)];
        }
        Attention.vibrate(p);
    }

    function onSensor(info as Sensor.Info) as Void {
        var hr = info.heartRate;
        if (hr == null || (!workout.on() && Time.now().value() - _liveAt > PULSE_AFTER)) { return; }
        _pulse.beat(hr, live() && myTeam() >= 0 ? match["id"] as String : null);
    }
}

//! Відповідь на один запит, з його номером. Не :context: скасований запит система відповідає без нього, і обробник на три
//! аргументи валить застосунок.
class PadelReply {
    hidden var _m as PadelModel;
    hidden var _req as Number;

    function initialize(m as PadelModel, req as Number) {
        _m = m;
        _req = req;
    }

    function got(code as Number, data as Dictionary or String or Null) as Void { _m.onAnswer(code, data, _req); }
}
