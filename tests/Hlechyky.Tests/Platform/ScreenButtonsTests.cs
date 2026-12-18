using System.Text.Json;
using Hlechyky.Games;
using Hlechyky.Tests.Support;
using Microsoft.Extensions.Logging.Abstractions;

namespace Hlechyky.Tests.Platform;

/// <summary>🖥 Екран, свої кнопки (Screen.cs): список кнопок, натиск — у чергу програмі, «виконано» від програми.</summary>
public class ScreenButtonsTests
{
    static (Screen Screen, MemoryGameStore Store, FakeClock Clock) Make(MemoryGameStore? store = null, FakeClock? clock = null)
    {
        store ??= new MemoryGameStore();
        clock ??= new FakeClock();
        return (new Screen(store, clock, NullLogger<Screen>.Instance), store, clock);
    }

    static object? Prop(object o, string name) => o.GetType().GetProperty(name)!.GetValue(o);
    static string[] Ids(Screen s) => [.. s.State.Buttons!.Select(b => b.Id)];
    static object Last(Screen s, string id)
    {
        var btns = (Array)Prop(s.AdminView(false), "buttons")!;
        foreach (var b in btns) if ((string)Prop(b!, "id")! == id) return Prop(b!, "last")!;
        throw new InvalidOperationException("нема кнопки " + id);
    }
    static JsonElement Device(Screen s) => JsonSerializer.SerializeToElement(Screen.DeviceView(s.State), new JsonSerializerOptions(JsonSerializerDefaults.Web));

    [Fact]
    public void Starts_with_one_button_and_an_empty_queue()
    {
        var (s, _, _) = Make();
        Assert.Equal(["b1"], Ids(s));
        Assert.Equal(Screen.FirstButton.Name, s.State.Buttons![0].Name);
        var d = Device(s);
        Assert.Equal("b1", d.GetProperty("buttons")[0].GetProperty("id").GetString());
        Assert.Equal(0, d.GetProperty("presses").GetArrayLength());
        Assert.Null(Last(s, "b1"));
    }

    [Fact]
    public void Old_save_without_buttons_reads_as_one_default_button()
    {
        var store = new MemoryGameStore();
        store.SaveState(Screen.StoreKey, """{"State":{"Rev":5,"Brightness":40,"R":1023,"G":0,"B":0,"Calibration":false},"Key":"старий-ключ-екрана-досить-довгий-123"}""");
        var (s, _, _) = Make(store);
        Assert.Equal(5, s.State.Rev);
        Assert.Equal(["b1"], Ids(s));
        Assert.Null(s.Press("b1", "site", "адмін"));
        Assert.Equal(6, s.State.Rev);
    }

    [Fact]
    public void Buttons_are_renamed_added_reordered_and_removed_ids_never_come_back()
    {
        var (s, _, _) = Make();
        Assert.Null(s.SetButtons([("b1", " 📸 Знімок "), (null, "🌙 Нічний")], "адмін"));
        Assert.Equal(["b1", "b2"], Ids(s));
        Assert.Equal("📸 Знімок", s.State.Buttons![0].Name);
        var rev = s.State.Rev;
        Assert.Null(s.SetButtons([("b2", "🌙 Нічний")], "адмін"));          // b1 прибрали
        Assert.Equal(rev + 1, s.State.Rev);
        Assert.Null(s.SetButtons([(null, "Нова"), ("b2", "🌙 Нічний")], "адмін"));
        Assert.Equal(["b3", "b2"], Ids(s));                                   // не b1 знову: програма могла б зробити стару дію
        rev = s.State.Rev;
        Assert.Null(s.SetButtons([("b2", "🌙 Нічний"), ("b3", "Нова")], "адмін"));   // лише порядок
        Assert.Equal(["b2", "b3"], Ids(s));
        Assert.Equal(rev + 1, s.State.Rev);
        Assert.Null(s.SetButtons([("b2", "🌙 Нічний"), ("b3", "Нова")], "адмін"));   // те саме — нічого не міняємо
        Assert.Equal(rev + 1, s.State.Rev);
    }

