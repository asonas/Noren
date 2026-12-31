// Whatever the order of keys, answers and reloads, the server must keep the last intent.
// The list and counts must agree with it, and no article may have two writes at once.
import XCTest
import KonpeitoAPI
import ReaderCore

private struct Seeded: RandomNumberGenerator {
    var state: UInt64
    mutating func next() -> UInt64 {
        state &+= 0x9E3779B97F4A7C15
        var z = state
        z = (z ^ (z >> 30)) &* 0xBF58476D1CE4E5B9
        z = (z ^ (z >> 27)) &* 0x94D049BB133111EB
        return z ^ (z >> 31)
    }
}

/// A server that answers only when the sequence says so. It holds what was really stored.
@MainActor private final class HeldServer: KonpeitoReading {
    enum Answer { case stored, refused(KonpeitoError) }
    struct Write { let id: Int; let read: Bool; let reply: CheckedContinuation<Void, any Error> }
    var stored: [Int: Bool]
    var writes: [Write] = []
    var lists: [@MainActor () -> Void] = []
    var overlapped = false
    init(_ count: Int) { stored = Dictionary(uniqueKeysWithValues: (1...count).map { ($0, false) }) }
    var unread: Int { stored.values.filter { !$0 }.count }
    func setRead(_ id: Int, to read: Bool) async throws {
        if writes.contains(where: { $0.id == id }) { overlapped = true }
        try await withCheckedThrowingContinuation { writes.append(.init(id: id, read: read, reply: $0)) }
    }
    func answer(_ index: Int, _ answer: Answer) {
        let write = writes.remove(at: index)
        switch answer {
        case .stored: stored[write.id] = write.read; write.reply.resume()
        case .refused(let error): write.reply.resume(throwing: error)
        }
    }
    private static func decode<T: Decodable>(_ json: String) throws -> T {
        let decoder = JSONDecoder()
        decoder.keyDecodingStrategy = .convertFromSnakeCase
        return try decoder.decode(T.self, from: Data(json.utf8))
    }
    // The state is taken when the request arrives, and the answer comes later.
    func bootstrap() async throws -> Bootstrap {
        let json = "{\"feeds\":[{\"id\":1,\"title\":\"feed\",\"unread_count\":\(unread),\"tags\":[]}],\"tags\":[],\"unread_count\":\(unread),\"settings\":{\"default_sort\":\"asc\",\"auto_mark_read\":true}}"
        await withCheckedContinuation { reply in lists.append { reply.resume() } }
        return try Self.decode(json)
    }
    func items(scope: ItemScope, order: KonpeitoAPI.SortOrder, cursor: String?, limit: Int) async throws -> ItemPage {
        let rows = stored.keys.sorted().filter { scope != .unread || stored[$0] == false }
            .map { "{\"id\":\($0),\"feed_id\":1,\"title\":\"a\",\"url\":\"https://example.com/\($0)\",\"published_at\":1,\"is_read\":\(stored[$0]!)}" }
        await withCheckedContinuation { reply in lists.append { reply.resume() } }
        return try Self.decode("{\"items\":[\(rows.joined(separator: ","))]}")
    }
}

@MainActor final class ReaderModelSequenceTests: XCTestCase {
    private struct Outcome { var problem: String?; var log: [String] }

    private func settle() async {
        for _ in 0..<12 { await Task.yield() }
        try? await Task.sleep(for: .microseconds(300))
        for _ in 0..<12 { await Task.yield() }
    }

