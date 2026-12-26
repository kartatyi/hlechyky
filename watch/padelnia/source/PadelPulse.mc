import Toybox.ActivityMonitor;
import Toybox.Lang;
import Toybox.Time;

//! Пульс: середнє за кожні 10 секунд для графіків на сайті й підсумок за матч (середній, найвищий, калорії).
//! Їде разом із рахунком, окремих запитів не робить; без зв'язку чекає (до 6 годин).
class PadelPulse {
    const STEP = 10;
    const MAX = 2160;
    //! Скільки замірів за раз і як часто, с.
    const CHUNK = 120;
    const EVERY = 60;

    hidden var _v as Array<Number> = [];
    hidden var _slot as Number = 0;      // 10-секундка, що збирається зараз
    hidden var _sum as Number = 0;
    hidden var _n as Number = 0;
    hidden var _end as Number = 0;       // 10-секундка останнього заміру в _v
    hidden var _sentAt as Number = 0;
    hidden var _sending as Number = 0;

    hidden var _id as String? = null;
    hidden var _mSum as Number = 0;
    hidden var _mN as Number = 0;
    hidden var _mMax as Number = 0;
    hidden var _kcal0 as Number? = null;
    hidden var _mSentN as Number = 0;
    hidden var _mSending as Number = 0;

    //! Удар із датчика (раз на секунду). id — матч, де я граю і який ще живий, або null.
    function beat(hr as Number, id as String?) as Void {
        var slot = Time.now().value() / STEP;
        if (slot != _slot) { close(); _slot = slot; }
        _sum += hr;
        _n += 1;
        if (id == null) { return; }
        if (_id == null || !_id.equals(id)) {
            _id = id;
            _mSum = 0;
            _mN = 0;
            _mMax = 0;
            _mSentN = 0;
            _kcal0 = ActivityMonitor.getInfo().calories;
        }
        _mSum += hr;
        _mN += 1;
        if (hr > _mMax) { _mMax = hr; }
    }

    hidden function close() as Void {
        if (_n > 0) {
            var gap = _v.size() == 0 ? 0 : _slot - _end - 1;
            if (gap >= MAX) { _v = []; gap = 0; }
            for (var i = 0; i < gap; i++) { _v.add(0); }
            _v.add(_sum / _n);
            _end = _slot;
            if (_v.size() > MAX && _sending == 0) { _v = _v.slice(_v.size() - MAX, null); }
        }
        _sum = 0;
        _n = 0;
    }

    //! Дописати в запит, що накопичилось. force — кінець матчу чи вихід: не чекати хвилини.
    function fill(body as Dictionary, force as Boolean) as Void {
        _sending = 0;
        _mSending = 0;
        var now = Time.now().value();
        if (!force && now - _sentAt < EVERY) { return; }
        var n = _v.size();
        if (n > 0) {
            var k = n > CHUNK ? CHUNK : n;
            var s = "";
            for (var i = 0; i < k; i++) { s += (i > 0 ? "," : "") + _v[i]; }
            body["p"] = s;
            var ago = now - (_end - (n - k)) * STEP;
            body["pa"] = ago > 0 ? ago : 0;
            _sending = k;
        }
        if (_id != null && _mN >= 30 && _mN != _mSentN) {
            var kc = ActivityMonitor.getInfo().calories;
            body["h"] = _id + "," + _mSum / _mN + "," + _mMax + "," + (kc != null && _kcal0 != null && kc >= _kcal0 ? kc - _kcal0 : "") + "," + _mN;
            _mSending = _mN;
        }
    }

    //! Сервер відповів: надіслане можна забути. Лишилось багато (довго не було зв'язку) — наступна порція одразу.
    function sent() as Void {
        if (_sending > 0) { _v = _v.slice(_sending, null); }
        if (_mSending > 0) { _mSentN = _mSending; }
        if (_sending > 0 || _mSending > 0) { _sentAt = _v.size() >= CHUNK / 2 ? 0 : Time.now().value(); }
        _sending = 0;
        _mSending = 0;
    }

    function lost() as Void {
        _sending = 0;
        _mSending = 0;
    }
}
