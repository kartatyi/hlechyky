import Toybox.Activity;
import Toybox.ActivityRecording;
import Toybox.Application.Storage;
import Toybox.Lang;
import Toybox.Time;

//! Тренування «Падел» у Garmin Connect: один запис на вечір, кожен новий матч — нове коло. Питаємо раз — на першому
//! матчі, де граєш; «Ні» — до завтра мовчимо. Кінець — лише через питання (PadelAsk), випадково не закрити.
class PadelWorkout {
    hidden var _s as ActivityRecording.Session?;
    hidden var _matches as Number = 0;
    hidden var _matchId as String? = null;
    hidden var _startAt as Number = 0;
    hidden var _asked as Boolean = false;

    function on() as Boolean { return _s != null; }
    function matches() as Number { return _matches; }

    //! Хвилини від початку: «1:52».
    function time() as String {
        var m = (Time.now().value() - _startAt) / 60;
        return (m / 60) + ":" + (m % 60).format("%02d");
    }

    hidden function today() as Number {
        return Time.today().value();
    }

    //! Чи час спитати (лише раз за запуск і не після «Ні» сьогодні).
    function shouldAsk() as Boolean {
        return !on() && !_asked && Storage.getValue("wno") != today();
    }

    function asked() as Void { _asked = true; }
    function no() as Void { Storage.setValue("wno", today()); }

    function begin(matchId as String?) as Boolean {
        if (on()) { return true; }
        _asked = true;
        try {
            var s = ActivityRecording.createSession({
                :name => "Падел", :sport => Activity.SPORT_RACKET, :subSport => Activity.SUB_SPORT_PADEL
            });
            if (!s.start()) { s.discard(); return false; }
            _s = s;
        } catch (e) {
            return false;
        }
        _startAt = Time.now().value();
        _matchId = matchId;
        _matches = matchId == null ? 0 : 1;
        return true;
    }

    //! Почався матч: наступне коло (перше коло вже йде від початку запису).
    function match(id as String) as Void {
        var s = _s;
        if (s == null || id.equals(_matchId)) { return; }
        if (_matches > 0) { s.addLap(); }
        _matchId = id;
        _matches += 1;
    }

    function save() as Boolean {
        var s = _s;
        if (s == null) { return true; }
        _s = null;
        if (s.isRecording()) { s.stop(); }
        return s.save();
    }

    function drop() as Void {
        var s = _s;
        if (s == null) { return; }
        _s = null;
        if (s.isRecording()) { s.stop(); }
        s.discard();
    }
}