    [Fact]
    public void Bad_button_lists_are_refused_whole()
    {
        var (s, _, _) = Make();
        Assert.Equal("У кнопки має бути назва", s.SetButtons([("b1", "  ")], "a"));
        Assert.Contains("до 40", s.SetButtons([("b1", new string('я', 41))], "a"));
        Assert.Contains("Нема такої кнопки", s.SetButtons([("b9", "x")], "a"));
        Assert.Contains("двічі", s.SetButtons([("b1", "x"), ("b1", "y")], "a"));
        Assert.Contains("не більше", s.SetButtons([.. Enumerable.Range(0, Screen.MaxButtons + 1).Select(i => ((string?)null, (string?)("к" + i)))], "a"));
        Assert.Equal(["b1"], Ids(s));
        Assert.Equal(0, s.State.Rev);
        Assert.Null(s.SetButtons([], "a"));   // усі прибрати можна
        Assert.Empty(s.State.Buttons!);
    }

    [Fact]
    public void Press_goes_to_the_program_queue_with_a_growing_number()
    {
        var (s, _, clock) = Make();
        s.SetButtons([("b1", "📸 Знімок"), (null, "🌙 Нічний")], "a");
        var rev = s.State.Rev;
        Assert.Null(s.Press("b1", "tag", "адмін"));
        clock.Advance(1);
        Assert.Null(s.Press("b2", "weird", "адмін"));   // невідоме «чим» — це сайт
        Assert.Equal(rev + 2, s.State.Rev);
        var p = Device(s).GetProperty("presses");
        Assert.Equal(2, p.GetArrayLength());
        Assert.Equal(1, p[0].GetProperty("seq").GetInt64());
        Assert.Equal("b1", p[0].GetProperty("id").GetString());
        Assert.Equal("📸 Знімок", p[0].GetProperty("name").GetString());
        Assert.Equal("tag", p[0].GetProperty("from").GetString());
        Assert.Equal(2, p[1].GetProperty("seq").GetInt64());
        Assert.Equal("site", p[1].GetProperty("from").GetString());
        Assert.Null(Prop(Last(s, "b1"), "ok"));   // ще чекає програму
        Assert.Contains("Нема такої кнопки", s.Press("b7", "site", "a"));
    }

    [Fact]
    public void Program_says_done_and_the_press_leaves_the_queue()
    {
        var (s, _, clock) = Make();
        s.SetButtons([("b1", "📸 Знімок"), (null, "🌙 Нічний")], "a");
        s.Press("b1", "site", "a");
        s.Press("b2", "key", "a");
        var rev = s.State.Rev;
        clock.Advance(2);
        Assert.Null(s.Report(new ScreenReport(Done: new ScreenDoneReport(2, false, "  нема такого режиму  "))));
        Assert.Equal(rev + 1, s.State.Rev);
        var last = Last(s, "b2");
        Assert.Equal(false, Prop(last, "ok"));
        Assert.Equal("нема такого режиму", Prop(last, "text"));
        Assert.Equal(clock.UtcNow, Prop(last, "doneAt"));
        // без seq — найстаріший у черзі; ok типово true
        Assert.Null(s.Report(new ScreenReport(Done: new ScreenDoneReport())));
        Assert.Equal(true, Prop(Last(s, "b1"), "ok"));
        Assert.Equal(0, Device(s).GetProperty("presses").GetArrayLength());
        Assert.Equal("Нема натисків, які чекають", s.Report(new ScreenReport(Done: new ScreenDoneReport())));
        Assert.Contains("Нема такого натиску", s.Report(new ScreenReport(Done: new ScreenDoneReport(99))));
        Assert.NotNull(s.Report(new ScreenReport(Done: new ScreenDoneReport(0))));
    }

    [Fact]
    public void Long_done_text_is_cut()
    {
        var (s, _, _) = Make();
        s.Press("b1", "site", "a");
        Assert.Null(s.Report(new ScreenReport(Done: new ScreenDoneReport(1, true, new string('ж', 500)))));
        Assert.Equal(Screen.MaxDoneText + 1, ((string)Prop(Last(s, "b1"), "text")!).Length);
    }

