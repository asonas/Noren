import AppKit
import SwiftUI

struct ReaderKeys: NSViewRepresentable {
    let browser: Browser
    let perform: (ReaderShortcut) -> Void

    func makeNSView(context: Context) -> KeyView {
        let view = KeyView()
        view.browser = browser
        view.perform = perform
        view.install()
        return view
    }
    func updateNSView(_ view: KeyView, context: Context) {
        view.browser = browser
        view.perform = perform
    }
    static func dismantleNSView(_ view: KeyView, coordinator: ()) { view.uninstall() }

    final class KeyView: NSView {
        var browser: Browser?
        var perform: ((ReaderShortcut) -> Void)?
        private var monitor: Any?
        func install() {
            monitor = NSEvent.addLocalMonitorForEvents(matching: .keyDown) { [weak self] event in
                let handled = MainActor.assumeIsolated {
                    self?.handle(event) ?? false
                }
                return handled ? nil : event
            }
        }
        func handle(_ event: NSEvent) -> Bool {
            let responder = self.window?.firstResponder
            let modifiers = event.modifierFlags.intersection(.deviceIndependentFlagsMask).subtracting(.capsLock)
            let marked = ((responder as? NSTextInputClient)?.hasMarkedText() ?? false)
                || (NSTextInputContext.current?.client.hasMarkedText() ?? false)
            guard let action = readerShortcut(
                characters: event.characters ?? "", hasModifiers: !modifiers.isEmpty,
                readerIsKey: self.window?.isKeyWindow == true,
                hasSheet: self.window?.attachedSheet != nil,
                nativeInput: responder is NSText || responder is NSTextView,
                markedText: marked, webInput: self.browser?.isEditing ?? false
            ) else { return false }
            // Holding the key must not open duplicate tabs for the same page.
            if action == .openInBrowser && event.isARepeat { return true }
            self.perform?(action)
            return true
        }
        func uninstall() {
            if let monitor { NSEvent.removeMonitor(monitor) }
            monitor = nil
        }
    }
}
