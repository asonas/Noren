using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Noren.Core.Tests;

[TestClass]
public sealed class DisplayedSequenceTests
{
    private static ArticleTarget Target(int id) => new(id, new Uri($"https://example.invalid/{id}"));
    private sealed class Run : IDisposable
    {
        internal readonly Pump Pump = new();
        internal readonly ManualClock Clock;
        internal readonly FakeStage Stage = new() { ResetPaintOnPlace = true };
        internal readonly ArticlePages Pages;
        internal readonly ReaderModel Model;
        private readonly Stub client = new();
        private readonly HashSet<int> expected = [];
        private readonly List<string> trace = [];
        private readonly Dictionary<FakePage, Action?> late = [];
        private readonly int seed;
        private int? selected;
        private bool displayed, manual;
        private bool wrongNotice;
        private int notices;
        internal int Displays, Skips, Toggles, Whites, AheadDisplays;
        private readonly HashSet<IArticlePage> white = [];
        internal Run(int seed)
        {
            this.seed = seed; Clock = new(Pump); Pages = new(Stage, Clock.Delay);
            Model = new(client, Fixtures.Snapshot(20));
            var loading = Model.Select(ItemScope.Unread);
            client.Pages[0].SetResult(new ItemPage { Items = Enumerable.Range(1, 20)
                .Select(id => Fixtures.Article(id, url: Target(id).Url.AbsoluteUri)).ToArray() });
            Pump.Complete(loading);
            Model.Changed += (_, _) => _ = Pages.Show(Model.SelectedId is { } id ? Target(id) : null,
                Model.NextArticles(2).Select(a => Target(a.Id)).ToArray());
            Pages.Displayed += id => { notices++; wrongNotice |= id != selected; Model.MarkDisplayed(id); };
        }
        internal void Step(string name, Action action, int? selection = null)
        {
            trace.Add(name);
            if (selection is { } id && selected != id)
            {
                if (selected is { } old && !displayed && !manual && !expected.Contains(old)) Skips++;
                selected = id; displayed = manual = false; notices = 0;
            }
            action(); Check(); Drain(); Check();
            foreach (var page in Stage.Pages) if (!late.ContainsKey(page)) late.Add(page, page.CapturedChanged);
        }
        internal void Select(int id) => Step($"select {id}", () => _ = Model.SelectArticle(id), id);
        internal void Move(bool next)
        {
            if (!next && selected is null) { Step("previous", () => _ = Model.SelectPrevious()); return; }
            int id = Math.Clamp((selected ?? (next ? 0 : 1)) + (next ? 1 : -1), 1, 20);
            Step(next ? "next" : "previous", () => { if (next) _ = Model.SelectNext(); else _ = Model.SelectPrevious(); }, id);
        }
        internal void Toggle() => Step("m", () =>
        {
            if (selected is not { } id) return;
            manual = true; Toggles++;
            if (!expected.Add(id)) expected.Remove(id);
            Model.ToggleRead();
        });
        internal void Paint() => Step("paint current", () => ((FakePage?)Pages.Current)?.Change());
        internal void Reload() => Step("r", () =>
        {
            var items = Model.Items.ToArray(); client.Snapshot = Fixtures.Snapshot(20 - expected.Count);
            var loading = Model.Reload(); client.Pages[^1].SetResult(new ItemPage { Items = items }); Pump.Complete(loading);
        });
        internal void Advance(int ms) => Step($"time {ms}", () => Clock.Advance(ms));
        internal void FinishRaise() => Step("finish raise", () =>
        { var pending = Stage.PendingRaise; Stage.PendingRaise = null; pending?.TrySetResult(); });
        private void Drain()
        {
            Pump.Drain();
            while (client.Pending.Count > 0) { client.Finish(); Pump.Drain(); }
        }
        private void Check()
        {
            var page = Pages.Shown;
            if (page is { IsPainted: false } && white.Add(page)) Whites++;
            if (!displayed && selected == Pages.ShownId && page is not null &&
                ReferenceEquals(page, Pages.Current) && page.IsPainted && page.IsShowingArticle)
            {
                displayed = true; Displays++;
                if (Stage.Ahead[Stage.Pages.IndexOf((FakePage)page)]) AheadDisplays++;
                if (!manual && selected is { } id) expected.Add(id);
            }
            string message = $"seed {seed}\n" + string.Join("\n", trace);
            Assert.AreEqual(selected, Model.SelectedId, message);
            Assert.IsFalse(wrongNotice, message);
            CollectionAssert.AreEqual(expected.Order().ToArray(), Model.Items.Where(a => a.IsRead).Select(a => a.Id).Order().ToArray(), message);
            Assert.AreEqual(displayed ? 1 : 0, notices, message);
        }
        internal void RandomStep(Random random)
        {
            switch (random.Next(32))
            {
                case 0: Select(random.Next(1, 21)); break;
                case 1: Move(true); break;
                case 2: Move(false); break;
                case 3: Toggle(); break;
                case 8: case 9: case 10: case 11: case 12: case 13: case 4: Advance(new[] { 50, 200, 500, 1000 }[random.Next(4)]); break;
                case 5: Step("hold raise", () => Stage.PendingRaise ??= new()); break;
                case 6: FinishRaise(); break;
                case 7:
                    var closed = Stage.Pages.Where(p => p.Closes > 0).ToArray();
                    if (closed.Length > 0)
                    {
                        var stale = closed[random.Next(closed.Length)];
                        Step($"late {Stage.Pages.IndexOf(stale)}", () => { stale.Change(); late.GetValueOrDefault(stale)?.Invoke(); });
                    }
                    break;
                default:
                    var live = Stage.Pages.Where(p => p.Closes == 0).ToArray();
                    if (live.Length == 0) break;
                    var page = Pages.Current is FakePage current && random.Next(4) != 0 ? current : live[random.Next(live.Length)];
                    int index = Stage.Pages.IndexOf(page), op = random.Next(5);
                    Step($"page {index} event {op}", () =>
                    {
                        switch (op)
                        {
                            case 0: page.Change(committed: false, painted: false, readable: false, loading: true); break;
                            case 1: page.Change(painted: false, readable: true, loading: true); break;
                            case 2: page.Change(committed: page.HasCommitted, readable: page.IsShowingArticle); break;
                            case 3: page.Change(committed: page.HasCommitted, painted: page.IsPainted, readable: !page.IsShowingArticle); break;
                            case 4: page.Change(); break;
                        }
                    });
                    break;
            }
        }
        public void Dispose() { Pages.Close(); Pump.Dispose(); }
    }
    [TestMethod]
    public void ManualChoiceBeforeDisplaySurvivesPaint()
    {
        using var run = new Run(13);
        run.Select(1); run.Toggle(); run.Toggle(); run.Advance(200); run.Paint();
        Assert.IsFalse(run.Model.SelectedArticle!.IsRead);
    }
    [TestMethod]
    public void ManualUnreadSurvivesNotificationsAndReloadButFreshSelectionReadsAgain()
    {
        using var run = new Run(14);
        run.Select(1); run.Advance(200); run.Paint(); run.Toggle();
        run.Step("same show", () => _ = run.Pages.Show(new ArticleTarget(1, new Uri("https://example.invalid/1")), []));
        run.Step("reload document", () => ((FakePage)run.Pages.Current!).Change(committed: false, painted: false, readable: false));
        run.Paint(); run.Reload(); run.Advance(2000); Assert.IsFalse(run.Model.SelectedArticle!.IsRead);
        run.Select(2); run.Advance(100); run.Select(1); Assert.IsTrue(run.Model.SelectedArticle!.IsRead);
    }
    [TestMethod]
    public void SeededDisplaySequencesMatchSelectionHistory()
    {
        int displays = 0, skips = 0, toggles = 0, whites = 0, ahead = 0;
        foreach (int seed in new[] { 813, 947, 20270102, 3511, 417, 1901, 773, 851 })
        {
            using var run = new Run(seed); var random = new Random(seed);
            for (int i = 0; i < 2400; i++) run.RandomStep(random);
            displays += run.Displays; skips += run.Skips; toggles += run.Toggles;
            whites += run.Whites; ahead += run.AheadDisplays;
        }
        Assert.IsTrue(displays >= 220 && skips >= 250 && toggles >= 300 && whites >= 190 && ahead >= 35);
    }
}