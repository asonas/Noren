import XCTest
import KonpeitoAPI
import ReaderCore

private func page(_ ids: [Int], cursor: String? = nil) throws -> ItemPage {
    let items = ids.map { "{\"id\":\($0),\"feed_id\":1,\"title\":\"article\",\"url\":null,\"published_at\":1}" }.joined(separator: ",")
    let next = cursor.map { ",\"next_cursor\":\"\($0)\"" } ?? ""
    return try snakeDecoder().decode(ItemPage.self, from: Data("{\"items\":[\(items)]\(next)}".utf8))
}
private actor Stub: KonpeitoReading {
    struct Call: Sendable { let scope: ItemScope; let cursor: String?; let order: KonpeitoAPI.SortOrder; let limit: Int }
    var calls: [Call] = []
    var pending: [Int: CheckedContinuation<ItemPage, any Error>] = [:]
    func bootstrap() async throws -> Bootstrap {
        try snakeDecoder().decode(Bootstrap.self, from: Data(#"{"feeds":[{"id":1,"title":"feed","site_url":null,"unread_count":60,"tags":[{"id":1},{"id":2}]}],"tags":[{"id":2,"name":"second"},{"id":1,"name":"first"}],"unread_count":60,"settings":{"default_sort":"asc"}}"#.utf8))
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
