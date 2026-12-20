import Foundation
import CryptoKit
import Darwin

struct MusicError: LocalizedError {
    let message: String
    init(_ message: String) { self.message = message }
    var errorDescription: String? { message }
}

let fm = FileManager.default
let supportedAudio = Set("mp3 flac wav aiff aif m4a aac ogg opus wma alac ape wv caf amr ac3 mp2 mka av3a dsf dff spx tta tak ra m4b".split(separator: " ").map(String.init))
let supportedVideo = Set("mp4 mov mkv avi webm mpg mpeg m4v flv ts mts m2ts 3gp".split(separator: " ").map(String.init))

func mediaKey(_ name: String) -> String {
    name.precomposedStringWithCanonicalMapping.lowercased()
}

func within(_ item: URL, _ directory: URL) -> Bool {
    let path = item.resolvingSymlinksInPath().standardizedFileURL.pathComponents
    let base = directory.resolvingSymlinksInPath().standardizedFileURL.pathComponents
    return path.count >= base.count && zip(path, base).allSatisfy { mediaKey($0.0) == mediaKey($0.1) }
}

func regularFile(_ url: URL) -> Bool {
    var info = stat()
    return lstat(url.path, &info) == 0 && (info.st_mode & mode_t(S_IFMT)) == mode_t(S_IFREG)
}

func digest(_ url: URL) throws -> String {
    guard regularFile(url) else { throw MusicError("找不到可读取的文件 \(url.lastPathComponent)") }
    let fd = try FileHandle(forReadingFrom: url)
    defer { try? fd.close() }
    var hash = SHA256()
    while let data = try fd.read(upToCount: 1_048_576), !data.isEmpty {
        hash.update(data: data)
    }
    return hash.finalize().map { String(format: "%02x", $0) }.joined()
}

func syncFile(_ url: URL) throws {
    let fd = try FileHandle(forWritingTo: url)
    defer { try? fd.close() }
    try fd.synchronize()
}

func moveOver(_ from: URL, _ to: URL) throws {
    if rename(from.path, to.path) != 0 {
        throw NSError(domain: NSPOSIXErrorDomain, code: Int(errno))
    }
}

@discardableResult
func runTool(_ tool: URL, _ arguments: [String]) throws -> Data {
    let tmp = fm.temporaryDirectory.appendingPathComponent("qingting-\(UUID().uuidString)", isDirectory: true)
    try fm.createDirectory(at: tmp, withIntermediateDirectories: false)
    defer { try? fm.removeItem(at: tmp) }
    let stdoutURL = tmp.appendingPathComponent("out")
    let stderrURL = tmp.appendingPathComponent("err")
    guard fm.createFile(atPath: stdoutURL.path, contents: nil),
          fm.createFile(atPath: stderrURL.path, contents: nil) else { throw MusicError("无法创建转换日志。") }
    let stdout = try FileHandle(forWritingTo: stdoutURL)
    let stderr = try FileHandle(forWritingTo: stderrURL)
    defer { try? stdout.close(); try? stderr.close() }
    let process = Process()
    process.executableURL = tool
    process.arguments = arguments
    process.standardInput = FileHandle.nullDevice
    process.standardOutput = stdout
    process.standardError = stderr
    try process.run()
    process.waitUntilExit()
    if process.terminationStatus != 0 {
        let error = String(decoding: try Data(contentsOf: stderrURL), as: UTF8.self)
        let output = String(decoding: try Data(contentsOf: stdoutURL), as: UTF8.self)
        let detail = (error.isEmpty ? output : error).trimmingCharacters(in: .whitespacesAndNewlines)
        throw MusicError(detail.isEmpty ? "操作失败，退出码 \(process.terminationStatus)。" : String(detail.suffix(600)))
    }
    return try Data(contentsOf: stdoutURL)
}

struct MediaInfo {
    let seconds: Double
    let rate: Int
    let gain: Int?
    let codec: String
    let channels: Int
    let coverIndex: Int?
}

struct Encoder {
    var folder: URL
    static var bundled: Encoder {
        Encoder(folder: Bundle.main.resourceURL!.appendingPathComponent("Codec", isDirectory: true))
    }
    var ffmpeg: URL { folder.appendingPathComponent("ffmpeg") }
    var ffprobe: URL { folder.appendingPathComponent("ffprobe") }

