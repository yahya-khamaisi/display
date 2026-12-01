import CoreGraphics
import Foundation
import IOKit

/// Brightness on macOS.
///
/// - The built-in display goes through DisplayServices, the framework behind the brightness keys.
/// - Monitors go through DDC/CI: the monitor's own backlight setting (VCP code 0x10), sent over
///   the display cable's I²C channel with IOAVService (Apple silicon).
///
/// Both are private and looked up at run time, so a missing symbol turns brightness off
/// instead of stopping the app. A display with neither has no Brightness slider.
enum Brightness {
    private static func symbol<T>(_ name: String, in path: String? = nil, as type: T.Type) -> T? {
        let handle = path.map { dlopen($0, RTLD_LAZY) } ?? UnsafeMutableRawPointer(bitPattern: -2)   // RTLD_DEFAULT
        guard let sym = dlsym(handle, name) else { return nil }
        return unsafeBitCast(sym, to: type)
    }

    // MARK: Built-in display

    private static let displayServices = "/System/Library/PrivateFrameworks/DisplayServices.framework/DisplayServices"
    private typealias CanChange = @convention(c) (CGDirectDisplayID) -> Bool
    private typealias Get = @convention(c) (CGDirectDisplayID, UnsafeMutablePointer<Float>) -> Int32
    private typealias Set = @convention(c) (CGDirectDisplayID, Float) -> Int32
    private static let canChange = symbol("DisplayServicesCanChangeBrightness", in: displayServices, as: CanChange.self)
    private static let get = symbol("DisplayServicesGetBrightness", in: displayServices, as: Get.self)
    private static let set = symbol("DisplayServicesSetBrightness", in: displayServices, as: Set.self)

    static func builtInSupported(_ id: CGDirectDisplayID) -> Bool { canChange?(id) ?? false }

    static func builtIn(_ id: CGDirectDisplayID) -> Double? {
        var value: Float = 0
        guard let get, get(id, &value) == 0 else { return nil }
        return Double(value)
    }

    static func setBuiltIn(_ id: CGDirectDisplayID, _ value: Double) {
        _ = set?(id, Float(max(0, min(1, value))))
    }

    // MARK: Software dimming

    /// The gamma tables ColorSync set, captured before dimming, so dimming scales them.
    private static var originals: [CGDirectDisplayID: (r: [CGGammaValue], g: [CGGammaValue], b: [CGGammaValue])] = [:]

    /// The darkest software dimming goes at 0%, so the screen never goes black.
    static let softwareFloor = 0.15

    /// Dims a display's picture in software (its gamma table), for monitors that don't take
    /// brightness over DDC. It can only make the picture darker, and macOS undoes it when
    /// Open Display quits.
    static func dim(_ id: CGDirectDisplayID, _ level: Double) {
        if originals[id] == nil {
            let capacity = CGDisplayGammaTableCapacity(id)
            guard capacity > 0 else { return }
            var r = [CGGammaValue](repeating: 0, count: Int(capacity)), g = r, b = r
            var count: UInt32 = 0
            guard CGGetDisplayTransferByTable(id, capacity, &r, &g, &b, &count) == .success, count > 0 else { return }
            originals[id] = (Array(r.prefix(Int(count))), Array(g.prefix(Int(count))), Array(b.prefix(Int(count))))
        }
        guard let o = originals[id] else { return }
        let f = CGGammaValue(softwareFloor + (1 - softwareFloor) * max(0, min(1, level)))
        let r = o.r.map { $0 * f }, g = o.g.map { $0 * f }, b = o.b.map { $0 * f }
        CGSetDisplayTransferByTable(id, UInt32(r.count), r, g, b)
    }

    /// Puts every display's gamma back to ColorSync's and forgets the captured tables.
    /// Profile changes reset gamma, so dimming is applied again after this.
    static func restoreSoftware() {
        CGDisplayRestoreColorSyncSettings()
        originals.removeAll()
    }

    // MARK: IOAVService

    typealias AVService = CFTypeRef
    private typealias AVCreate = @convention(c) (CFAllocator?, io_service_t) -> Unmanaged<CFTypeRef>?
    private typealias AVI2C = @convention(c) (CFTypeRef, UInt32, UInt32, UnsafeMutableRawPointer, UInt32) -> IOReturn
    private static let avCreate = symbol("IOAVServiceCreateWithService", as: AVCreate.self)
    private static let avRead = symbol("IOAVServiceReadI2C", as: AVI2C.self)
    private static let avWrite = symbol("IOAVServiceWriteI2C", as: AVI2C.self)

    fileprivate static func i2c(_ write: Bool, _ service: AVService, _ data: inout [UInt8]) -> Bool {
        guard let call = write ? avWrite : avRead else { return false }
        let count = UInt32(data.count)
        // The monitor answers at I²C address 0x37; 0x51 is the host's address as the first byte.
        return data.withUnsafeMutableBytes { call(service, 0x37, 0x51, $0.baseAddress!, count) } == KERN_SUCCESS
    }

