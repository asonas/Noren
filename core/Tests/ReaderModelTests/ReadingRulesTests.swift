import Foundation
import XCTest
import KonpeitoAPI
import ReaderCore

private struct ReadingRules: Decodable {
    let scenarios: [Scenario]
    struct Scenario: Decodable {
        let name: String
        let initial: Initial
        let steps: [Step]
    }
    struct Initial: Decodable { let ids: [Int]; let unread: Int; let autoMarkRead: Bool? }
    struct Call: Codable, Equatable, Sendable { let id: Int; let read: Bool }
    struct Expected: Decodable {
        let selected: Int?; let read: [Int]; let unread: Int
        let writes: [Call]; let writeError: String?
    }
    struct Step: Decodable {
        let op: String; let id: Int?; let result: String?; let pending: Bool?; let expect: Expected
    }
}

private func ruleError(_ name: String?) -> KonpeitoError? {
    switch name {
    case nil, "ok": nil
    case "connection": .connection
    case "rateLimited": .rateLimited
    case "authentication": .authentication
    case "http500": .httpStatus(500)
    case "http403": .httpStatus(403)
    default: .unreadableResponse
    }
}

private actor RulesClient: KonpeitoReading {
    let initial: ReadingRules.Initial
    var confirmed: Set<Int> = []
    var calls: [ReadingRules.Call] = []
    var pending: [(ReadingRules.Call, CheckedContinuation<Void, any Error>)] = []
    init(_ initial: ReadingRules.Initial) { self.initial = initial }
    func bootstrap() throws -> Bootstrap {
        let setting = initial.autoMarkRead.map { ",\"auto_mark_read\":\($0)" } ?? ""
        return try decode("{\"feeds\":[],\"tags\":[],\"unread_count\":\(initial.unread - confirmed.count),\"settings\":{\"default_sort\":\"desc\"\(setting)}}")
    }
    func items(scope: ItemScope, order: KonpeitoAPI.SortOrder, cursor: String?, limit: Int) throws -> ItemPage {
        let rows = initial.ids.filter { !confirmed.contains($0) }.map {
            "{\"id\":\($0),\"feed_id\":1,\"title\":\"article\",\"published_at\":1}"
        }.joined(separator: ",")
        return try decode("{\"items\":[\(rows)]}")
    }
    private func decode<T: Decodable>(_ text: String) throws -> T {
        let decoder = JSONDecoder(); decoder.keyDecodingStrategy = .convertFromSnakeCase
        return try decoder.decode(T.self, from: Data(text.utf8))
    }
    func setRead(_ id: Int, to read: Bool) async throws {
        let call = ReadingRules.Call(id: id, read: read)
        calls.append(call)
        try await withCheckedThrowingContinuation { pending.append((call, $0)) }
    }
    func finish(_ reason: KonpeitoError?) throws {
        guard !pending.isEmpty else { throw KonpeitoError.unreadableResponse }
        let (call, continuation) = pending.removeFirst()
        if let reason { continuation.resume(throwing: reason) }
        else {
            if call.read { confirmed.insert(call.id) } else { confirmed.remove(call.id) }
            continuation.resume()
        }
    }
    func cancelPending() {
        let outstanding = pending; pending = []
        for (_, continuation) in outstanding { continuation.resume(throwing: KonpeitoError.authentication) }
    }
}

@MainActor final class ReadingRulesTests: XCTestCase {
    func testSharedReadingScenarios() async throws {
        let root = URL(fileURLWithPath: #filePath).deletingLastPathComponent()
            .deletingLastPathComponent().deletingLastPathComponent().deletingLastPathComponent()
        let rules = try JSONDecoder().decode(ReadingRules.self, from: Data(contentsOf: root.appendingPathComponent("rules/reading.json")))
        scenarios: for scenario in rules.scenarios {
            let stub = RulesClient(scenario.initial)
            let model = ReaderModel(client: stub, bootstrap: try await stub.bootstrap())
            await model.select(.unread)
            var reload: Task<Void, Never>?
            for (index, step) in scenario.steps.enumerated() {
                let label = "\(scenario.name) step \(index) \(step.op)"
                switch step.op {
                case "select": await model.selectArticle(try XCTUnwrap(step.id))
                case "next": await model.selectNext()
                case "previous": await model.selectPrevious()
                case "toggle": model.toggleRead()
                case "displayed": model.markDisplayed(try XCTUnwrap(step.id))
                case "finishWrite": try await stub.finish(ruleError(step.result))
                case "reload":
                    if step.pending == true { reload = Task { await model.reload() } }
                    else {
                        var finished = false
                        Task { await model.reload(); finished = true }
                        let deadline = ContinuousClock.now + .seconds(5)
                        while !finished && ContinuousClock.now < deadline {
                            try await Task.sleep(for: .milliseconds(1))
                        }
                        guard finished else {
                            XCTFail("\(label): reload timed out")
                            await stub.cancelPending()
                            continue scenarios
                        }
                    }
                default: XCTFail("Unknown operation: \(step.op)")
                }
                for _ in 0..<200 { await Task.yield() }
                if step.op == "finishWrite", let task = reload { await task.value; reload = nil }
                XCTAssertEqual(model.selectedID, step.expect.selected, label)
                XCTAssertEqual(model.items.filter(\.isRead).map(\.id).sorted(), step.expect.read.sorted(), label)
                XCTAssertEqual(model.unreadCount, step.expect.unread, label)
                let calls = await stub.calls
                XCTAssertEqual(calls, step.expect.writes, label)
                XCTAssertEqual(model.writeError, ruleError(step.expect.writeError), label)
            }
            await stub.cancelPending()
        }
    }
}
