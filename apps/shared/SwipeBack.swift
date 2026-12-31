import WebKit

@MainActor final class SwipeBackPage: WKWebView {
    var onSwipeBack: (() -> Void)?
    private var tracker = SwipeTracker()
    private static let world = WKContentWorld.world(name: "NorenSwipeBackPage")

    override init(frame: CGRect, configuration: WKWebViewConfiguration) {
        super.init(frame: frame, configuration: configuration)
        let handler = SwipeReply()
        handler.page = self
        configuration.userContentController.add(handler, contentWorld: Self.world, name: "swipeBack")
        configuration.userContentController.addUserScript(WKUserScript(source: Self.script,
            injectionTime: .atDocumentStart, forMainFrameOnly: false, in: Self.world))
    }

    required init?(coder: NSCoder) { fatalError("init(coder:) has not been implemented") }

    override func scrollWheel(with event: NSEvent) {
        defer { super.scrollWheel(with: event) }
        if event.phase.contains(.began) {
            tracker.begin(following: !canGoBack && NSEvent.isSwipeTrackingFromScrollEventsEnabled)
        }
        if event.phase.contains(.cancelled) { tracker.cancel() }
        if event.phase.contains(.began) || event.phase.contains(.changed) {
            tracker.move(by: CGSize(width: event.scrollingDeltaX, height: event.scrollingDeltaY))
        }
        if event.phase.contains(.ended), tracker.end() { onSwipeBack?() }
    }

    fileprivate func reply(_ body: Any) {
        if let unused = body as? Bool, tracker.answer(unused: unused) { onSwipeBack?() }
    }

    private static let script = #"""
    window.addEventListener('wheel', event => {
      if (event.deltaX >= 0) return;
      const scrollable = event.composedPath().some(element => {
        if (!(element instanceof Element)) return false;
        const style = getComputedStyle(element);
        const left = style.direction === 'rtl' ? element.clientWidth - element.scrollWidth : 0;
        return (element === document.scrollingElement || ['auto', 'scroll'].includes(style.overflowX)) &&
          element.scrollLeft > left + 1;
      });
      setTimeout(() => window.webkit.messageHandlers.swipeBack.postMessage(!scrollable && !event.defaultPrevented), 0);
    }, { capture: true, passive: true });
    """#
}

@MainActor private final class SwipeReply: NSObject, WKScriptMessageHandler {
    weak var page: SwipeBackPage?
    func userContentController(_ userContentController: WKUserContentController, didReceive message: WKScriptMessage) {
        page?.reply(message.body)
    }
}

struct SwipeTracker {
    private var movement = CGSize.zero
    private var tracking = false
    private var ended = false
    private var unused: Bool?

    mutating func begin(following: Bool) {
        movement = .zero
        tracking = following
        ended = false
        unused = nil
    }
    mutating func move(by delta: CGSize) {
        guard tracking, !ended else { return }
        movement.width += delta.width
        movement.height += delta.height
    }
    mutating func cancel() { tracking = false }
    mutating func end() -> Bool { ended = true; return finish() }
    mutating func answer(unused answer: Bool) -> Bool {
        unused = (unused ?? true) && answer
        return finish()
    }
    private mutating func finish() -> Bool {
        guard tracking, ended, unused == true, movement.width >= 60,
              movement.width > abs(movement.height) * 2 else { return false }
        tracking = false
        return true
    }
}