    [Fact]
    public void Stale_presses_drop_out_and_the_page_learns_nobody_took_them()
    {
        var (s, _, clock) = Make();
        s.SetButtons([("b1", "📸"), (null, "🌙")], "a");
        s.Press("b1", "site", "a");
        clock.Advance(Screen.PressStale + TimeSpan.FromSeconds(1));
        s.Press("b2", "site", "a");
        var p = Device(s).GetProperty("presses");
        Assert.Equal(1, p.GetArrayLength());
        Assert.Equal("b2", p[0].GetProperty("id").GetString());
        Assert.Equal(false, Prop(Last(s, "b1"), "ok"));
        // запізніла відповідь на той натиск — сторінка все одно покаже, що сказала програма
        Assert.Null(s.Report(new ScreenReport(Done: new ScreenDoneReport(1, true, "таки зробив"))));
        Assert.Equal(true, Prop(Last(s, "b1"), "ok"));
        Assert.Equal(1, Device(s).GetProperty("presses").GetArrayLength());
    }

    [Fact]
    public void Queue_is_capped()
    {
        var (s, _, _) = Make();
        for (var i = 0; i < Screen.MaxPresses + 5; i++) s.Press("b1", "site", "a");
        var p = Device(s).GetProperty("presses");
        Assert.Equal(Screen.MaxPresses, p.GetArrayLength());
        Assert.Equal(6, p[0].GetProperty("seq").GetInt64());   // найстаріші випали
    }

    [Fact]
    public void Removing_a_button_drops_its_presses()
    {
        var (s, _, _) = Make();
        s.SetButtons([("b1", "📸"), (null, "🌙")], "a");
        s.Press("b1", "site", "a");
        s.Press("b2", "site", "a");
        s.SetButtons([("b2", "🌙")], "a");
        var p = Device(s).GetProperty("presses");
        Assert.Equal(1, p.GetArrayLength());
        Assert.Equal("b2", p[0].GetProperty("id").GetString());
    }

    [Fact]
    public async Task Done_and_measure_in_one_report_both_apply_and_wake_the_waiter()
    {
        var (s, _, _) = Make();
        s.Press("b1", "site", "a");
        s.AskMeasure("a");
        var rev = s.State.Rev;
        var wait = s.WaitAsync(rev, TimeSpan.FromSeconds(5), CancellationToken.None);
        Assert.False(wait.IsCompleted);
        Assert.Null(s.Report(new ScreenReport(Measure: new ScreenMeasureReport(X: 0.31, Y: 0.33, K: 6500), Done: new ScreenDoneReport(1))));
        Assert.Same(wait, await Task.WhenAny(wait, Task.Delay(3000)));   // продовження — асинхронно, тож чекаємо
        Assert.Null(s.State.Measure);
        Assert.Empty(s.State.Presses!);
        Assert.Equal(rev + 2, s.State.Rev);
    }

    [Fact]
    public void Bad_measure_id_leaves_done_untouched()
    {
        var (s, _, _) = Make();
        s.Press("b1", "site", "a");
        Assert.NotNull(s.Report(new ScreenReport(Measure: new ScreenMeasureReport(Id: 50, X: 0.3, Y: 0.3, K: 6500), Done: new ScreenDoneReport(1))));
        Assert.Single(s.State.Presses!);
        Assert.Null(Prop(Last(s, "b1"), "ok"));
    }

    [Fact]
    public void Buttons_queue_and_results_survive_a_restart()
    {
        var store = new MemoryGameStore();
        var clock = new FakeClock();
        var (s, _, _) = Make(store, clock);
        s.SetButtons([("b1", "📸 Знімок"), (null, "🌙 Нічний")], "a");
        s.SetButtons([("b2", "🌙 Нічний")], "a");
        s.Press("b2", "tag", "a");
        s.Report(new ScreenReport(Done: new ScreenDoneReport(1, true, "готово")));
        s.Press("b2", "key", "a");
        var again = Make(store, clock).Screen;
        Assert.Equal(["b2"], Ids(again));
        Assert.Single(again.State.Presses!);
        Assert.Equal(2, again.State.Presses![0].Seq);
        Assert.Null(Prop(Last(again, "b2"), "ok"));   // останній натиск — другий, ще чекає
        again.Press("b2", "site", "a");
        Assert.Equal(3, again.State.Presses![^1].Seq);
        Assert.Null(again.SetButtons([(null, "нова")], "a"));
        Assert.Equal(["b3"], Ids(again));   // b1 після перезапуску теж не вертається
    }
}
