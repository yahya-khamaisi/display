import XCTest
@testable import OpenDisplayLogic

final class FoldersTests: XCTestCase {
    private var root: URL!
    private var old: URL { root.appendingPathComponent("Open Display") }
    private var new: URL { root.appendingPathComponent("Display") }
    private let fm = FileManager.default

    override func setUpWithError() throws {
        root = fm.temporaryDirectory.appendingPathComponent(UUID().uuidString)
        try fm.createDirectory(at: root, withIntermediateDirectories: true)
    }

    override func tearDownWithError() throws {
        try? fm.removeItem(at: root)
    }

    private func write(_ text: String, _ folder: URL, _ name: String) throws {
        try fm.createDirectory(at: folder, withIntermediateDirectories: true)
        try text.write(to: folder.appendingPathComponent(name), atomically: true, encoding: .utf8)
    }

    private func read(_ folder: URL, _ name: String) -> String? {
        try? String(contentsOf: folder.appendingPathComponent(name), encoding: .utf8)
    }

    func testMovesTheOldFolder() throws {
        try write("saved", old, "config.json")
        XCTAssertEqual(Folders.use(new, movingFrom: old).path, new.path)
        XCTAssertEqual(read(new, "config.json"), "saved")
        XCTAssertFalse(fm.fileExists(atPath: old.path))
    }

    func testNothingToMove() {
        XCTAssertEqual(Folders.use(new, movingFrom: old).path, new.path)
        XCTAssertFalse(fm.fileExists(atPath: new.path), "the folder is made when something is saved")
    }

    func testTheNewFolderKeepsItsFilesAndGetsTheRest() throws {
        try write("old", old, "config.json")
        try write("log", old, "log.txt")
        try write("new", new, "config.json")
        XCTAssertEqual(Folders.use(new, movingFrom: old).path, new.path)
        XCTAssertEqual(read(new, "config.json"), "new")
        XCTAssertEqual(read(new, "log.txt"), "log")
        XCTAssertEqual(read(old, "config.json"), "old", "what the new folder already has stays behind")
    }

    func testAnEmptiedOldFolderIsRemoved() throws {
        try write("log", old, "log.txt")
        try write("new", new, "config.json")
        _ = Folders.use(new, movingFrom: old)
        XCTAssertEqual(read(new, "log.txt"), "log")
        XCTAssertFalse(fm.fileExists(atPath: old.path))
    }
}
