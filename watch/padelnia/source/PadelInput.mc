import Toybox.Lang;
import Toybox.WatchUi;
import Toybox.System;

//! Керування: тиць у половину — очко їй; верхня кнопка — очко «нам», нижня — «їм», довго нижню — скасувати;
//! свайп униз — скасувати, свайп угору — меню («Скільки?», вийти). Свайп убік нічого не робить — щоб не вийти посеред гри.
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
        if (!_m.live()) { _m.refresh(); return true; }
        var xy = evt.getCoordinates();
        var w = System.getDeviceSettings().screenWidth;
        var l = _m.leftTeam();
        _m.point(xy[0] < w / 2 ? l : 1 - l);
        return true;
    }

    function onSwipe(evt as WatchUi.SwipeEvent) as Boolean {
        var d = evt.getDirection();
        if (d == WatchUi.SWIPE_DOWN) {
            _m.undo();
        } else if (d == WatchUi.SWIPE_UP) {
            openMenu();
        }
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
        var held = System.getTimer() - at;
        var l = _m.leftTeam();
        if (k == WatchUi.KEY_ENTER) {
            if (_m.live()) { _m.point(l); } else { _m.refresh(); }
            return true;
        }
        if (k == WatchUi.KEY_ESC) {
            if (_m.live()) {
                if (held >= LONG) { _m.undo(); } else { _m.point(1 - l); }
            } else if (held >= LONG && _m.mode == :match) {
                _m.undo();
            } else {
                // нема гри — нижня кнопка, як усюди, виходить
                WatchUi.popView(WatchUi.SLIDE_RIGHT);
            }
            return true;
        }
        return false;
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
        WatchUi.popView(WatchUi.SLIDE_DOWN);
        if (id == :recap) { _m.recap(); }
        else if (id == :undo) { _m.undo(); }
        else if (id == :refresh) { _m.refresh(); }
        else if (id == :exit) { System.exit(); }
    }
}
