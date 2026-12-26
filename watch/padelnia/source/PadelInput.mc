import Toybox.Lang;
import Toybox.WatchUi;
import Toybox.System;

//! Керування: тиць угорі чи верхня кнопка — очко нам, унизу чи нижня — їм; довго нижню або свайп униз — скасувати;
//! свайп угору — меню, убік — пари турніру. Свайп убік не виходить із застосунку — щоб не вилетіти посеред гри.
class PadelInput extends WatchUi.InputDelegate {
    hidden var _m as PadelModel;
    hidden var _down as Dictionary<Number, Number> = {};

    //! Довгий натиск нижньої кнопки, мс.
    const LONG = 800;

    function initialize(m as PadelModel) {
        InputDelegate.initialize();
        _m = m;
    }

    function onTap(evt as WatchUi.ClickEvent) as Boolean {
        var y = evt.getCoordinates()[1];
        var h = System.getDeviceSettings().screenHeight;
        if (_m.ask != null) {
            // середина — текст питання: тиць туди нічого не вирішує
            if (y < h * 0.36) { _m.answer(true); } else if (y > h * 0.64) { _m.answer(false); }
        } else if (_m.page > 0) {
            _m.turn(0);
        } else if (_m.live()) {
            _m.point(y < h / 2 ? _m.topTeam() : 1 - _m.topTeam());
        } else {
            _m.refresh();
        }
        return true;
    }

    function onSwipe(evt as WatchUi.SwipeEvent) as Boolean {
        if (_m.ask != null) { return true; }
        var d = evt.getDirection();
        if (d == WatchUi.SWIPE_LEFT) { _m.turn(_m.page + 1); }
        else if (d == WatchUi.SWIPE_RIGHT) { _m.turn(_m.page - 1); }
        else if (_m.page > 0) { _m.turn(0); }
        else if (d == WatchUi.SWIPE_DOWN) { _m.undo(); }
        else if (d == WatchUi.SWIPE_UP) { openMenu(); }
        return true;
    }

    function onKeyPressed(evt as WatchUi.KeyEvent) as Boolean {
        var k = evt.getKey();
        if (k == WatchUi.KEY_ENTER || k == WatchUi.KEY_ESC) {
            _down[k] = System.getTimer();
            return true;
        }
        return false;
    }

    function onKeyReleased(evt as WatchUi.KeyEvent) as Boolean {
        var k = evt.getKey();
        var at = _down[k];
        if (at == null) { return false; }
        _down.remove(k);
        var long = System.getTimer() - at >= LONG;
        var top = k == WatchUi.KEY_ENTER;
        if (_m.ask != null) { _m.answer(top); return true; }
        if (_m.page > 0) { _m.turn(0); return true; }
        if (_m.live()) {
            if (top) { _m.point(_m.topTeam()); }
            else if (long) { _m.undo(); }
            else { _m.point(1 - _m.topTeam()); }
        } else if (top) {
            _m.refresh();
        } else if (long && _m.mode == :match) {
            _m.undo();
        } else {
            // нема гри — нижня кнопка, як усюди, виходить
            _m.leave();
        }
        return true;
    }

    //! Самі кнопки відпрацьовуємо в onKeyPressed/onKeyReleased, тут — лише не дати системі вийти.
    function onKey(evt as WatchUi.KeyEvent) as Boolean {
        var k = evt.getKey();
        return k == WatchUi.KEY_ENTER || k == WatchUi.KEY_ESC;
    }

    hidden function openMenu() as Void {
        var menu = new WatchUi.Menu2({ :title => "Падельня" });
        if (_m.mode == :match) {
            menu.addItem(new WatchUi.MenuItem("Скільки?", "Глек скаже рахунок", :recap, null));
            menu.addItem(new WatchUi.MenuItem("Скасувати", "останнє очко", :undo, null));
        }
        if (_m.tour != null) { menu.addItem(new WatchUi.MenuItem("Пари", "зараз і далі", :pairs, null)); }
        if (_m.workout.on()) {
            menu.addItem(new WatchUi.MenuItem("Закінчити тренування", _m.workout.time() + ", матчів: " + _m.workout.matches(), :finish, null));
        } else if (_m.mode != :pair) {
            menu.addItem(new WatchUi.MenuItem("Писати тренування", "«Падел» у Garmin Connect", :record, null));
        }
        menu.addItem(new WatchUi.MenuItem("Оновити", null, :refresh, null));
        menu.addItem(new WatchUi.MenuItem("Вийти", null, :exit, null));
        WatchUi.pushView(menu, new PadelMenu(_m), WatchUi.SLIDE_UP);
    }
}

class PadelMenu extends WatchUi.Menu2InputDelegate {
    hidden var _m as PadelModel;

    function initialize(m as PadelModel) {
        Menu2InputDelegate.initialize();
        _m = m;
    }

    function onSelect(item as WatchUi.MenuItem) as Void {
        var id = item.getId();
        if (id == :finish) {
            var menu = new WatchUi.Menu2({ :title => "Тренування" });
            menu.addItem(new WatchUi.MenuItem("Зберегти", "у Garmin Connect", :save, null));
            menu.addItem(new WatchUi.MenuItem("Грати далі", null, :back, null));
            menu.addItem(new WatchUi.MenuItem("Викинути", "спитаю ще раз", :drop, null));
            WatchUi.switchToView(menu, self, WatchUi.SLIDE_LEFT);
            return;
        }
        WatchUi.popView(WatchUi.SLIDE_DOWN);
        if (id == :recap) { _m.recap(); }
        else if (id == :undo) { _m.undo(); }
        else if (id == :pairs) { _m.turn(1); }
        else if (id == :record) { _m.record(); }
        else if (id == :save) { _m.saved(); }
        else if (id == :drop) { _m.put(:drop); }
        else if (id == :refresh) { _m.refresh(); }
        else if (id == :exit) { _m.leave(); }
    }
}