    func probe(_ input: URL) throws -> MediaInfo {
        let result = try runTool(ffprobe, ["-v", "error", "-show_streams",
                                           "-show_format", "-of", "json", input.path])
        guard let json = try JSONSerialization.jsonObject(with: result) as? [String: Any],
              let streams = json["streams"] as? [[String: Any]],
              let stream = streams.first(where: { $0["codec_type"] as? String == "audio" }),
              let codec = stream["codec_name"] as? String else { throw MusicError("文件没有可处理的音轨。") }
        let coverIndex = streams.first { candidate in
            candidate["codec_type"] as? String == "video" &&
                (candidate["disposition"] as? [String: Int])?["attached_pic"] == 1
        }?["index"] as? Int
        let format = json["format"] as? [String: Any] ?? [:]
        let tags = format["tags"] as? [String: String] ?? [:]
        let gain = tags.first(where: { $0.key.caseInsensitiveCompare("QT_ATTENUATION_DB") == .orderedSame })
            .flatMap { Int($0.value) }.flatMap { (0...48).contains($0) ? $0 : nil }
        let seconds = Double(format["duration"] as? String ?? stream["duration"] as? String ?? "") ?? 0
        let bits = Int(stream["bit_rate"] as? String ?? "0") ?? 0
        return MediaInfo(seconds: seconds.isFinite ? seconds : 0, rate: bits / 1000, gain: gain,
                         codec: codec, channels: stream["channels"] as? Int ?? 2, coverIndex: coverIndex)
    }

    func convert(_ input: URL, to output: URL, gain: Int, rate: Int, knownGain: Int? = nil) throws -> MediaInfo {
        guard (0...48).contains(gain) && [128, 192, 256, 320].contains(rate) else {
            throw MusicError("请选择有效的降幅和码率。")
        }
        let before = try probe(input)
        let baseline = before.gain ?? knownGain ?? 0
        guard gain >= baseline else { throw MusicError("这首歌已降低 \(baseline) dB。要减小降幅，请添加未处理的原曲。") }
        var command = ["-hide_banner", "-nostdin", "-v", "error", "-n", "-i", input.path, "-map", "0:a:0"]
        if let cover = before.coverIndex {
            command += ["-map", "0:\(cover)", "-c:v", "mjpeg",
                        "-vf", "scale=500:500:force_original_aspect_ratio=decrease", "-disposition:v", "attached_pic"]
        }
        command += ["-ar", "44100", "-c:a", "libmp3lame", "-b:a", "\(rate)k",
                       "-af", "volume=-\(gain - baseline)dB", "-id3v2_version", "3",
                       "-metadata", "QT_ATTENUATION_DB=\(gain)", "-metadata", "replaygain_track_gain=",
                       "-metadata", "replaygain_track_peak=", "-metadata", "replaygain_album_gain=",
                       "-metadata", "replaygain_album_peak=", "-metadata", "R128_TRACK_GAIN=",
                       "-metadata", "R128_ALBUM_GAIN=", "-f", "mp3"]
        if before.channels > 2 { command += ["-ac", "2"] }
        command.append(output.path)
        try runTool(ffmpeg, command)
        try runTool(ffmpeg, ["-nostdin", "-v", "error", "-xerror", "-i", output.path, "-map", "0:a:0", "-f", "null", "-"])
        let after = try probe(output)
        guard after.codec == "mp3", after.gain == gain, after.seconds > 0,
              before.coverIndex == nil || after.coverIndex != nil,
              before.seconds <= 0 || abs(after.seconds - before.seconds) <= max(1.5, before.seconds * 0.02) else {
            throw MusicError("生成的 MP3 校验失败。")
        }
        return after
    }
}

struct OriginalCopy: Codable {
    var name: String
    let hash: String
    let gain: Int
}

struct Song: Codable, Identifiable {
    var id = UUID()
    var name: String
    var source: String?
    var sourceHash: String
    var outputHash: String
    var olderHashes: [String] = []
    var gain: Int?
    var rate: Int
    var seconds: Double
    var original: OriginalCopy? = nil
    var title: String { (name as NSString).deletingPathExtension }
    func includes(_ hash: String) -> Bool {
        hash == outputHash || olderHashes.contains(hash)
    }
}

struct Warehouse {
    var folder: URL
    var encoder: Encoder
    var index: URL {
        folder.deletingLastPathComponent().appendingPathComponent("轻听.仓库备份.json")
    }
    var backup: URL { index.appendingPathExtension("bak") }
    func url(_ song: Song) -> URL { folder.appendingPathComponent(song.name) }

    var originals: URL { folder.deletingLastPathComponent().appendingPathComponent("原曲备份库", isDirectory: true) }
    func originalURL(_ copy: OriginalCopy) -> URL {
        let parent = copy.gain == 0 ? originals : originals.appendingPathComponent("已降幅副本", isDirectory: true)
        return parent.appendingPathComponent((copy.name as NSString).lastPathComponent)
    }

