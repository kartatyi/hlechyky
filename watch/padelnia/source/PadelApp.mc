import Toybox.Application;
import Toybox.Lang;
import Toybox.WatchUi;

//! «Падельня» на годиннику Garmin: вести рахунок матчу з руки. Збірка й установка — watch/README.md.
class PadelApp extends Application.AppBase {
    hidden var _m as PadelModel?;

    function initialize() {
        AppBase.initialize();
    }

    function onStop(state as Dictionary?) as Void {
        var m = _m;
        if (m != null) { m.stop(); }
    }

    function getInitialView() as [WatchUi.Views] or [WatchUi.Views, WatchUi.InputDelegates] {
        var m = new PadelModel();
        _m = m;
        m.start();
        return [new PadelView(m), new PadelInput(m)];
    }
}
