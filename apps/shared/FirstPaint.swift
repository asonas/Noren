import WebKit

@MainActor final class FirstPaint: NSObject, WKScriptMessageHandler {
    var onContent: ((WKWebView) -> Void)?
    var onPaint: ((WKWebView) -> Void)?

    func userContentController(_ userContentController: WKUserContentController, didReceive message: WKScriptMessage) {
        guard message.frameInfo.isMainFrame, let page = message.webView else { return }
        switch message.body as? String {
        case "content": onContent?(page)
        case "paint": onPaint?(page)
        default: break
        }
    }

    func install(on controller: WKUserContentController) {
        let world = WKContentWorld.world(name: "NorenFirstPaint")
        controller.add(self, contentWorld: world, name: "firstPaint")
        controller.addUserScript(WKUserScript(source: Self.script, injectionTime: .atDocumentStart,
                                             forMainFrameOnly: true, in: world))
    }

    private static let script = #"""
    (() => {
      let ready = false, scheduled = false, sent = false, contentSent = false;
      const paint = () => {
        if (!ready || scheduled || sent || document.visibilityState !== 'visible') return;
        scheduled = true;
        requestAnimationFrame(() => requestAnimationFrame(() => {
          scheduled = false;
          if (document.visibilityState !== 'visible') return;
          sent = true;
          window.webkit.messageHandlers.firstPaint.postMessage('paint');
        }));
      };
      const content = () => { ready = true; paint(); };
      new PerformanceObserver(list => {
        if (list.getEntries().some(entry => entry.name === 'first-contentful-paint')) {
          if (!contentSent && document.visibilityState === 'visible') {
            contentSent = true;
            window.webkit.messageHandlers.firstPaint.postMessage('content');
          }
          content();
        }
      }).observe({ type: 'paint', buffered: true });
      window.addEventListener('load', content, { once: true });
      document.addEventListener('visibilitychange', paint);
    })();
    """#
}
