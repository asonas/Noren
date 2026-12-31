import Foundation

enum ReaderShortcut: Equatable {
    case next, previous, reload, toggleRead, openInBrowser
}

func readerShortcut(characters: String, hasModifiers: Bool, readerIsKey: Bool,
                    hasSheet: Bool, nativeInput: Bool, markedText: Bool,
                    webInput: Bool) -> ReaderShortcut? {
    guard readerIsKey, !hasSheet, !hasModifiers, !nativeInput, !markedText, !webInput else { return nil }
    switch characters {
    case "j": return .next
    case "k": return .previous
    case "r": return .reload
    case "m": return .toggleRead
    case ";": return .openInBrowser
    default: return nil
    }
}
