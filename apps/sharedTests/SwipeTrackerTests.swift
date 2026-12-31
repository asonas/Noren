import XCTest

final class SwipeTrackerTests: XCTestCase {
    func testEverySequence() {
        func check(_ events: [Int]) {
            var tracker = SwipeTracker()
            var history: [Int] = []
            var fired = false
            for event in events {
                if event < 2 { history = []; fired = false }
                history.append(event)
                var x = 0, y = 0
                var active = false, ended = false
                var answers: [Bool] = []
                for step in history {
                    switch step {
                    case 0: active = true
                    case 1, 7: active = false
                    case 2 where active && !ended: x += 30
                    case 3 where active && !ended: x += 60
                    case 4 where active && !ended: x -= 30
                    case 5 where active && !ended: y += 40
                    case 6: ended = true
                    case 8: answers.append(true)
                    case 9: answers.append(false)
                    default: break
                    }
                }
                let expected = !fired && active && ended && !answers.isEmpty && answers.allSatisfy { $0 } && x >= 60 && x > abs(y) * 2
                let actual: Bool
                switch event {
                case 0, 1: tracker.begin(following: event == 0); actual = false
                case 2: tracker.move(by: CGSize(width: 30, height: 0)); actual = false
                case 3: tracker.move(by: CGSize(width: 60, height: 0)); actual = false
                case 4: tracker.move(by: CGSize(width: -30, height: 0)); actual = false
                case 5: tracker.move(by: CGSize(width: 0, height: 40)); actual = false
                case 6: actual = tracker.end()
                case 7: tracker.cancel(); actual = false
                default: actual = tracker.answer(unused: event == 8)
                }
                XCTAssertEqual(actual, expected, "\(events): \(history)")
                fired = fired || actual
            }
        }
        func visit(_ sequence: [Int]) {
            check(sequence)
            if sequence.count < 5 { for event in 0..<10 { visit(sequence + [event]) } }
        }
        visit([])
    }

    func testBoundaries() {
        for (x, y, expected) in [(59.0, 0.0, false), (60, 0, true), (60, 30, false)] {
            var tracker = SwipeTracker()
            tracker.begin(following: true)
            tracker.move(by: CGSize(width: x, height: y))
            XCTAssertFalse(tracker.answer(unused: true))
            XCTAssertEqual(tracker.end(), expected)
            XCTAssertFalse(tracker.end())
        }
    }
}
