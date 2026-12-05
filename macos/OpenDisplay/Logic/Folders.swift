import Foundation

/// The app's folder, moved from where an earlier version kept it (the app was called
/// Open Display).
enum Folders {
    /// The folder to keep files in, moving them first from `old`. Moves the whole folder when
    /// the new one doesn't exist yet; otherwise moves over what the new one lacks. If the move
    /// fails, the old folder is used as it is, and the next start tries again.
    static func use(_ folder: URL, movingFrom old: URL) -> URL {
        let fm = FileManager.default
        guard fm.fileExists(atPath: old.path) else { return folder }
        guard fm.fileExists(atPath: folder.path) else {
            do {
                try fm.createDirectory(at: folder.deletingLastPathComponent(), withIntermediateDirectories: true)
                try fm.moveItem(at: old, to: folder)
                return folder
            } catch {
                return old
            }
        }
        for item in (try? fm.contentsOfDirectory(atPath: old.path)) ?? [] {
            let target = folder.appendingPathComponent(item)
            if !fm.fileExists(atPath: target.path) { try? fm.moveItem(at: old.appendingPathComponent(item), to: target) }
        }
        if (try? fm.contentsOfDirectory(atPath: old.path))?.isEmpty == true { try? fm.removeItem(at: old) }
        return folder
    }
}
