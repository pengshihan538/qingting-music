import Foundation

func require(_ condition: Bool, _ message: String) throws {
    if !condition { throw MusicError(message) }
}

func requireRejected(_ message: String, _ work: () throws -> Void) throws {
    do { try work() }
    catch { return }
    throw MusicError(message)
}

func checkPlaylists(_ store: Warehouse, _ library: [Song], _ original: Song, _ directory: URL) throws -> UUID {
    let liked = Playlist.liked.id
    let second = library.first { $0.id != original.id }!
    let empty = try store.readPlaylists()
    var book = empty
    let run = try book.create("  跑步 Mix  ", songs: [original, original])
    try require(book.playlist(run)?.name == "跑步 Mix", "Whitespace in playlist name")
    for name in ["", "  ", "全部音乐", "我喜欢的音乐", "跑步 MIX", String(repeating: "音", count: 41)] {
        try requireRejected("Accepted invalid or duplicate name") { try book.create(name) }
    }
    try requireRejected("Deleted favorites") { try book.delete(liked) }
    try requireRejected("Renamed favorites") { try book.rename(liked, to: "收藏") }
    try book.rename(run, to: "夜跑")
    try require(try book.add([original, second, second], to: run) == 1, "Repeated playlist entry")
    try book.add([original], to: liked)
    try book.move(second, by: -1, in: run, library: library)
    try book.move(second, by: -1, in: run, library: library)
    try require(book.songs(run, in: library).map(\.id) == [second.id, original.id], "Reorder failed")
    try book.move(second, by: 1, in: run, library: library)
    var copy = book
    copy.remove([original], from: run)
    try require(copy.songs(run, in: library).map(\.id) == [second.id], "Remove from playlist failed")
    try copy.delete(run)
    try require(copy.playlist(run) == nil && copy.songs(liked, in: library).count == 1, "Another list changed")
    copy.remove([original])
    try require(copy.songs(liked, in: library).isEmpty, "Removed library entry is still liked")

    try store.savePlaylists(book, replacing: empty)
    try requireRejected("Overwrote a newer playlist edit") { try store.savePlaylists(copy, replacing: empty) }
    let saved = try store.readPlaylists()
    try require(saved == book, "Playlist order or name was lost on restart")
    var scanned = original
    scanned.id = UUID()
    try require(saved.songs(run, in: [scanned]).map(\.id) == [scanned.id], "Lost rescanned MP3")
    scanned.sourceHash = second.sourceHash
    try require(saved.songs(run, in: [scanned]).isEmpty, "Mistook a different recording for a missing song")
    let files = try fm.contentsOfDirectory(atPath: store.folder.path)
    try require(Set(files) == Set(library.map(\.name)), "Playlist edited the MP3 directory")
    for song in library { try require(try digest(store.url(song)) == song.outputHash, "MP3 was modified") }
    let other = Warehouse(folder: directory.appendingPathComponent("新仓库/音乐仓库"), encoder: store.encoder)
    try other.create()
    try require(try other.readPlaylists() == empty, "Shared playlists across warehouses")
    let invalid = Data("unreadable".utf8)
    try invalid.write(to: other.playlistIndex)
    try requireRejected("Overwrote unreadable playlist index") { try other.savePlaylists(book, replacing: empty) }
    try require(try Data(contentsOf: other.playlistIndex) == invalid, "Damaged index was not preserved")
    print("Playlist validation, ordered references, favorites, isolation and persistence passed.")
    return run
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
        guard let copy = original.original else { throw MusicError("Missing original backup") }
        try require(try digest(store.originalURL(copy)) == original.sourceHash, "Original copy changed")
        let matched = try store.matchOriginals(library, fill: false) { _, _ in }
        try require(matched.allSatisfy { $0.original?.gain == 0 }, "Backup matching failed")
        let verified = try encoder.probe(store.url(original))
        try require(verified.codec == "mp3" && verified.gain == 24 && verified.rate == 320, "MP3 tags or codec do not match")
        let attenuation = try rms(first, encoder: encoder) - rms(store.url(original), encoder: encoder)
        try require(abs(attenuation - 24) < 0.8, "Measured attenuation was \(attenuation) dB")
        try require(try encoder.probe(store.url(library[0])).coverIndex != nil, "Embedded artwork lost")
        let recoveredLibrary = try store.read()
        try require(recoveredLibrary.count == 2 && recoveredLibrary.allSatisfy { $0.gain == 24 }, "Warehouse index restoration failed")
        let runID = try checkPlaylists(store, recoveredLibrary, original, directory)
        let lists = try store.readPlaylists()
        let playlist = lists.songs(runID, in: recoveredLibrary)
        try require(playlist.count == 2 && playlist.first?.id == original.id, "Playlist order changed on reload")

        let volume = directory.appendingPathComponent("模拟播放器")
        try fm.createDirectory(at: volume, withIntermediateDirectories: false)
        let disk = Disk(root: volume, uuid: "generated-test", node: "disk0", title: "模拟播放器", readOnly: false)
        let tx = DeviceTransfer(disk: disk, state: directory.appendingPathComponent("state"), checkOverride: { _ in })
        let firstPlan = try tx.plan(.add, wanted: playlist, selection: [], warehouse: store, library: library)
        try require(!firstPlan.offerOrderChoice, "All-new songs should not prompt for order")
        try require(firstPlan.writes.map(\.id) == playlist.map(\.id), "New writes ignored playlist order")
        var steps: [Double] = []
        let firstRun = try tx.commit(firstPlan, warehouse: store, library: &library, gain: 24, rate: 320, keepDeviceLevel: true) { value, _ in
            steps.append(value)
        }
        try require(steps.first == 0 && steps == steps.sorted() && (steps.last ?? 0) > 0, "Expected ordered transfer progress")
        try require(firstRun.written == 2, "Import did not copy both songs")
        let sameOrder = try tx.plan(.add, wanted: playlist, selection: [], warehouse: store, library: library)
        try require(!sameOrder.offerOrderChoice && !sameOrder.hasWork, "Repeated sync should not prompt")
        let reversed = Array(playlist.reversed())
        let reorder = try tx.plan(.add, wanted: reversed, selection: [], warehouse: store, library: library)
        try require(reorder.offerOrderChoice && !reorder.hasWork, "Same songs in a new order should allow a rewrite")
        try require(reorder.ordered.writes.map(\.id) == reversed.map(\.id) && reorder.ordered.retire.count == 2,
                    "Strict sync must rewrite existing songs in list order")
        let sorted = try tx.commit(reorder.ordered, warehouse: store, library: &library, gain: 24, rate: 320, keepDeviceLevel: true)
        try require(sorted.written == 2 && sorted.removed == 0, "Strict import changed deletion scope")
        let after = try tx.plan(.replace, wanted: reversed, selection: [], warehouse: store, library: library)
        try require(!after.offerOrderChoice && !after.hasWork, "Strict sequence did not persist")
        tx.clearIndex()
        let unknown = try tx.plan(.replace, wanted: reversed, selection: [], warehouse: store, library: library)
        try require(unknown.offerOrderChoice && !unknown.hasWork, "Unknown write order should allow a choice")
        let liked = lists.songs(Playlist.liked.id, in: library)
        let repeated = try tx.plan(.add, wanted: liked, selection: [], warehouse: store, library: library)
        try require(repeated.kept == 1 && !repeated.hasWork, "Importing favorites rewrites or removes other tracks")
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
        try require(removed.removed == 1, "Delete did not report the selected file")
        try require(!fm.fileExists(atPath: remote.path), "Deleted file remains on disk")

        try store.recode(original, songs: &library, gain: 30, rate: 320)
        let updated = library.first { $0.id == original.id }!
        try require(lists.songs(runID, in: library).first?.outputHash == updated.outputHash, "Recode lost membership")
        let update = try tx.plan(.add, wanted: [updated], selection: [], warehouse: store, library: library)
        try require(update.writes.count == 1 && update.receive.isEmpty, "Known older version was not recognized")
        let receivedUpdate = try tx.commit(update, warehouse: store, library: &library, gain: 30, rate: 320, keepDeviceLevel: true)
        try require(receivedUpdate.written == 1, "Re-encoded MP3 was not synchronized")
        let latestHash = try digest(volume.appendingPathComponent(updated.name))
        try require(latestHash == updated.outputHash, "Device checksum does not match the warehouse")
        var copyOnly = updated
        copyOnly.source = nil
        try store.recode(copyOnly, songs: &library, gain: 33, rate: 320)
        let adjusted = library.first { $0.id == updated.id }!
        try require(adjusted.gain == 33 && adjusted.includes(updated.outputHash), "Warehouse-only adjustment failed")
        try require(try digest(volume.appendingPathComponent(updated.name)) == latestHash, "Warehouse edit modified the device")

        let unsafe = try tx.plan(.delete, wanted: [], selection: [mediaKey(updated.name)], warehouse: store, library: library)
        try fm.removeItem(at: store.url(updated))
        var blocked = false
        do {
            _ = try tx.commit(unsafe, warehouse: store, library: &library, gain: 24, rate: 320, keepDeviceLevel: true)
        } catch {
            blocked = true
        }
        try require(blocked && regularFile(volume.appendingPathComponent(updated.name)), "Unsafe deletion removed the only copy")
        print("MP3 codec and attenuation tags, embedded artwork, library restore, incremental sync, receive, verified deletion and missing-copy protection passed.")
    }
}
