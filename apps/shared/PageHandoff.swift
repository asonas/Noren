import AppKit

func isWebPageURL(_ url: URL) -> Bool {
    guard let scheme = url.scheme?.lowercased(), ["http", "https"].contains(scheme),
          let host = url.host, !host.isEmpty else { return false }
    return true
}

@MainActor struct PageHandoff {
    var open: (URL, NSWorkspace.OpenConfiguration) -> Void = { url, configuration in
        NSWorkspace.shared.open(url, configuration: configuration, completionHandler: nil)
    }
    var pasteboard: NSPasteboard = .general

    func openInBrowser(_ url: URL) {
        guard isWebPageURL(url) else { return }
        let configuration = NSWorkspace.OpenConfiguration()
        configuration.activates = false
        open(url, configuration)
    }

    func copy(_ url: URL) {
        pasteboard.clearContents()
        pasteboard.setString(url.absoluteString, forType: .string)
    }
}