    /// Runs one sequence of keys, answers and reloads, and checks what must hold.
    private func run(seed: UInt64, steps: Int) async -> Outcome {
        var rng = Seeded(state: seed)
        let server = HeldServer(6)
        // From a retry that goes out at once to one that only the next success or a reload sends.
        let wait = [Duration.zero, .milliseconds(3), .milliseconds(15), .seconds(30)][Int(seed % 4)]
        let model = ReaderModel(client: server, retryDelay: wait)
        var log: [String] = []
        var wanted: [Int: Bool] = [:]
        var judged = false
        let first = Task { await model.reload() }
        var loaded = false
        Task { await first.value; loaded = true }
        guard await poll({ !server.lists.isEmpty }) else {
            return .init(problem: "initial bootstrap timed out", log: log)
        }
        server.lists.removeFirst()()
        guard await poll({ !server.lists.isEmpty }) else {
            return .init(problem: "initial list timed out", log: log)
        }
        server.lists.removeFirst()()
        guard await poll({ loaded }) else {
            return .init(problem: "initial reload timed out", log: log)
        }

        func moved(from old: Int?) { if model.selectedID != old { judged = false } }
        for _ in 0..<steps {
            switch Int.random(in: 0..<16, using: &rng) {
            case 0...3:
                let old = model.selectedID
                await model.selectNext(); moved(from: old)
                log.append("next -> \(model.selectedID ?? 0)")
            case 4:
                let old = model.selectedID
                await model.selectPrevious(); moved(from: old)
                log.append("previous -> \(model.selectedID ?? 0)")
            case 5...7:
                guard let id = model.selectedID, model.selectedArticle != nil else { continue }
                model.markDisplayed(id)
                if !judged { wanted[id] = true }
                judged = true
                log.append("displayed \(id)")
            case 8, 9:
                guard let article = model.selectedArticle else { continue }
                model.toggleRead()
                judged = true
                wanted[article.id] = !article.isRead
                log.append("m \(article.id) read=\(!article.isRead)")
            case 10:
                Task { await model.reload() }
                log.append("reload")
            case 11:
                if !server.lists.isEmpty { server.lists.removeFirst()(); log.append("list arrives") }
            default:
                guard !server.writes.isEmpty else { continue }
                let index = Int.random(in: 0..<server.writes.count, using: &rng)
                let write = server.writes[index]
                let answer: HeldServer.Answer
                switch Int.random(in: 0..<5, using: &rng) {
                case 0, 1: answer = .stored
                case 2: answer = .refused(.connection)
                case 3: answer = .refused(.httpStatus(503))
                default: answer = .refused(.rateLimited)
                }
                server.answer(index, answer)
                log.append("write \(write.id)=\(write.read) \(answer)")
            }
            await settle()
            if server.overlapped { return .init(problem: "two writes for one article at the same time", log: log) }
        }
        // The server works again. Nothing else is done, so waiting writes have to go out by themselves.
        log.append("server works again")
        if wait == .seconds(30) { Task { await model.reload() } }
        // Long enough for a delay that has doubled a few times.
        var quietSince = ContinuousClock.now
        let longest: Duration = wait == .milliseconds(3) || wait == .milliseconds(15) ? wait * 32 : .milliseconds(20)
        let deadline = ContinuousClock.now + .seconds(5)
        while ContinuousClock.now - quietSince < longest {
            guard ContinuousClock.now < deadline else {
                return .init(problem: "writes and reloads did not settle", log: log)
            }
            await settle()
            if !server.writes.isEmpty || !server.lists.isEmpty { quietSince = .now }
            while !server.writes.isEmpty { server.answer(0, .stored) }
            while !server.lists.isEmpty { server.lists.removeFirst()() }
            try? await Task.sleep(for: .milliseconds(2))
        }
        let wrong = wanted.filter { server.stored[$0.key] != $0.value }.sorted { $0.key < $1.key }
        var problem: String?
        if server.overlapped { problem = "two writes for one article at the same time" }
        else if let bad = wrong.first { problem = "article \(bad.key) should be read=\(bad.value) on the server" }
        else if let bad = model.items.first(where: { server.stored[$0.id] != $0.isRead }) { problem = "the list shows read=\(bad.isRead) for \(bad.id)" }
        else if model.feeds.first?.unreadCount != server.unread { problem = "feed count disagrees with server" }
        else if model.unreadCount != server.unread { problem = "\(model.unreadCount) unread shown, \(server.unread) on the server" }
        return .init(problem: problem, log: log)
    }

    private func poll(_ condition: () -> Bool) async -> Bool {
        let deadline = ContinuousClock.now + .seconds(5)
        while ContinuousClock.now < deadline {
            if condition() { return true }
            await settle()
        }
        return condition()
    }

    private func check(seeds: Range<UInt64>, steps: Int) async {
        for start in stride(from: seeds.lowerBound, to: seeds.upperBound, by: 20) {
            let runs = (start..<min(start + 20, seeds.upperBound)).map { seed in
                Task { (seed, await self.run(seed: seed, steps: steps)) }
            }
            for run in runs {
                let (seed, outcome) = await run.value
                if let problem = outcome.problem {
                    XCTFail("seed \(seed): \(problem): \(outcome.log.joined(separator: "; "))")
                    return
                }
            }
        }
    }

    func testAnyOrderEndsWithWhatThePersonDidLast() async { await check(seeds: 0..<80, steps: 40) }
    func testShortSequences() async { await check(seeds: 10_000..<10_080, steps: 14) }
}
