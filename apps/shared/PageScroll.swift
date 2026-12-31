import WebKit

extension WKWebView {
    func scrollPage(down: Bool) async {
        let script = #"""
        (() => {
          const root = document.documentElement, body = document.body;
          const overflow = getComputedStyle(root).overflowY;
          const effective = overflow === 'visible' && body ? getComputedStyle(body).overflowY : overflow;
          const documentScroll = document.scrollingElement;
          if (documentScroll && documentScroll.scrollHeight > documentScroll.clientHeight &&
              !['hidden', 'clip'].includes(effective)) return false;
          for (let element = document.elementFromPoint(innerWidth / 2, innerHeight / 2);
               element; element = element.parentElement) {
            if (['auto', 'scroll'].includes(getComputedStyle(element).overflowY) &&
                element.scrollHeight > element.clientHeight) {
              element.scrollBy({ top: DIRECTION * Math.max(element.clientHeight * 0.8, element.clientHeight - 40), behavior: 'smooth' });
              return true;
            }
          }
          return false;
        })();
        """#
        let handled = try? await evaluateJavaScript(script.replacingOccurrences(of: "DIRECTION", with: down ? "1" : "-1"),
                                                   contentWorld: .world(name: "NorenPageScroll"))
        if handled as? Bool != true {
            if down { scrollPageDown(nil) } else { scrollPageUp(nil) }
        }
    }
}