    func preserve(_ input: URL, hash: String, gain: Int) throws -> OriginalCopy {
        var copy = OriginalCopy(name: input.lastPathComponent, hash: hash, gain: gain)
        var target = originalURL(copy)
        let parent = target.deletingLastPathComponent()
        try fm.createDirectory(at: parent, withIntermediateDirectories: true)
        if regularFile(target) {
            if try digest(target) == hash { return copy }
            let stem = input.deletingPathExtension().lastPathComponent.prefix(50)
            copy.name = "\(stem) [\(hash.prefix(8))].\(input.pathExtension)"
            target = originalURL(copy)
            if regularFile(target), try digest(target) == hash { return copy }
        }
        let part = parent.appendingPathComponent(".qingting-\(UUID().uuidString).part")
        defer { try? fm.removeItem(at: part) }
        try fm.copyItem(at: input, to: part)
        guard try digest(part) == hash else { throw MusicError("备份校验失败，已停止更新。") }
        try fm.moveItem(at: part, to: target)
        return copy
    }

    func verifiedCopy(_ song: Song, previous: Int) throws -> OriginalCopy {
        if let copy = song.original, regularFile(originalURL(copy)) {
            guard try digest(originalURL(copy)) == copy.hash else { throw MusicError("原曲备份已改变，请重新关联。") }
            return copy
        }
        if let path = song.source, regularFile(URL(fileURLWithPath: path)) {
            let source = URL(fileURLWithPath: path)
            guard try digest(source) == song.sourceHash else { throw MusicError("原曲已改变，请重新关联。") }
            let baseline = try encoder.probe(source).gain ?? 0
            return try preserve(source, hash: song.sourceHash, gain: baseline)
        }
        guard song.original == nil else { throw MusicError("原曲备份已移动，请先重新匹配。") }
        return try preserve(url(song), hash: song.outputHash, gain: previous)
    }

    func matchOriginals(_ library: [Song], fill: Bool, progress: (Double, String) -> Void) throws -> [Song] {
        try fm.createDirectory(at: originals, withIntermediateDirectories: true)
        let files = try fm.contentsOfDirectory(at: originals, includingPropertiesForKeys: nil, options: [.skipsHiddenFiles])
            .filter { regularFile($0) && (supportedAudio.contains($0.pathExtension.lowercased()) || supportedVideo.contains($0.pathExtension.lowercased())) }
        var found: [String: URL] = [:]
        let total = Double(max(1, files.count + library.count))
        for (n, file) in files.enumerated() {
            progress(Double(n) / total, file.lastPathComponent)
            found[try digest(file)] = file
        }
        var next = library
        for (i, song) in library.enumerated() {
            progress(Double(files.count + i) / total, song.title)
            if let copy = song.original, copy.gain == 0, let file = found[copy.hash] {
                next[i].original?.name = file.lastPathComponent
                continue
            }
            let hashes = [song.sourceHash] + song.olderHashes
            if let hash = hashes.first(where: { found[$0] != nil }), let file = found[hash],
               !(hash == song.outputHash && (song.gain ?? 0) > 0), (try encoder.probe(file).gain ?? 0) == 0 {
                next[i].original = OriginalCopy(name: file.lastPathComponent, hash: hash, gain: 0)
            } else if fill, let path = song.source, regularFile(URL(fileURLWithPath: path)) {
                next[i].original = try verifiedCopy(song, previous: song.gain ?? 0)
            }
        }
        try save(next)
        return next
    }

    func create() throws {
        try fm.createDirectory(at: folder, withIntermediateDirectories: true)
    }

    func read() throws -> [Song] {
        try create()
        let files = try fm.contentsOfDirectory(at: folder, includingPropertiesForKeys: [.isRegularFileKey],
                                               options: [.skipsHiddenFiles])
        let audio = files.filter { $0.pathExtension.lowercased() == "mp3" && regularFile($0) }
        let decoder = JSONDecoder()
        let old = [index, backup].compactMap { try? decoder.decode([Song].self, from: Data(contentsOf: $0)) }.first ?? []
        let lookup = Dictionary(grouping: old, by: { mediaKey($0.name) })
        return try audio.sorted { $0.lastPathComponent.localizedStandardCompare($1.lastPathComponent) == .orderedAscending }.map { file in
            let hash = try digest(file)
            if var song = lookup[mediaKey(file.lastPathComponent)]?.first(where: { $0.outputHash == hash }) {
                song.name = file.lastPathComponent
                return song
            }
            let info = try? encoder.probe(file)
            return Song(name: file.lastPathComponent, source: nil, sourceHash: hash, outputHash: hash,
                        gain: info?.gain, rate: info?.rate ?? 0, seconds: info?.seconds ?? 0)
        }
    }

    func save(_ songs: [Song]) throws {
        let encoder = JSONEncoder()
        encoder.outputFormatting = [.prettyPrinted, .sortedKeys]
        if let old = try? Data(contentsOf: index), (try? JSONDecoder().decode([Song].self, from: old)) != nil {
            try old.write(to: backup, options: .atomic)
        }
        try encoder.encode(songs).write(to: index, options: .atomic)
    }

