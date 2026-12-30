using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Noren.Core.Tests;

[TestClass]
public sealed class ReadingRulesTests
{
    [TestMethod]
    public void SharedScenarios()
    {
        using var document = Fixtures.Reading();
        foreach (var scenario in document.RootElement.GetProperty("scenarios").EnumerateArray())
        {
            using var pump = new Pump();
            var initial = scenario.GetProperty("initial");
            var stub = new Stub
            {
                ServerIds = initial.GetProperty("ids").EnumerateArray().Select(v => v.GetInt32()).ToArray(),
                Snapshot = Fixtures.Snapshot(initial.GetProperty("unread").GetInt32(),
                    initial.TryGetProperty("autoMarkRead", out var auto) ? auto.GetBoolean() : null)
            };
            var model = new ReaderModel(stub, stub.Snapshot);
            pump.Complete(model.Select(ItemScope.Unread));
            Task? reload = null;
            var index = 0;
            foreach (var step in scenario.GetProperty("steps").EnumerateArray())
            {
                var op = step.GetProperty("op").GetString();
                var label = $"{scenario.GetProperty("name").GetString()} step {index++} {op}";
                switch (op)
                {
                    case "select": pump.Complete(model.SelectArticle(step.GetProperty("id").GetInt32())); break;
                    case "next": pump.Complete(model.SelectNext()); break;
                    case "previous": pump.Complete(model.SelectPrevious()); break;
                    case "toggle": model.ToggleRead(); break;
                    case "displayed": model.MarkDisplayed(step.GetProperty("id").GetInt32()); break;
                    case "finishWrite": stub.Finish(Fixtures.Error(step.GetProperty("result").GetString())); break;
                    case "reload":
                        if (step.TryGetProperty("pending", out var pending) && pending.GetBoolean()) reload = model.Reload();
                        else pump.Complete(model.Reload());
                        break;
                    default: Assert.Fail("Unknown operation"); break;
                }
                pump.Drain();
                if (op == "finishWrite" && reload is not null) { pump.Complete(reload); reload = null; }
                var expected = step.GetProperty("expect");
                Assert.AreEqual(expected.GetProperty("selected").ValueKind == System.Text.Json.JsonValueKind.Null ? (int?)null :
                    expected.GetProperty("selected").GetInt32(), model.SelectedId, label);
                CollectionAssert.AreEqual(expected.GetProperty("read").EnumerateArray().Select(v => v.GetInt32()).Order().ToArray(),
                    model.Items.Where(a => a.IsRead).Select(a => a.Id).Order().ToArray(), label);
                Assert.AreEqual(expected.GetProperty("unread").GetInt32(), model.UnreadCount, label);
                CollectionAssert.AreEqual(expected.GetProperty("writes").EnumerateArray()
                    .Select(v => new Stub.Call(v.GetProperty("id").GetInt32(), v.GetProperty("read").GetBoolean())).ToArray(), stub.Writes.ToArray(), label);
                Fixtures.ErrorEqual(Fixtures.Error(expected.GetProperty("writeError").GetString()), model.WriteError, label);
            }
            Assert.IsNull(reload);
            Assert.AreEqual(0, stub.Pending.Count);
        }
    }
}
