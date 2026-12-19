import Toybox.Lang;
import Toybox.Communications;
import Toybox.Application.Storage;
import Toybox.Timer;
import Toybox.WatchUi;
import Toybox.Attention;
import Toybox.Sensor;
import Toybox.ActivityMonitor;
import Toybox.System;

//! Усе, що знає годинник: ключ, режим (код / чекаю / матч), черга дій, пульс за матч.
//! Сервер — src/Hlechyky/Padel/PadelWatch.cs; годинник ходить у мережу через телефон (Garmin Connect).
class PadelModel {
    //! :start — з'єднуюсь, :pair — показую код, :wait — нема матчу, :match — табло
    var mode as Symbol = :start;
    var code as String? = null;
    var name as String? = null;
    var match as Dictionary? = null;
    var note as String? = null;
    var noteBad as Boolean = false;
    var busy as Boolean = false;
    var offline as Boolean = false;

    //! Як часто питати сервер, мс. Пульс шлемо раз на хвилину й наприкінці матчу.
    const POLL = 3000;
    const HR_EVERY = 60000;
    //! Повторний тиць за стільки мс не рахується — щоб мокрий палець не поставив два очки.
    const TAP_GAP = 700;

    hidden var _key as String? = null;
    hidden var _queue as Array<Dictionary> = [];
    hidden var _timer as Timer.Timer;
    hidden var _lastPoint as Number = -100000;
    hidden var _noteUntil as Number = 0;
    hidden var _sending as String? = null;

    hidden var _hrId as String? = null;
    hidden var _hrSum as Number = 0;
    hidden var _hrN as Number = 0;
    hidden var _hrMax as Number = 0;
    hidden var _kcal0 as Number? = null;
    hidden var _hrSentAt as Number = 0;
    hidden var _hrDone as Boolean = false;

    function initialize() {
        var k = Storage.getValue("key");
        _key = k instanceof String ? k : null;
        _timer = new Timer.Timer();
    }

    function start() as Void {
        _timer.start(method(:tick), POLL, true);
        Sensor.setEnabledSensors([Sensor.SENSOR_HEARTRATE]);
        Sensor.enableSensorEvents(method(:onSensor));
        tick();
    }

    function stop() as Void {
        _timer.stop();
        Sensor.enableSensorEvents(null);
    }

    // ------------------------------------------------------------------ що бачить екран

    function live() as Boolean {
        var m = match;
        return mode == :match && m != null && m["over"] != true;
    }

    //! Моя команда (0/1) або -1 — я не граю, лише керую.
    function myTeam() as Number {
        var m = match;
        if (m == null) { return -1; }
        var v = m["me"];
        return v instanceof Number ? v : -1;
    }

    //! Хто ліворуч: моя команда; якщо не граю — перша.
    function leftTeam() as Number {
        return myTeam() == 1 ? 1 : 0;
    }

    function noteNow() as String? {
        if (note != null && System.getTimer() > _noteUntil) { note = null; }
        return note;
    }

    function say(text as String, bad as Boolean) as Void {
        note = text;
        noteBad = bad;
        _noteUntil = System.getTimer() + 3500;
    }

    // ------------------------------------------------------------------ дії

    //! Очко команді t (0/1).
    function point(t as Number) as Void {
        if (!live()) { return; }
        var now = System.getTimer();
        if (now - _lastPoint < TAP_GAP) { return; }
        _lastPoint = now;
        enqueue({ "a" => "point", "t" => t });
    }

    function undo() as Void {
        if (mode != :match || match == null) { return; }
        enqueue({ "a" => "undo" });
    }

    function recap() as Void {
        if (mode != :match || match == null) { return; }
        enqueue({ "a" => "recap" });
    }

    function refresh() as Void {
        tick();
    }

    hidden function enqueue(item as Dictionary) as Void {
        if (_queue.size() >= 3) { return; }
        _queue.add(item);
        if (!busy) { sendNext(); }
        WatchUi.requestUpdate();
    }

