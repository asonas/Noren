import WebKit

@MainActor final class FirstPaint: NSObject, WKScriptMessageHandler {
    var onPaint: ((WKWebView) -> Void)?

    func userContentController(_ userContentController: WKUserContentController, didReceive message: WKScriptMessage) {
        guard message.frameInfo.isMainFrame, let page = message.webView else { return }
        onPaint?(page)
    }

    func install(on controller: WKUserContentController) {
        let world = WKContentWorld.world(name: "NorenFirstPaint")
        controller.add(self, contentWorld: world, name: "firstPaint")
        controller.addUserScript(WKUserScript(source: Self.script, injectionTime: .atDocumentStart,
                                             forMainFrameOnly: true, in: world))
    }

    private static let script = #"""
    (() => {
      let ready = false, scheduled = false, sent = false;
      const paint = () => {
        if (!ready || scheduled || sent || document.visibilityState !== 'visible') return;
        scheduled = true;
        requestAnimationFrame(() => requestAnimationFrame(() => {
          scheduled = false;
          if (document.visibilityState !== 'visible') return;
          sent = true;
          window.webkit.messageHandlers.firstPaint.postMessage(null);
        }));
      };
      const content = () => { ready = true; paint(); };
      new PerformanceObserver(list => {
        if (list.getEntries().some(entry => entry.name === 'first-contentful-paint')) content();
      }).observe({ type: 'paint', buffered: true });
      window.addEventListener('load', content, { once: true });
      document.addEventListener('visibilitychange', paint);
    })();
    """#
}
