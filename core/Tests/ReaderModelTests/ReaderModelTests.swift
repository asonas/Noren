import XCTest
import KonpeitoAPI
import ReaderCore

private func page(_ ids: [Int], cursor: String? = nil, urls: [Int] = []) throws -> ItemPage {
    let items = ids.map { id in
        let url = urls.contains(id) ? "\"https://example.com/\(id)\"" : "null"
        return "{\"id\":\(id),\"feed_id\":1,\"title\":\"article\",\"url\":\(url),\"published_at\":1}" }.joined(separator: ",")
    let next = cursor.map { ",\"next_cursor\":\"\($0)\"" } ?? ""
    return try snakeDecoder().decode(ItemPage.self, from: Data("{\"items\":[\(items)]\(next)}".utf8))
}
private actor Stub: KonpeitoReading {
    var readCalls: [(Int, Bool)] = []
    var readPending: [Int: CheckedContinuation<Void, any Error>] = [:]
    func setRead(_ id: Int, to read: Bool) async throws {
        let index = readCalls.count
        readCalls.append((id, read))
        try await withCheckedThrowingContinuation { readPending[index] = $0 }
    }
    func waitForWrites(_ count: Int) async {
        while readCalls.count < count { await Task.yield() }
    }
    func finishWrite(_ index: Int, _ error: KonpeitoError? = nil) {
        let continuation = readPending.removeValue(forKey: index)!
        if let error { continuation.resume(throwing: error) } else { continuation.resume() }
    }
    struct Call: Sendable { let scope: ItemScope; let cursor: String?; let order: KonpeitoAPI.SortOrder; let limit: Int }
    var calls: [Call] = []
    var pending: [Int: CheckedContinuation<ItemPage, any Error>] = [:]
    var snapshot: Bootstrap?
    func setBootstrap(_ bootstrap: Bootstrap) { snapshot = bootstrap }
    func bootstrap() async throws -> Bootstrap {
        if let snapshot { return snapshot }
        return try snakeDecoder().decode(Bootstrap.self, from: Data(#"{"feeds":[{"id":1,"title":"feed","site_url":null,"unread_count":60,"tags":[{"id":1},{"id":2}]}],"tags":[{"id":2,"name":"second"},{"id":1,"name":"first"}],"unread_count":60,"settings":{"default_sort":"asc"}}"#.utf8))
    }
    func items(scope: ItemScope, order: KonpeitoAPI.SortOrder, cursor: String?, limit: Int) async throws -> ItemPage {
        let index = calls.count
        calls.append(Call(scope: scope, cursor: cursor, order: order, limit: limit))
        return try await withCheckedThrowingContinuation { pending[index] = $0 }
    }
    func waitForCalls(_ count: Int) async {
        while calls.count < count { await Task.yield() }
    }
    func finish(_ index: Int, _ result: Result<ItemPage, KonpeitoError>) {
        pending.removeValue(forKey: index)!.resume(with: result.mapError { $0 as any Error })
    }
}

@MainActor final class ReaderModelTests: XCTestCase {
    func testNextArticlesSkipMissingURLs() async throws {
        let stub = Stub()
        let model = ReaderModel(client: stub)
        let load = Task { await model.select(.all) }
        await stub.waitForCalls(1)
        await stub.finish(0, .success(try page([1, 2, 3, 4, 5, 6], urls: [3, 5, 6])))
        await load.value
        await model.selectArticle(1)
        XCTAssertEqual(model.nextArticles(3).map(\.id), [3, 5, 6])
        XCTAssertEqual(model.nextArticles(2).map(\.id), [3, 5])
    }
    func testNextArticlesFollowListSelection() async throws {
        let stub = Stub()
        let model = ReaderModel(client: stub)
        let load = Task { await model.select(.all) }
        await stub.waitForCalls(1)
        await stub.finish(0, .success(try page([3, 1, 2], urls: [3, 1, 2])))
        await load.value
        XCTAssertTrue(model.nextArticles(3).isEmpty)
        await model.selectArticle(3)
        XCTAssertEqual(model.nextArticles(3).map(\.id), [1, 2])
        XCTAssertEqual(model.nextArticles(1).map(\.id), [1])
        XCTAssertTrue(model.nextArticles(0).isEmpty)
        await model.selectArticle(1)
        XCTAssertEqual(model.nextArticles(3).map(\.id), [2])
        await model.selectArticle(2)
        XCTAssertTrue(model.nextArticles(3).isEmpty)
    }
    private func readingModel(_ stub: Stub, auto: Bool? = true, retryDelay: Duration = .seconds(2)) async throws -> ReaderModel {
        let field = auto.map { ",\"auto_mark_read\":\($0)" } ?? ""
        let snapshot = try snakeDecoder().decode(Bootstrap.self, from: Data("{\"feeds\":[{\"id\":1,\"title\":\"feed\",\"unread_count\":3,\"tags\":[{\"id\":1},{\"id\":2}]}],\"tags\":[],\"unread_count\":3,\"settings\":{\"default_sort\":\"desc\"\(field)}}".utf8))
        await stub.setBootstrap(snapshot)
        let model = ReaderModel(client: stub, bootstrap: snapshot, retryDelay: retryDelay)
        let load = Task { await model.select(.unread) }
        let listed = try await poll { await stub.calls.count == 1 }
        XCTAssertTrue(listed)
        guard listed else { throw CancellationError() }
        await stub.finish(0, .success(try page([1, 2, 3])))
        let loaded = try await poll { !model.isLoading }
        XCTAssertTrue(loaded)
        guard loaded else { throw CancellationError() }
        await load.value
        await model.selectArticle(2)
        return model
    }
    func testOptimisticCountsAndCoalescing() async throws {
        let stub = Stub()
        let model = try await readingModel(stub)
        model.toggleRead()
        XCTAssertEqual(model.unreadCount, 2)
        XCTAssertEqual(model.feeds[0].unreadCount, 2)
        XCTAssertEqual(model.selectedArticle?.isRead, true)
        await stub.waitForWrites(1)
        model.toggleRead()
        model.toggleRead()
        model.toggleRead()
        XCTAssertEqual(model.unreadCount, 3)
        await stub.finishWrite(0)
        await stub.waitForWrites(2)
        let calls = await stub.readCalls
        XCTAssertEqual(calls.map { $0.1 }, [true, false])
        await stub.finishWrite(1)
        for _ in 0..<20 { await Task.yield() }
        XCTAssertEqual(model.feeds[0].unreadCount, 3)
    }
    func testAutomaticReadRequiresSettingAndFreshSelection() async throws {
        for setting in [nil, false, true] as [Bool?] {
            let stub = Stub()
            let model = try await readingModel(stub, auto: setting)
            model.markDisplayed(1)
            XCTAssertFalse(model.selectedArticle!.isRead)
            model.markDisplayed(2)
            XCTAssertEqual(model.selectedArticle?.isRead, setting == true)
            guard setting == true else { continue }
            await stub.waitForWrites(1)
            await stub.finishWrite(0)
            for _ in 0..<20 { await Task.yield() }
            model.toggleRead()
            model.markDisplayed(2)
            XCTAssertFalse(model.selectedArticle!.isRead)
            await stub.waitForWrites(2)
            await stub.finishWrite(1)
            for _ in 0..<20 { await Task.yield() }
            await model.selectArticle(1)
            await model.selectArticle(2)
            model.markDisplayed(2)
            XCTAssertTrue(model.selectedArticle!.isRead)
            await stub.waitForWrites(3)
            await stub.finishWrite(2)
        }
    }
    func testWriteFailuresRetryAndRollback() async throws {
        for reason in [KonpeitoError.connection, .httpStatus(500), .rateLimited, .authentication] {
            let stub = Stub()
            let model = try await readingModel(stub)
            model.toggleRead()
            await stub.waitForWrites(1)
            await stub.finishWrite(0, reason)
            let retry = reason == .connection || reason == .httpStatus(500)
            if retry {
                await stub.waitForWrites(2)
                await stub.finishWrite(1, reason)
            }
            while model.writeError == nil { await Task.yield() }
            XCTAssertEqual(model.writeError, reason)
            XCTAssertFalse(model.selectedArticle!.isRead)
            XCTAssertEqual(model.unreadCount, 3)
            XCTAssertEqual(model.feeds[0].unreadCount, 3)
            let count = await stub.readCalls.count
            XCTAssertEqual(count, retry ? 2 : 1)
            if reason == .authentication {
                await model.selectArticle(1)
                model.markDisplayed(1)
                XCTAssertFalse(model.selectedArticle!.isRead)
                let reload = Task { await model.reload() }
                let listed = try await poll { await stub.calls.count == 2 }
                XCTAssertTrue(listed)
                guard listed else { return }
                await stub.finish(1, .success(try page([1, 2, 3])))
                await reload.value
                XCTAssertNil(model.writeError)
                await model.selectArticle(2)
                model.markDisplayed(2)
                XCTAssertTrue(model.selectedArticle!.isRead)
                await stub.waitForWrites(2)
                await stub.finishWrite(1)
            }
        }
    }
    private func failRead(_ model: ReaderModel, _ stub: Stub, reason: KonpeitoError) async throws {
        model.toggleRead()
        let sent = try await poll { await stub.readCalls.count == 1 }
        XCTAssertTrue(sent)
        guard sent else { throw CancellationError() }
        await stub.finishWrite(0, reason)
        if reason == .connection || reason == .httpStatus(503) {
            let retried = try await poll { await stub.readCalls.count == 2 }
            XCTAssertTrue(retried)
            guard retried else { throw CancellationError() }
            await stub.finishWrite(1, reason)
        }
        let failed = try await poll { model.writeError != nil }
        XCTAssertTrue(failed)
        guard failed else { throw CancellationError() }
    }
    private func settleWrites() async {
        for _ in 0..<100 { await Task.yield() }
    }
    private func poll(_ condition: () async -> Bool) async throws -> Bool {
        let deadline = ContinuousClock.now + .seconds(10)
        while ContinuousClock.now < deadline {
            if await condition() { return true }
            try await Task.sleep(for: .milliseconds(1))
        }
        return await condition()
    }
    private func observeTimer(_ duration: Duration = .milliseconds(700)) async throws {
        let deadline = ContinuousClock.now + duration
        while ContinuousClock.now < deadline {
            await settleWrites()
            try await Task.sleep(for: .milliseconds(1))
        }
    }
    func testDeferredReadRetriesAfterDelay() async throws {
        for reason in [KonpeitoError.connection, .httpStatus(503), .rateLimited] {
            let stub = Stub()
            let model = try await readingModel(stub, retryDelay: .milliseconds(500))
            model.markDisplayed(2)
            let immediateAttempts = reason == .rateLimited ? 1 : 2
            for index in 0..<immediateAttempts {
                let sent = try await poll { await stub.readCalls.count == index + 1 }
                XCTAssertTrue(sent)
                guard sent else { return }
                await stub.finishWrite(index, reason)
            }
            let failed = try await poll { model.writeError == reason }
            XCTAssertTrue(failed)
            XCTAssertFalse(model.selectedArticle!.isRead)
            XCTAssertEqual(model.unreadCount, 3)
            let retried = try await poll { await stub.readCalls.count == immediateAttempts + 1 }
            XCTAssertTrue(retried)
            guard retried else { return }
            let calls = await stub.readCalls
            XCTAssertEqual(calls.last?.0, 2)
            XCTAssertEqual(calls.last?.1, true)
            await stub.finishWrite(immediateAttempts)
            await settleWrites()
            XCTAssertTrue(model.selectedArticle!.isRead)
            XCTAssertEqual(model.unreadCount, 2)
            XCTAssertEqual(model.feeds[0].unreadCount, 2)
            XCTAssertNil(model.writeError)
        }
    }
    func testQuickRunRetriesAllDeferredReadsAfterDelay() async throws {
        let stub = Stub()
        let model = try await readingModel(stub, retryDelay: .milliseconds(500))
        for id in 1...3 {
            await model.selectArticle(id)
            model.markDisplayed(id)
            let sent = try await poll { await stub.readCalls.count == id }
            XCTAssertTrue(sent)
            guard sent else { return }
            await stub.finishWrite(id - 1, .rateLimited)
            let failed = try await poll {
                model.writeError == .rateLimited && model.items.allSatisfy { !$0.isRead }
            }
            XCTAssertTrue(failed)
            XCTAssertTrue(model.items.allSatisfy { !$0.isRead })
        }
        let retried = try await poll { await stub.readCalls.count == 6 }
        XCTAssertTrue(retried)
        guard retried else { return }
        let calls = await stub.readCalls
        XCTAssertEqual(Set(calls.dropFirst(3).map { $0.0 }), Set([1, 2, 3]))
        XCTAssertTrue(calls.allSatisfy { $0.1 })
        for index in 3..<6 { await stub.finishWrite(index) }
        await settleWrites()
        XCTAssertTrue(model.items.allSatisfy(\.isRead))
        XCTAssertEqual(model.selectedID, 3)
        XCTAssertEqual(model.unreadCount, 0)
        XCTAssertEqual(model.feeds[0].unreadCount, 0)
        XCTAssertNil(model.writeError)
    }
    func testDeferredReadRetriesWithGrowingDelayUntilSuccess() async throws {
        let stub = Stub()
        let model = try await readingModel(stub, retryDelay: .milliseconds(50))
        model.markDisplayed(2)
        var failedAt: ContinuousClock.Instant?
        for index in 0..<4 {
            let sent = try await poll { await stub.readCalls.count == index + 1 }
            XCTAssertTrue(sent)
            guard sent else { return }
            if let failedAt {
                XCTAssertGreaterThanOrEqual(ContinuousClock.now - failedAt, .milliseconds(50 * (1 << (index - 1))))
            }
            XCTAssertTrue(model.selectedArticle!.isRead)
            XCTAssertNil(model.writeError)
            if index < 3 {
                failedAt = .now
                await stub.finishWrite(index, .rateLimited)
            } else {
                await stub.finishWrite(index)
            }
        }
        await settleWrites()
        let calls = await stub.readCalls
        XCTAssertEqual(calls.map { $0.0 }, [2, 2, 2, 2])
        XCTAssertEqual(calls.map { $0.1 }, [true, true, true, true])
        XCTAssertTrue(model.selectedArticle!.isRead)
        XCTAssertEqual(model.unreadCount, 2)
        XCTAssertEqual(model.feeds[0].unreadCount, 2)
        XCTAssertNil(model.writeError)
    }
    func testForbiddenReadDoesNotRetryAfterDelay() async throws {
        let stub = Stub()
        let model = try await readingModel(stub, retryDelay: .milliseconds(500))
        model.markDisplayed(2)
        let sent = try await poll { await stub.readCalls.count == 1 }
        XCTAssertTrue(sent)
        guard sent else { return }
        await stub.finishWrite(0, .httpStatus(403))
        try await observeTimer()
        let count = await stub.readCalls.count
        XCTAssertEqual(count, 1)
        XCTAssertFalse(model.selectedArticle!.isRead)
        XCTAssertEqual(model.writeError, .httpStatus(403))
    }
    func testReleasedModelDoesNotResendDeferredRead() async throws {
        let stub = Stub()
        var model: ReaderModel? = try await readingModel(stub, retryDelay: .milliseconds(500))
        model?.markDisplayed(2)
        let sent = try await poll { await stub.readCalls.count == 1 }
        XCTAssertTrue(sent)
        guard sent else { return }
        await stub.finishWrite(0, .rateLimited)
        let failed = try await poll { model?.writeError == .rateLimited }
        XCTAssertTrue(failed)
        guard failed else { return }
        // The app drops the model when the person changes the server.
        model = nil
        try await observeTimer()
        let count = await stub.readCalls.count
        XCTAssertEqual(count, 1)
    }
    func testDeferredReadRetriesAfterTimerFiresWithoutDeferredWrites() async throws {
        let stub = Stub()
        let model = try await readingModel(stub, retryDelay: .milliseconds(500))
        try await failRead(model, stub, reason: .rateLimited)
        model.toggleRead()
        let manual = try await poll { await stub.readCalls.count == 2 }
        XCTAssertTrue(manual)
        guard manual else { return }
        try await observeTimer(.milliseconds(800))
        await stub.finishWrite(1, .rateLimited)
        let retried = try await poll { await stub.readCalls.count == 3 }
        XCTAssertTrue(retried)
        guard retried else { return }
        let calls = await stub.readCalls
        XCTAssertEqual(calls.map { $0.0 }, [2, 2, 2])
        XCTAssertTrue(calls.allSatisfy { $0.1 })
        await stub.finishWrite(2)
        await settleWrites()
        XCTAssertTrue(model.selectedArticle!.isRead)
        XCTAssertNil(model.writeError)
    }
    func testDeferredReadRetriesAfterTriggeredAttemptFails() async throws {
        for reloads in [false, true] {
            let stub = Stub()
            let model = try await readingModel(stub, retryDelay: .milliseconds(500))
            try await failRead(model, stub, reason: .rateLimited)
            var reloadFinished = false
            if reloads {
                Task { await model.reload(); reloadFinished = true }
            } else {
                await model.selectArticle(1)
                model.markDisplayed(1)
                let sent = try await poll { await stub.readCalls.count == 2 }
                XCTAssertTrue(sent)
                guard sent else { return }
                await stub.finishWrite(1)
            }
            let attempt = reloads ? 1 : 2
            let triggered = try await poll { await stub.readCalls.count == attempt + 1 }
            XCTAssertTrue(triggered, "reload=\(reloads)")
            guard triggered else { return }
            let calls = await stub.readCalls
            XCTAssertEqual(calls.last?.0, 2)
            await stub.finishWrite(attempt, .rateLimited)
            if reloads {
                let listed = try await poll { await stub.calls.count == 2 }
                XCTAssertTrue(listed)
                guard listed else { return }
                await stub.finish(1, .success(try page([1, 2, 3])))
                let finished = try await poll { reloadFinished }
                XCTAssertTrue(finished)
                guard finished else { return }
            }
            let retried = try await poll { await stub.readCalls.count == attempt + 2 }
            XCTAssertTrue(retried, "reload=\(reloads)")
            guard retried else { return }
            let finalCalls = await stub.readCalls
            XCTAssertEqual(finalCalls.last?.0, 2)
            XCTAssertEqual(finalCalls.last?.1, true)
            await stub.finishWrite(attempt + 1)
            await settleWrites()
            XCTAssertTrue(model.items.first { $0.id == 2 }!.isRead)
        }
    }
    func testAuthenticationStopsAllDeferredReadRetries() async throws {
        let stub = Stub()
        let model = try await readingModel(stub, retryDelay: .milliseconds(50))
        for id in [1, 3] {
            await model.selectArticle(id)
            model.markDisplayed(id)
        }
        let sent = try await poll { await stub.readCalls.count == 2 }
        XCTAssertTrue(sent)
        guard sent else { return }
        await stub.finishWrite(0, .rateLimited)
        await stub.finishWrite(1, .rateLimited)
        let retried = try await poll { await stub.readCalls.count == 4 }
        XCTAssertTrue(retried)
        guard retried else { return }
        let calls = await stub.readCalls
        XCTAssertEqual(Set(calls.suffix(2).map { $0.0 }), Set([1, 3]))
        await stub.finishWrite(2, .authentication)
        await stub.finishWrite(3, .authentication)
        let failed = try await poll { model.items.allSatisfy { !$0.isRead } && model.writeError == .authentication }
        XCTAssertTrue(failed)
        guard failed else { return }
        try await observeTimer(.milliseconds(300))
        let count = await stub.readCalls.count
        XCTAssertEqual(count, 4)
        XCTAssertTrue(model.items.allSatisfy { !$0.isRead })
        XCTAssertEqual(model.writeError, .authentication)
    }
    func testManualUnreadDiscardsDeferredReadBeforeTimer() async throws {
        let stub = Stub()
        let model = try await readingModel(stub, retryDelay: .milliseconds(500))
        model.markDisplayed(2)
        let sent = try await poll { await stub.readCalls.count == 1 }
        XCTAssertTrue(sent)
        guard sent else { return }
        await stub.finishWrite(0, .rateLimited)
        let failed = try await poll { model.writeError == .rateLimited }
        XCTAssertTrue(failed)
        XCTAssertFalse(model.selectedArticle!.isRead)
        model.toggleRead()
        let manual = try await poll { await stub.readCalls.count == 2 }
        XCTAssertTrue(manual)
        guard manual else { return }
        model.toggleRead()
        await stub.finishWrite(1)
        let unread = try await poll { await stub.readCalls.count == 3 }
        XCTAssertTrue(unread)
        guard unread else { return }
        await stub.finishWrite(2)
        try await observeTimer()
        let calls = await stub.readCalls
        XCTAssertEqual(calls.map { $0.1 }, [true, true, false])
        XCTAssertFalse(model.selectedArticle!.isRead)
        XCTAssertEqual(model.unreadCount, 3)
        XCTAssertEqual(model.feeds[0].unreadCount, 3)
        XCTAssertNil(model.writeError)
    }
    func testDeferredReadRetriesAfterAnotherSuccess() async throws {
        for reason in [KonpeitoError.connection, .httpStatus(503), .rateLimited] {
            let stub = Stub()
            let model = try await readingModel(stub)
            try await failRead(model, stub, reason: reason)
            let start = await stub.readCalls.count
            await model.selectArticle(1)
            model.markDisplayed(1)
            XCTAssertEqual(model.writeError, reason)
            await stub.waitForWrites(start + 1)
            XCTAssertEqual(model.writeError, reason)
            await stub.finishWrite(start)
            await settleWrites()
            let calls = await stub.readCalls
            XCTAssertEqual(calls.count, start + 2)
            guard calls.count == start + 2 else { continue }
            XCTAssertEqual(calls.last?.0, 2)
            XCTAssertEqual(calls.last?.1, true)
            XCTAssertTrue(model.items.first { $0.id == 2 }!.isRead)
            XCTAssertEqual(model.unreadCount, 1)
            XCTAssertEqual(model.feeds[0].unreadCount, 1)
            XCTAssertNil(model.writeError)
            await stub.finishWrite(start + 1)
            await settleWrites()
            XCTAssertEqual(model.unreadCount, 1)
            XCTAssertEqual(model.feeds[0].unreadCount, 1)
            XCTAssertNil(model.writeError)
        }
    }
    func testDeferredReadFailureWaitsForAnotherTrigger() async throws {
        let stub = Stub()
        let model = try await readingModel(stub)
        try await failRead(model, stub, reason: .rateLimited)
        await model.selectArticle(1)
        model.markDisplayed(1)
        await stub.waitForWrites(2)
        await stub.finishWrite(1)
        await settleWrites()
        let calls = await stub.readCalls.count
        XCTAssertEqual(calls, 3)
        guard calls == 3 else { return }
        await stub.finishWrite(2, .rateLimited)
        await settleWrites()
        XCTAssertEqual(model.writeError, .rateLimited)
        XCTAssertFalse(model.items.first { $0.id == 2 }!.isRead)
        XCTAssertEqual(model.unreadCount, 2)
        XCTAssertEqual(model.feeds[0].unreadCount, 2)
        let finalCalls = await stub.readCalls.count
        XCTAssertEqual(finalCalls, 3)
    }
    func testDeferredReadRetriesBeforeReplacingList() async throws {
        for scope in [ItemScope.unread, .feed(1)] {
            let stub = Stub()
            let model = try await readingModel(stub)
            try await failRead(model, stub, reason: .rateLimited)
            let reload = Task { if scope == .unread { await model.reload() } else { await model.select(scope) } }
            await settleWrites()
            let calls = await stub.readCalls
            XCTAssertEqual(calls.count, 2)
            if calls.count == 2 {
                XCTAssertEqual(calls.last?.0, 2)
                XCTAssertEqual(calls.last?.1, true)
                XCTAssertEqual(model.unreadCount, 2)
                XCTAssertEqual(model.feeds[0].unreadCount, 2)
                let lists = await stub.calls.count
                XCTAssertEqual(lists, 1)
                XCTAssertNil(model.writeError)
                await stub.finishWrite(1)
            }
            await stub.waitForCalls(2)
            await stub.finish(1, .success(try page([1, 3])))
            await reload.value
        }
    }
    func testManualToggleDiscardsDeferredRead() async throws {
        let stub = Stub()
        let model = try await readingModel(stub)
        try await failRead(model, stub, reason: .rateLimited)
        model.toggleRead()
        await stub.waitForWrites(2)
        model.toggleRead()
        await stub.finishWrite(1)
        await stub.waitForWrites(3)
        await stub.finishWrite(2)
        await settleWrites()
        await model.selectArticle(1)
        model.markDisplayed(1)
        await stub.waitForWrites(4)
        await stub.finishWrite(3)
        await settleWrites()
        let calls = await stub.readCalls
        XCTAssertEqual(calls.map { $0.0 }, [2, 2, 2, 1])
        XCTAssertEqual(calls.map { $0.1 }, [true, true, false, true])
        XCTAssertFalse(model.items.first { $0.id == 2 }!.isRead)
        XCTAssertEqual(model.unreadCount, 2)
    }
    func testForbiddenReadIsNotDeferred() async throws {
        let stub = Stub()
        let model = try await readingModel(stub)
        try await failRead(model, stub, reason: .httpStatus(403))
        await model.selectArticle(1)
        model.markDisplayed(1)
        await stub.waitForWrites(2)
        await stub.finishWrite(1)
        await settleWrites()
        let reload = Task { await model.reload() }
        await stub.waitForCalls(2)
        await stub.finish(1, .success(try page([1, 2, 3])))
        await reload.value
        let calls = await stub.readCalls
        XCTAssertEqual(calls.map { $0.0 }, [2, 1])
    }
    func testReloadRetainsMissingSelectionAtItsPosition() async throws {
        let stub = Stub()
        let model = try await readingModel(stub)
        let reload = Task { await model.reload() }
        await stub.waitForCalls(2)
        await stub.finish(1, .success(try page([1, 3])))
        await reload.value
        XCTAssertEqual(model.items.map(\.id), [1, 2, 3])
        XCTAssertEqual(model.selectedID, 2)
        await model.selectNext()
        XCTAssertEqual(model.selectedID, 3)
        let next = Task { await model.reload() }
        await stub.waitForCalls(3)
        await stub.finish(2, .success(try page([1, 3])))
        await next.value
        XCTAssertEqual(model.items.map(\.id), [1, 3])
    }
    func testReloadWaitsForWritesAndRetriesStaleRead() async throws {
        let stub = Stub()
        let model = try await readingModel(stub)
        let reload = Task { await model.reload() }
        await stub.waitForCalls(2)
        model.toggleRead()
        await stub.waitForWrites(1)
        await stub.finish(1, .success(try page([1, 2, 3])))
        for _ in 0..<20 { await Task.yield() }
        XCTAssertEqual(model.unreadCount, 2)
        XCTAssertTrue(model.selectedArticle!.isRead)
        let count = await stub.calls.count
        XCTAssertEqual(count, 2)
        let snapshot = try snakeDecoder().decode(Bootstrap.self, from: Data(#"{"feeds":[{"id":1,"title":"feed","unread_count":2,"tags":[]}],"tags":[],"unread_count":2,"settings":{"default_sort":"desc"}}"#.utf8))
        await stub.setBootstrap(snapshot)
        await stub.finishWrite(0)
        await stub.waitForCalls(3)
        await stub.finish(2, .success(try page([1, 3])))
        await reload.value
        XCTAssertEqual(model.unreadCount, 2)
        XCTAssertEqual(model.feeds[0].unreadCount, 2)
        XCTAssertTrue(model.selectedArticle!.isRead)
    }
    func testReloadStartsAfterPendingWriteAndSkipsMatchingFinalState() async throws {
        let stub = Stub()
        let model = try await readingModel(stub)
        model.toggleRead()
        await stub.waitForWrites(1)
        model.toggleRead()
        model.toggleRead()
        let reload = Task { await model.reload() }
        for _ in 0..<20 { await Task.yield() }
        let count = await stub.calls.count
        XCTAssertEqual(count, 1)
        await stub.finishWrite(0)
        await stub.waitForCalls(2)
        let writes = await stub.readCalls.count
        XCTAssertEqual(writes, 1)
        await stub.finish(1, .success(try page([1, 3])))
        await reload.value
        XCTAssertTrue(model.selectedArticle!.isRead)
    }
    func testRollbackAfterScopeChangeKeepsFeedCounts() async throws {
        let stub = Stub()
        let model = try await readingModel(stub)
        model.toggleRead()
        await stub.waitForWrites(1)
        let change = Task { await model.select(.feed(9)) }
        while model.scope != .feed(9) { await Task.yield() }
        XCTAssertTrue(model.items.isEmpty)
        await stub.finishWrite(0, .rateLimited)
        await stub.waitForCalls(2)
        await stub.finish(1, .success(try page([])))
        await change.value
        XCTAssertEqual(model.unreadCount, 3)
        XCTAssertEqual(model.feeds[0].unreadCount, 3)
        XCTAssertEqual(model.writeError, .rateLimited)
    }
    private func sidebarBootstrap(unreadOnly: Bool, unread: Int = 2) throws -> Bootstrap {
        let json = """
        {"feeds":[
          {"id":3,"title":"untagged unread","unread_count":1,"tags":[]},
          {"id":2,"title":"read","unread_count":0,"tags":[{"id":2}]},
          {"id":1,"title":"two tags","unread_count":\(unread),"tags":[{"id":1},{"id":2}]},
          {"id":4,"title":"untagged read","unread_count":0,"tags":[]},
          {"id":5,"title":"another unread","unread_count":1,"tags":[{"id":1}]}
        ],"tags":[{"id":2,"name":"second"},{"id":1,"name":"first"},{"id":3,"name":"empty"}],
        "unread_count":\(unread + 2),"settings":{"default_sort":"desc","unread_only_feeds":\(unreadOnly)}}
        """
        return try snakeDecoder().decode(Bootstrap.self, from: Data(json.utf8))
    }

    func testSidebarWithSettingDisabledAndEnabled() throws {
        let all = ReaderModel(client: Stub(), bootstrap: try sidebarBootstrap(unreadOnly: false))
        XCTAssertEqual(all.sidebarTags.map(\.id), [2, 1, 3])
        XCTAssertEqual(all.sectionFeeds(2).map(\.id), [2, 1])
        XCTAssertEqual(all.sectionFeeds(1).map(\.id), [1, 5])
        XCTAssertEqual(all.sectionFeeds(nil).map(\.id), [3, 4])

        let unread = ReaderModel(client: Stub(), bootstrap: try sidebarBootstrap(unreadOnly: true))
        XCTAssertEqual(unread.sidebarTags.map(\.id), [2, 1])
        XCTAssertEqual(unread.sectionFeeds(2).map(\.id), [1])
        XCTAssertEqual(unread.sectionFeeds(1).map(\.id), [1, 5])
        XCTAssertEqual(unread.sectionFeeds(nil).map(\.id), [3])
    }

    func testSidebarKeepsSelectedFeedAndTagUntilSelectionChanges() async throws {
        let stub = Stub()
        let model = ReaderModel(client: stub, bootstrap: try sidebarBootstrap(unreadOnly: true, unread: 0))
        for (index, scope) in [ItemScope.feed(1), .tag(2), .feed(4), .unread].enumerated() {
            let select = Task { await model.select(scope) }
            await stub.waitForCalls(index + 1)
            await stub.finish(index, .success(try page([])))
            await select.value
            XCTAssertEqual(model.sectionFeeds(1).map(\.id), scope == .feed(1) ? [1, 5] : [5])
            XCTAssertEqual(model.sectionFeeds(2).map(\.id), scope == .feed(1) ? [1] : [])
            XCTAssertEqual(model.sidebarTags.map(\.id), scope == .feed(1) || scope == .tag(2) ? [2, 1] : [1])
            XCTAssertEqual(model.sectionFeeds(nil).map(\.id), scope == .feed(4) ? [3, 4] : [3])
        }
    }

    func testReloadUpdatesSidebarSettingWithBootstrap() async throws {
        let stub = Stub()
        let model = ReaderModel(client: stub, bootstrap: try sidebarBootstrap(unreadOnly: true))
        await stub.setBootstrap(try sidebarBootstrap(unreadOnly: false))
        let reload = Task { await model.reload() }
        await stub.waitForCalls(1)
        XCTAssertEqual(model.sectionFeeds(2).map(\.id), [1])
        await stub.finish(0, .success(try page([])))
        await reload.value
        XCTAssertEqual(model.sidebarTags.map(\.id), [2, 1, 3])
        XCTAssertEqual(model.sectionFeeds(2).map(\.id), [2, 1])
        XCTAssertEqual(model.sectionFeeds(nil).map(\.id), [3, 4])
        await stub.setBootstrap(try sidebarBootstrap(unreadOnly: true))
        let nextReload = Task { await model.reload() }
        await stub.waitForCalls(2)
        await stub.finish(1, .success(try page([])))
        await nextReload.value
        XCTAssertEqual(model.sidebarTags.map(\.id), [2, 1])
        XCTAssertEqual(model.sectionFeeds(2).map(\.id), [1])
    }

    func testReloadKeepsSelectedFeedWhenUnreadReachesZero() async throws {
        let stub = Stub()
        let model = ReaderModel(client: stub, bootstrap: try sidebarBootstrap(unreadOnly: true))
        let select = Task { await model.select(.feed(1)) }
        await stub.waitForCalls(1)
        await stub.finish(0, .success(try page([])))
        await select.value
        await stub.setBootstrap(try sidebarBootstrap(unreadOnly: true, unread: 0))
        let reload = Task { await model.reload() }
        await stub.waitForCalls(2)
        await stub.finish(1, .success(try page([])))
        await reload.value
        XCTAssertEqual(model.feeds.first { $0.id == 1 }?.unreadCount, 0)
        XCTAssertEqual(model.sectionFeeds(1).map(\.id), [1, 5])
        XCTAssertEqual(model.sectionFeeds(2).map(\.id), [1])
        XCTAssertEqual(model.sidebarTags.map(\.id), [2, 1])
        let leave = Task { await model.select(.unread) }
        await stub.waitForCalls(3)
        await stub.finish(2, .success(try page([])))
        await leave.value
        XCTAssertEqual(model.sectionFeeds(1).map(\.id), [5])
        XCTAssertTrue(model.sectionFeeds(2).isEmpty)
        XCTAssertEqual(model.sidebarTags.map(\.id), [1])
    }

    func testSelectionPaginationReloadAndFailure() async throws {
        let stub = Stub()
        let model = ReaderModel(client: stub)
        let reload = Task { await model.reload() }
        await stub.waitForCalls(1)
        XCTAssertEqual(model.scope, .unread)
        XCTAssertTrue(model.isLoading)
        XCTAssertFalse(model.isLoadingMore)
        await stub.finish(0, .success(try page(Array(1...50), cursor: "next")))
        await reload.value
        XCTAssertFalse(model.isLoading)
        XCTAssertFalse(model.isLoadingMore)
        XCTAssertEqual(model.tags.map(\.id), [2, 1])
        let calls = await stub.calls
        XCTAssertEqual(calls[0].order, .asc)
        XCTAssertEqual(calls[0].limit, 50)
        await model.selectPrevious()
        XCTAssertNil(model.selectedID)
        await model.selectNext()
        XCTAssertEqual(model.selectedID, 1)
        await model.selectPrevious()
        XCTAssertEqual(model.selectedID, 1)
        let select = Task { await model.selectArticle(48) }
        await stub.waitForCalls(2)
        XCTAssertFalse(model.isLoading)
        XCTAssertTrue(model.isLoadingMore)
        let duplicate = Task { await model.loadMore() }
        await Task.yield()
        let count = await stub.calls.count
        XCTAssertEqual(count, 2)
        await stub.finish(1, .success(try page(Array(51...60))))
        await select.value
        await duplicate.value
        XCTAssertFalse(model.isLoading)
        XCTAssertFalse(model.isLoadingMore)
        XCTAssertEqual(model.items.count, 60)
        XCTAssertEqual(model.selectedID, 48)
        await model.selectArticle(60)
        await model.selectNext()
        XCTAssertEqual(model.selectedID, 60)
        let refresh = Task { await model.reload() }
        await stub.waitForCalls(3)
        await stub.finish(2, .success(try page([60, 59])))
        await refresh.value
        XCTAssertEqual(model.selectedID, 60)
        let failure = Task { await model.reload() }
        await stub.waitForCalls(4)
        await stub.finish(3, .failure(.connection))
        await failure.value
        XCTAssertEqual(model.items.map(\.id), [60, 59])
        XCTAssertEqual(model.lastError, .connection)
        XCTAssertFalse(model.isLoading)
        let changed = Task { await model.select(.feed(2)) }
        await stub.waitForCalls(5)
        XCTAssertTrue(model.items.isEmpty)
        XCTAssertNil(model.selectedID)
        XCTAssertFalse(model.hasMore)
        await stub.finish(4, .failure(.connection))
        await changed.value
        XCTAssertTrue(model.items.isEmpty)
        XCTAssertEqual(model.scope, .feed(2))
    }
    func testLateScopeAndPaginationResponsesAreIgnored() async throws {
        let stub = Stub()
        let model = ReaderModel(client: stub)
        let initial = Task { await model.reload() }
        await stub.waitForCalls(1)
        let switchScope = Task { await model.select(.feed(2)) }
        await stub.waitForCalls(2)
        await stub.finish(1, .success(try page([20], cursor: "feed-next")))
        await switchScope.value
        await stub.finish(0, .success(try page([1])))
        await initial.value
        XCTAssertEqual(model.items.map(\.id), [20])
        let more = Task { await model.loadMore() }
        await stub.waitForCalls(3)
        let nextScope = Task { await model.select(.tag(1)) }
        await stub.waitForCalls(4)
        XCTAssertTrue(model.isLoading)
        XCTAssertFalse(model.isLoadingMore)
        await stub.finish(3, .success(try page([30])))
        await nextScope.value
        await stub.finish(2, .success(try page([21])))
        await more.value
        XCTAssertFalse(model.isLoading)
        XCTAssertFalse(model.isLoadingMore)
        XCTAssertEqual(model.scope, .tag(1))
        XCTAssertEqual(model.items.map(\.id), [30])
    }
    func testNextAtLastItemLoadsThenSelectsAndRetriesFailure() async throws {
        let stub = Stub()
        let model = ReaderModel(client: stub)
        let initial = Task { await model.reload() }
        await stub.waitForCalls(1)
        await stub.finish(0, .success(try page([1], cursor: "more")))
        await initial.value
        let first = Task { await model.selectNext() }
        await stub.waitForCalls(2)
        await stub.finish(1, .failure(.rateLimited))
        await first.value
        XCTAssertFalse(model.isLoading)
        XCTAssertFalse(model.isLoadingMore)
        XCTAssertEqual(model.selectedID, 1)
        XCTAssertEqual(model.items.map(\.id), [1])
        let next = Task { await model.selectNext() }
        await stub.waitForCalls(3)
        XCTAssertFalse(model.isLoading)
        XCTAssertTrue(model.isLoadingMore)
        await stub.finish(2, .success(try page([1, 2])))
        await next.value
        XCTAssertEqual(model.items.map(\.id), [1, 2])
        XCTAssertEqual(model.selectedID, 2)
        XCTAssertNil(model.lastError)
    }
    func testNextWaitsForPrefetchAlreadyInFlight() async throws {
        let stub = Stub()
        let model = ReaderModel(client: stub)
        let initial = Task { await model.reload() }
        await stub.waitForCalls(1)
        await stub.finish(0, .success(try page([1], cursor: "more")))
        await initial.value
        let select = Task { await model.selectArticle(1) }
        await stub.waitForCalls(2)
        let next = Task { await model.selectNext() }
        await Task.yield()
        await stub.finish(1, .success(try page([2])))
        await select.value
        await next.value
        XCTAssertEqual(model.selectedID, 2)
        let count = await stub.calls.count
        XCTAssertEqual(count, 2)
    }
}

private func snakeDecoder() -> JSONDecoder {
    let decoder = JSONDecoder()
    decoder.keyDecodingStrategy = .convertFromSnakeCase
    return decoder
}