    // ------------------------------------------------------------------ мережа

    function tick() as Void {
        if (busy) { return; }
        if (_queue.size() > 0) { sendNext(); return; }
        if (heartDue()) { sendHeart(); return; }
        if (_key == null) {
            post("watch/pair", {}, method(:onPair));
        } else if (mode == :pair) {
            get("watch/me", method(:onMe));
        } else {
            get("watch/match", method(:onMatch));
        }
    }

    hidden function headers(json as Boolean) as Dictionary {
        var h = {} as Dictionary;
        if (json) { h["Content-Type"] = Communications.REQUEST_CONTENT_TYPE_JSON; }
        if (_key != null) { h["X-Watch"] = _key; }
        return h;
    }

    hidden function get(path as String, cb as Method) as Void {
        busy = true;
        Communications.makeWebRequest(BASE_URL + "/api/padel/" + path, null, {
            :method => Communications.HTTP_REQUEST_METHOD_GET,
            :headers => headers(false),
            :responseType => Communications.HTTP_RESPONSE_CONTENT_TYPE_JSON
        }, cb);
    }

    hidden function post(path as String, body as Dictionary, cb as Method) as Void {
        busy = true;
        Communications.makeWebRequest(BASE_URL + "/api/padel/" + path, body, {
            :method => Communications.HTTP_REQUEST_METHOD_POST,
            :headers => headers(true),
            :responseType => Communications.HTTP_RESPONSE_CONTENT_TYPE_JSON
        }, cb);
    }

    //! Відповіді нема — телефон далеко чи без інтернету (коди Connect IQ від'ємні).
    hidden function lost(code as Number) as Boolean {
        offline = code <= 0;
        if (offline) { WatchUi.requestUpdate(); }
        return offline;
    }

    hidden function forget() as Void {
        _key = null;
        Storage.deleteValue("key");
        mode = :start;
        match = null;
        _queue = [];
    }

    function onPair(code as Number, data as Dictionary or String or Null) as Void {
        busy = false;
        if (lost(code)) { return; }
        if (code == 200 && data instanceof Dictionary) {
            _key = data["key"] as String;
            Storage.setValue("key", _key);
            self.code = data["code"] as String;
            mode = :pair;
        } else {
            say("Сервер не дав коду", true);
        }
        WatchUi.requestUpdate();
    }

    function onMe(code as Number, data as Dictionary or String or Null) as Void {
        busy = false;
        if (lost(code)) { return; }
        if (code == 200 && data instanceof Dictionary) {
            var st = data["state"];
            if ("ok".equals(st)) {
                name = data["name"] as String?;
                mode = :wait;
                buzz(2);
                tick();
            } else if ("gone".equals(st)) {
                forget();
            }
        }
        WatchUi.requestUpdate();
    }

    function onMatch(code as Number, data as Dictionary or String or Null) as Void {
        busy = false;
        if (lost(code)) { return; }
        if (code == 401) {
            forget();
        } else if (code == 200 && data instanceof Dictionary) {
            name = data["name"] as String?;
            var m = data["match"];
            if (m instanceof Dictionary) {
                match = m;
                mode = :match;
            } else {
                match = null;
                mode = :wait;
            }
        }
        WatchUi.requestUpdate();
    }

    hidden function sendNext() as Void {
        var m = match;
        if (_queue.size() == 0 || m == null) { _queue = []; return; }
        var item = _queue[0];
        _queue = _queue.slice(1, null);
        var body = { "id" => m["id"], "a" => item["a"], "seq" => m["seq"] };
        if (item["t"] != null) { body["t"] = item["t"]; }
        _sending = item["a"] as String;
        post("watch/act", body, method(:onAct));
        WatchUi.requestUpdate();
    }

