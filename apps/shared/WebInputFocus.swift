import WebKit

@MainActor final class WebInputFocus: NSObject, WKScriptMessageHandler {
    private var focusedFrames: Set<String> = []
    var isEditing: Bool { !focusedFrames.isEmpty }
    func reset() { focusedFrames.removeAll() }

    func userContentController(_ userContentController: WKUserContentController, didReceive message: WKScriptMessage) {
        guard let body = message.body as? [String: Any], let id = body["id"] as? String,
              let editing = body["editing"] as? Bool else { return }
        if editing { focusedFrames.insert(id) } else { focusedFrames.remove(id) }
    }

    func install(on controller: WKUserContentController) {
        let world = WKContentWorld.world(name: "SansakuInputFocus")
        controller.add(self, contentWorld: world, name: "inputFocus")
        controller.addUserScript(WKUserScript(source: Self.script, injectionTime: .atDocumentStart,
                                             forMainFrameOnly: false, in: world))
    }

    private static let script = #"""
    (() => {
      const id = String(Date.now()) + ':' + Math.random();
      const excluded = new Set(['button', 'checkbox', 'radio', 'submit', 'reset', 'range', 'color', 'file', 'image']);
      const editable = element => element instanceof Element && (
        element.isContentEditable || element.matches('textarea, select') ||
        (element.matches('input') && !excluded.has(element.type.toLowerCase())));
      const send = editing => window.webkit.messageHandlers.inputFocus.postMessage({ id, editing });
      const active = () => {
        let element = document.activeElement;
        while (element?.shadowRoot?.activeElement) element = element.shadowRoot.activeElement;
        return editable(element);
      };
      document.addEventListener('focusin', event => send(event.composedPath().some(editable) || active()), true);
      document.addEventListener('focusout', () => queueMicrotask(() => send(active())), true);
      window.addEventListener('blur', () => send(false));
      window.addEventListener('focus', () => send(active()));
      window.addEventListener('pagehide', () => send(false));
      window.addEventListener('pageshow', () => send(active()));
    })();
    """#
}
