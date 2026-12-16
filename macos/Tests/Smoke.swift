import Foundation

func require(_ condition: Bool, _ message: String) throws {
    if !condition { throw MusicError(message) }
}

func rms(_ file: URL, encoder: Encoder) throws -> Double {
    let data = try runTool(encoder.ffmpeg, ["-hide_banner", "-nostdin", "-v", "error", "-i", file.path,
         "-af", "astats=metadata=1:reset=0,ametadata=print:key=lavfi.astats.Overall.RMS_level:file=-",
         "-f", "null", "-"])
    let prefix = "lavfi.astats.Overall.RMS_level="
    let levels = String(decoding: data, as: UTF8.self).split(separator: "\n")
        .filter { $0.hasPrefix(prefix) }.compactMap { Double($0.dropFirst(prefix.count)) }
    guard let level = levels.last, level.isFinite else { throw MusicError("Could not measure test signal RMS.") }
    return level
}

func tone(_ url: URL, frequency: Double) throws {
    let sampleRate: UInt32 = 44_100
    let count = Int(sampleRate) * 2
    let payloadBytes = UInt32(count * 2)
    var data = Data()
    func number<T: FixedWidthInteger>(_ value: T) {
        var littleEndian = value.littleEndian
        withUnsafeBytes(of: &littleEndian) { data.append(contentsOf: $0) }
    }
    data.append(contentsOf: "RIFF".utf8)
    number(36 + payloadBytes)
    data.append(contentsOf: "WAVEfmt ".utf8)
    number(UInt32(16))
    number(UInt16(1))
    number(UInt16(1))
    number(sampleRate)
    number(sampleRate * 2)
    number(UInt16(2))
    number(UInt16(16))
    data.append(contentsOf: "data".utf8)
    number(payloadBytes)
    for sample in 0..<count {
        number(Int16(4000 * sin(2 * Double.pi * frequency * Double(sample) / Double(sampleRate))))
    }
    try data.write(to: url, options: .atomic)
}

@main
struct Smoke {
    static func main() throws {
        guard CommandLine.arguments.count == 3 else { throw MusicError("Pass the codec directory and test image.") }
        let encoder = Encoder(folder: URL(fileURLWithPath: CommandLine.arguments[1]))
        let directory = fm.temporaryDirectory.appendingPathComponent("qingting-test-\(UUID().uuidString)")
        defer { try? fm.removeItem(at: directory) }
        try fm.createDirectory(at: directory, withIntermediateDirectories: false)
        let first = directory.appendingPathComponent("生成测试音.wav")
        let second = directory.appendingPathComponent("第二段测试音.wav")
        try tone(first, frequency: 440)
        try tone(second, frequency: 660)
        let image = URL(fileURLWithPath: CommandLine.arguments[2])
        let covered = directory.appendingPathComponent("有封面的测试音.mp3")
        try runTool(encoder.ffmpeg, ["-hide_banner", "-v", "error", "-i", first.path, "-i", image.path,
                                    "-map", "0:a", "-map", "1:v", "-c:a", "libmp3lame", "-c:v", "copy",
                                    "-disposition:v", "attached_pic", covered.path])

        let store = Warehouse(folder: directory.appendingPathComponent("仓库/音乐仓库"), encoder: encoder)
        var library: [Song] = []
        try require(try store.add(first, songs: &library, gain: 24, rate: 320), "Source import failed")
        try require(try !store.add(first, songs: &library, gain: 24, rate: 320), "Duplicate import")
        try require(try store.add(covered, songs: &library, gain: 24, rate: 320), "Cover import failed")
        let original = library.first { $0.source == first.path }!
        let verified = try encoder.probe(store.url(original))
        try require(verified.codec == "mp3" && verified.gain == 24 && verified.rate == 320, "MP3 tags or codec do not match")
        let attenuation = try rms(first, encoder: encoder) - rms(store.url(original), encoder: encoder)
        try require(abs(attenuation - 24) < 0.8, "Measured attenuation was \(attenuation) dB")
        let coverProbe = try runTool(encoder.ffprobe, ["-v", "error", "-select_streams", "v:disp:attached_pic",
            "-show_entries", "stream=codec_name", "-of", "default=nw=1", store.url(library[0]).path])
        try require(String(decoding: coverProbe, as: UTF8.self).contains("mjpeg"), "Embedded artwork lost")
        let recoveredLibrary = try store.read()
        try require(recoveredLibrary.count == 2 && recoveredLibrary.allSatisfy { $0.gain == 24 }, "Warehouse index restoration failed")

        let volume = directory.appendingPathComponent("模拟播放器")
        try fm.createDirectory(at: volume, withIntermediateDirectories: false)
        let disk = Disk(root: volume, uuid: "generated-test", node: "disk0", title: "模拟播放器", readOnly: false)
        let tx = DeviceTransfer(disk: disk, state: directory.appendingPathComponent("state"), checkOverride: { _ in })
        let firstPlan = try tx.plan(.add, wanted: library, selection: [], warehouse: store, library: library)
        let firstRun = try tx.commit(firstPlan, warehouse: store, library: &library, gain: 24, rate: 320, keepDeviceLevel: true)
        try require(firstRun.written == 2, "Import did not copy both songs")
        try require(try !tx.plan(.replace, wanted: library, selection: [], warehouse: store, library: library).hasWork,
                    "Repeated sync requires an unnecessary copy")

        let remote = volume.appendingPathComponent("新曲.wav")
        try fm.copyItem(at: second, to: remote)
        let select: Set<String> = [mediaKey(remote.lastPathComponent)]
        let receive = try tx.plan(.receive, wanted: [], selection: select, warehouse: store, library: library)
        let returned = try tx.commit(receive, warehouse: store, library: &library, gain: 24, rate: 320, keepDeviceLevel: false)
        try require(returned.received == 1 && regularFile(remote), "Receive altered the device")
        let deletion = try tx.plan(.delete, wanted: [], selection: select, warehouse: store, library: library)
        try require(deletion.receive.isEmpty, "An original already received needs another copy")
        let removed = try tx.commit(deletion, warehouse: store, library: &library, gain: 24, rate: 320, keepDeviceLevel: true)
        try require(removed.removed == 1 && !regularFile(remote), "Delete did not remove the selected file")

        try store.recode(original, songs: &library, gain: 30, rate: 320)
        let updated = library.first { $0.id == original.id }!
        let update = try tx.plan(.add, wanted: [updated], selection: [], warehouse: store, library: library)
        try require(update.writes.count == 1 && update.receive.isEmpty, "Known older version was not recognized")
        let receivedUpdate = try tx.commit(update, warehouse: store, library: &library, gain: 30, rate: 320, keepDeviceLevel: true)
        try require(receivedUpdate.written == 1, "Re-encoded MP3 was not synchronized")
        let latestHash = try digest(volume.appendingPathComponent(updated.name))
        try require(latestHash == updated.outputHash, "Device checksum does not match the warehouse")

        let unsafe = try tx.plan(.delete, wanted: [], selection: [mediaKey(updated.name)], warehouse: store, library: library)
        try fm.removeItem(at: store.url(updated))
        do {
            _ = try tx.commit(unsafe, warehouse: store, library: &library, gain: 24, rate: 320, keepDeviceLevel: true)
            throw MusicError("A missing warehouse copy did not stop deletion")
        } catch {
            try require(regularFile(volume.appendingPathComponent(updated.name)), "Unsafe deletion removed the only copy")
        }
        print("MP3 codec and attenuation tags, embedded artwork, library restore, incremental sync, receive, verified deletion and missing-copy protection passed.")
    }
}