    func stored(_ hash: String, _ songs: [Song]) throws -> Song? {
        for song in songs where song.includes(hash) {
            if regularFile(url(song)), try digest(url(song)) == song.outputHash { return song }
        }
        return nil
    }

    private func uniqueName(_ input: URL, _ songs: [Song]) -> String {
        let stem = String(input.deletingPathExtension().lastPathComponent.prefix(60))
        let reserved = Set(songs.map { mediaKey($0.name) })
        var name = stem + ".mp3"
        var number = 2
        while reserved.contains(mediaKey(name)) || fm.fileExists(atPath: folder.appendingPathComponent(name).path) {
            name = "\(stem) (\(number)).mp3"
            number += 1
        }
        return name
    }

    func add(_ input: URL, songs: inout [Song], gain: Int, rate: Int, fromDevice: Bool = false,
             keepDeviceLevel: Bool = true) throws -> Bool {
        try create()
        let hash = try digest(input)
        if try stored(hash, songs) != nil { return false }
        if !fromDevice, let existing = songs.first(where: { $0.sourceHash == hash || $0.original?.hash == hash }),
           regularFile(url(existing)), try digest(url(existing)) == existing.outputHash { return false }
        let info = try encoder.probe(input)
        let name = uniqueName(input, songs)
        let destination = folder.appendingPathComponent(name)
        let temporary = folder.appendingPathComponent(".qingting-\(UUID().uuidString).part")
        defer { try? fm.removeItem(at: temporary) }
        let result: MediaInfo
        if fromDevice && info.codec == "mp3" && (info.gain != nil || keepDeviceLevel) {
            try fm.copyItem(at: input, to: temporary)
            guard try digest(temporary) == hash else { throw MusicError("复制过程中设备歌曲已发生变化。") }
            result = info
        } else {
            result = try encoder.convert(input, to: temporary, gain: fromDevice && keepDeviceLevel ? (info.gain ?? 0) : max(gain, info.gain ?? 0), rate: rate)
            guard try digest(input) == hash else { throw MusicError("转换过程中原文件已发生变化。") }
        }
        let newHash = try digest(temporary)
        try syncFile(temporary)
        let unconfirmed = fromDevice && keepDeviceLevel && info.codec == "mp3" && info.gain == nil
        let copy: OriginalCopy?
        if unconfirmed { copy = nil }
        else { copy = try preserve(input, hash: hash, gain: info.gain ?? 0) }
        try fm.moveItem(at: temporary, to: destination)
        songs.insert(Song(name: name, source: fromDevice ? nil : input.path, sourceHash: hash,
                          outputHash: newHash, olderHashes: fromDevice && hash != newHash ? [hash] : [],
                          gain: result.gain, rate: result.rate, seconds: result.seconds, original: copy), at: 0)
        try save(songs)
        return true
    }

    func recode(_ song: Song, songs: inout [Song], gain: Int, rate: Int, prior: Int? = nil) throws {
        let output = url(song)
        guard let previous = song.gain ?? prior, (0...48).contains(previous) else {
            throw MusicError("无法确认「\(song.title)」以前的降幅。请添加可确认音量的原曲。")
        }
        guard let index = songs.firstIndex(where: { $0.id == song.id }),
              try digest(output) == song.outputHash else { throw MusicError("仓库副本已改变，请刷新。") }
        if gain == previous && rate == song.rate {
            if song.gain == nil {
                guard try encoder.probe(output).codec == "mp3" else { throw MusicError("未找到 MP3 音轨。") }
                songs[index].original = try verifiedCopy(song, previous: previous)
                songs[index].gain = previous
                try save(songs)
            }
            return
        }
        let copy = try verifiedCopy(song, previous: previous)
        let source = originalURL(copy)
        let temporary = folder.appendingPathComponent(".qingting-\(UUID().uuidString).part")
        defer { try? fm.removeItem(at: temporary) }
        let info = try encoder.convert(source, to: temporary, gain: gain, rate: rate,
                                       knownGain: copy.gain)
        let hash = try digest(temporary)
        try syncFile(temporary)
        guard try digest(output) == song.outputHash else { throw MusicError("仓库副本已改变，已停止更新。") }
        try moveOver(temporary, output)
        if hash != song.outputHash && !songs[index].olderHashes.contains(song.outputHash) {
            songs[index].olderHashes.append(song.outputHash)
        }
        songs[index].outputHash = hash
        songs[index].original = copy
        songs[index].gain = info.gain
        songs[index].rate = info.rate
        songs[index].seconds = info.seconds
        try save(songs)
    }
}