    /// The DDC channel of each connected monitor, by display id.
    static func channels(for displays: [Display]) -> [CGDirectDisplayID: DDCChannel] {
        guard avCreate != nil else { return [:] }
        var found: [(channel: DDCChannel, vendor: UInt32, product: UInt32, serial: UInt32)] = []
        var iterator = io_iterator_t()
        let root = IORegistryGetRootEntry(kIOMainPortDefault)
        guard IORegistryEntryCreateIterator(root, kIOServicePlane, IOOptionBits(kIORegistryIterateRecursively), &iterator) == KERN_SUCCESS else { return [:] }
        defer { IOObjectRelease(iterator) }

        // Each external framebuffer lists the monitor it drives, and the DCPAVServiceProxy
        // that follows it in the registry is that monitor's I²C channel.
        var attributes: [String: Any]?
        while case let entry = IOIteratorNext(iterator), entry != 0 {
            defer { IOObjectRelease(entry) }
            var nameBuffer = [CChar](repeating: 0, count: 128)
            IORegistryEntryGetName(entry, &nameBuffer)
            let name = String(cString: nameBuffer)
            if name.hasPrefix("AppleCLCD2") || name.hasPrefix("IOMobileFramebufferShim") {
                if let attrs = IORegistryEntryCreateCFProperty(entry, "DisplayAttributes" as CFString, kCFAllocatorDefault, 0)?
                    .takeRetainedValue() as? [String: Any] {
                    attributes = attrs["ProductAttributes"] as? [String: Any]
                }
            } else if name == "DCPAVServiceProxy" {
                let location = IORegistryEntryCreateCFProperty(entry, "Location" as CFString, kCFAllocatorDefault, 0)?
                    .takeRetainedValue() as? String
                guard location == "External", let service = avCreate?(kCFAllocatorDefault, entry)?.takeRetainedValue() else { continue }
                found.append((DDCChannel(service: service),
                              (attributes?["LegacyManufacturerID"] as? NSNumber)?.uint32Value ?? 0,
                              (attributes?["ProductID"] as? NSNumber)?.uint32Value ?? 0,
                              (attributes?["SerialNumber"] as? NSNumber)?.uint32Value ?? 0))
                attributes = nil
            }
        }

        var result: [CGDirectDisplayID: DDCChannel] = [:]
        let monitors = displays.filter { !$0.isBuiltin }
        for d in monitors {
            let vendor = CGDisplayVendorNumber(d.id), product = CGDisplayModelNumber(d.id), serial = CGDisplaySerialNumber(d.id)
            if let i = found.firstIndex(where: { $0.vendor == vendor && $0.product == product
                && ($0.serial == 0 || serial == 0 || $0.serial == serial) }) {
                result[d.id] = found.remove(at: i).channel
            }
        }
        // One monitor and one channel left over: they belong together.
        let unmatched = monitors.filter { result[$0.id] == nil }
        if unmatched.count == 1, found.count == 1 { result[unmatched[0].id] = found[0].channel }
        return result
    }
}

/// One monitor's DDC/CI channel. All I/O runs on one serial queue, because monitors
/// drop requests that overlap.
final class DDCChannel: @unchecked Sendable {
    private let service: Brightness.AVService
    private static let queue = DispatchQueue(label: "opendisplay.ddc", qos: .userInitiated)
    private static let brightnessCode: UInt8 = 0x10

    /// The monitor's own maximum for brightness, learned from the first read.
    private(set) var maximum = 100
    private let lock = NSLock()
    private var pendingWrite: Int?

    init(service: Brightness.AVService) { self.service = service }

    /// Sends a DDC/CI message: length byte, then the body, then a checksum. The checksum
    /// seed differs for reads and writes, as MonitorControl and Lucent found it must.
    private func send(_ body: [UInt8], seed: UInt8) -> Bool {
        var packet = [UInt8(0x80 | body.count)] + body
        packet.append(packet.reduce(seed, ^))
        var ok = false
        for _ in 0..<2 {   // many monitors drop the first write
            usleep(10_000)
            ok = Brightness.i2c(true, service, &packet) || ok
        }
        return ok
    }

    /// Reads brightness as 0...1, waiting for the monitor (tens of milliseconds).
    func readNow() -> Double? {
        for _ in 0..<3 {
            guard send([0x01, Self.brightnessCode], seed: 0x6E) else { continue }   // Get VCP Feature
            usleep(50_000)
            var reply = [UInt8](repeating: 0, count: 11)
            guard Brightness.i2c(false, service, &reply),
                  reply[2] == 0x02, reply[3] == 0x00, reply[4] == Self.brightnessCode,
                  reply[0..<10].reduce(0x50, ^) == reply[10] else { continue }
            let max = Int(reply[6]) << 8 | Int(reply[7])
            let value = Int(reply[8]) << 8 | Int(reply[9])
            lock.lock()
            maximum = max == 0 ? 100 : max
            let result = Double(min(value, maximum)) / Double(maximum)
            lock.unlock()
            return result
        }
        return nil
    }

    /// Reads brightness on the DDC queue and reports it on the main thread.
    func read(_ done: @escaping @MainActor (Double?) -> Void) {
        Self.queue.async { [self] in
            let value = readNow()
            DispatchQueue.main.async { MainActor.assumeIsolated { done(value) } }
        }
    }

    /// Sets brightness (0...1). While a slider drags, only the latest value is sent.
    func write(_ value: Double) {
        lock.lock()
        let level = Int((max(0, min(1, value)) * Double(maximum)).rounded())
        let scheduled = pendingWrite != nil
        pendingWrite = level
        lock.unlock()
        guard !scheduled else { return }
        Self.queue.async { [self] in
            lock.lock()
            let latest = pendingWrite
            pendingWrite = nil
            lock.unlock()
            if let latest {   // Set VCP Feature
                _ = send([0x03, Self.brightnessCode, UInt8(latest >> 8), UInt8(latest & 0xFF)], seed: 0x6E ^ 0x51)
            }
        }
    }
}