    function onAct(code as Number, data as Dictionary or String or Null) as Void {
        busy = false;
        var a = _sending;
        _sending = null;
        if (lost(code)) {
            _queue = [];
            say("Нема зв'язку з телефоном", true);
            buzz(-1);
            return;
        }
        if (data instanceof Dictionary && data["match"] instanceof Dictionary) {
            match = data["match"] as Dictionary;
        }
        if (code == 200) {
            if ("undo".equals(a)) {
                say("Скасовано", false);
                buzz(2);
            } else if ("recap".equals(a)) {
                say("Глек каже рахунок", false);
                buzz(1);
            } else {
                buzz(strength());
            }
        } else {
            _queue = [];
            var msg = data instanceof Dictionary ? data["message"] : null;
            say(msg instanceof String ? msg : "Не вийшло (" + code + ")", true);
            buzz(-1);
        }
        WatchUi.requestUpdate();
        if (_queue.size() > 0) { sendNext(); }
    }

    //! Наскільки велика подія останньої дії: 3 — матч чи сет, 2 — гейм, 1 — очко.
    hidden function strength() as Number {
        var m = match;
        if (m == null) { return 1; }
        var ev = m["ev"];
        if (!(ev instanceof Array)) { return 1; }
        var s = 1;
        for (var i = 0; i < ev.size(); i++) {
            var e = ev[i];
            if ("match".equals(e) || "set".equals(e)) { s = 3; }
            else if ("game".equals(e) && s < 2) { s = 2; }
        }
        return s;
    }

    //! 1 — коротко, 2 — двічі, 3 — довго, -1 — тричі швидко (не вийшло).
    function buzz(kind as Number) as Void {
        if (!(Attention has :vibrate)) { return; }
        var p;
        if (kind == 1) {
            p = [new Attention.VibeProfile(60, 80)];
        } else if (kind == 2) {
            p = [new Attention.VibeProfile(70, 90), new Attention.VibeProfile(0, 90), new Attention.VibeProfile(70, 90)];
        } else if (kind == 3) {
            p = [new Attention.VibeProfile(100, 600)];
        } else {
            p = [new Attention.VibeProfile(100, 70), new Attention.VibeProfile(0, 60), new Attention.VibeProfile(100, 70),
                 new Attention.VibeProfile(0, 60), new Attention.VibeProfile(100, 70)];
        }
        Attention.vibrate(p);
    }

    // ------------------------------------------------------------------ пульс

    function onSensor(info as Sensor.Info) as Void {
        var hr = info.heartRate;
        var m = match;
        if (hr == null || m == null || mode != :match || myTeam() < 0 || m["over"] == true) { return; }
        var id = m["id"] as String;
        if (_hrId == null || !_hrId.equals(id)) {
            _hrId = id;
            _hrSum = 0;
            _hrN = 0;
            _hrMax = 0;
            _hrDone = false;
            _hrSentAt = System.getTimer();
            _kcal0 = ActivityMonitor.getInfo().calories;
        }
        _hrSum += hr;
        _hrN += 1;
        if (hr > _hrMax) { _hrMax = hr; }
    }

    //! Час слати пульс: щохвилини під час матчу, і раз — коли він скінчився (заміри від 30 с).
    hidden function heartDue() as Boolean {
        var m = match;
        if (_hrId == null || _hrN < 30 || _hrDone || m == null) { return false; }
        if (!_hrId.equals(m["id"])) { return true; }   // уже інший матч — дослати старий
        if (m["over"] == true) { return true; }
        return System.getTimer() - _hrSentAt >= HR_EVERY;
    }

    hidden function sendHeart() as Void {
        var body = { "id" => _hrId, "avg" => _hrSum / _hrN, "max" => _hrMax, "sec" => _hrN };
        var k = ActivityMonitor.getInfo().calories;
        if (k != null && _kcal0 != null && k >= _kcal0) { body["kcal"] = k - _kcal0; }
        _hrSentAt = System.getTimer();
        var m = match;
        if (m == null || m["over"] == true || !_hrId.equals(m["id"])) { _hrDone = true; }
        post("watch/hr", body, method(:onHeart));
    }

    function onHeart(code as Number, data as Dictionary or String or Null) as Void {
        busy = false;
        lost(code);
    }
}
