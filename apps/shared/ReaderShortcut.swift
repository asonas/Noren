import AppKit

enum ReaderShortcut: Equatable {
    case next, previous, reload, toggleRead, openInBrowser, pageDown, pageUp
}

func readerShortcut(characters: String, modifiers: NSEvent.ModifierFlags, readerIsKey: Bool,
                    hasSheet: Bool, nativeInput: Bool, markedText: Bool,
                    webInput: Bool) -> ReaderShortcut? {
    guard readerIsKey, !hasSheet, !nativeInput, !markedText, !webInput else { return nil }
    if modifiers == .control {
        switch characters {
        case "\u{0E}": return .pageDown
        case "\u{10}": return .pageUp
        default: return nil
        }
    }
    guard modifiers.isEmpty else { return nil }
    switch characters {
    case "j": return .next
    case "k": return .previous
    case "r": return .reload
    case "m": return .toggleRead
    case ";": return .openInBrowser
    default: return nil
    }
}
