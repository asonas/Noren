using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;

namespace Noren.Local;

internal static partial class Checks
{
    private static async Task ConnectionToken(MainWindow window)
    {
        using var first = new LocalServer { RejectBootstrap = true };
        using var second = new LocalServer();
        await Until(() => window.LookConnection is { IsLoaded: true });
        var view = window.LookConnection!;
        void Invoke() => ((IInvokeProvider)new ButtonAutomationPeer(view.ConnectButton)
            .GetPattern(PatternInterface.Invoke)).Invoke();
        async Task Edit(string url)
        {
            Assert(view.UrlField.Focus(FocusState.Programmatic), "connection-token-url-focus");
            view.UrlField.Text = url;
            Assert(view.TokenField.Focus(FocusState.Programmatic), "connection-token-input-focus");
            await Until(() => view.TokenField.FocusState != FocusState.Unfocused);
            await Until(() => window.Connection.UrlText == url);
        }
        await Edit(first.Origin.GetLeftPart(UriPartial.Authority));
        view.TokenField.Password = "disposable-local-a";
        Invoke();
        await Until(() => !window.Connection.IsConnecting && window.Connection.Message == "konpeito につながりません");
        Assert(window.Connection.Model is null, "connection-token-first-failed");
        await Edit(first.Origin.AbsoluteUri);
        Assert(view.TokenField.Password == "disposable-local-a", "connection-token-same-destination-retained");
        await Edit(second.Origin.AbsoluteUri);
        await Until(() => view.TokenField.Password.Length == 0);
        Assert(view.TokenField.Password.Length == 0, "connection-token-changed-destination-cleared");
        Invoke();
        await Until(() => window.Connection.Message == "アクセストークンを入力してください");
        Assert(second.Requests.IsEmpty, "connection-token-no-new-destination-request");
        view.TokenField.Password = "disposable-local-b";
        Invoke();
        await Until(() => window.Reader is not null && !window.Connection.IsConnecting);
        Assert(window.Reader is not null, "connection-token-reentered-connected");
    }
}
