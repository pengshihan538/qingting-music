import Foundation
import Darwin

func storageIOError(_ error: Error) -> Bool {
    let underlying = error as NSError
    if underlying.domain == NSPOSIXErrorDomain,
       [EIO, ENXIO, ENODEV, EROFS].contains(Int32(clamping: underlying.code)) { return true }
    if let cause = underlying.userInfo[NSUnderlyingErrorKey] as? Error {
        return storageIOError(cause)
    }
    return false
}

struct Disk: Identifiable, Equatable {
    let root: URL
    let uuid: String
    let node: String
    let title: String
    let readOnly: Bool
    var id: String { uuid.isEmpty ? "\(node)|\(root.path)" : uuid }

    static let diskutil = URL(fileURLWithPath: "/usr/sbin/diskutil")

    static func inspect(_ root: URL) throws -> Disk {
        let data = try runTool(diskutil, ["info", "-plist", root.path])
        guard let disk = try PropertyListSerialization.propertyList(from: data, options: [], format: nil) as? [String: Any],
              let mounted = disk["MountPoint"] as? String,
              URL(fileURLWithPath: mounted).standardizedFileURL.path == root.standardizedFileURL.path,
              disk["Internal"] as? Bool == false, let node = disk["DeviceIdentifier"] as? String,
              node.range(of: #"^disk[0-9]+(s[0-9]+)*$"#, options: .regularExpression) != nil else {
            throw MusicError("设备已断开或不是可用的外接存储。")
        }
        return Disk(root: root, uuid: disk["VolumeUUID"] as? String ?? "",
                    node: node, title: disk["VolumeName"] as? String ?? root.lastPathComponent,
                    readOnly: (disk["ReadOnlyVolume"] as? Bool ?? false) || (disk["ReadOnlyMedia"] as? Bool ?? false))
    }

    static func available(excluding: [URL]) -> [Disk] {
        let volumes = fm.mountedVolumeURLs(includingResourceValuesForKeys: [.volumeIsInternalKey, .volumeIsLocalKey],
                                           options: [.skipHiddenVolumes]) ?? []
        let candidates = volumes.compactMap { volume -> Disk? in
            guard volume.pathComponents.dropLast().last == "Volumes",
                  let props = try? volume.resourceValues(forKeys: [.volumeIsInternalKey, .volumeIsLocalKey]),
                  props.volumeIsInternal == false, props.volumeIsLocal == true,
                  !excluding.contains(where: { within($0, volume) }) else { return nil }
            return try? inspect(volume)
        }
        let count = Dictionary(grouping: candidates, by: \.id)
        return candidates.filter { count[$0.id]?.count == 1 }
    }

    func check(write: Bool = false) throws {
        let live = try Disk.inspect(root)
        guard live.node == node && live.id == id else { throw MusicError("连接的设备已改变，请刷新设备列表。") }
        if write && live.readOnly { throw MusicError("设备以只读方式挂载，可收回歌曲。") }
    }

    func verify() throws {
        try check()
        try runTool(Self.diskutil, ["verifyVolume", "/dev/" + node])
        try check()
    }

    func eject() throws {
        try check()
        try runTool(Self.diskutil, ["eject", "/dev/" + node])
        if (try? Disk.inspect(root))?.id == id {
            throw MusicError("设备仍处于连接状态，请等系统确认后再拔线。")
        }
    }
}

struct DeviceSong: Identifiable {
    let url: URL
    var name: String { url.lastPathComponent }
    var id: String { mediaKey(name) }
}

enum TransferKind {
    case add, replace, receive, delete
    var title: String {
        switch self {
        case .add: return "导入所选"
        case .replace: return "全部替换"
        case .receive: return "收回仓库"
        case .delete: return "删除所选"
        }
    }
}

struct VerifiedDeviceSong {
    let file: DeviceSong
    let checksum: String
}

struct TransferPlan: Identifiable {
    let id = UUID()
    let kind: TransferKind
    let disk: Disk
    var writes: [Song] = []
    var retire: [VerifiedDeviceSong] = []
    var receive: [VerifiedDeviceSong] = []
    var kept = 0
    var names: Set<String> = []
    var hasWork: Bool { !writes.isEmpty || !retire.isEmpty || !receive.isEmpty }
    var offerOrderChoice = false
    var wanted: [Song] = []
    var retained: [VerifiedDeviceSong] = []
    var bytes: [UUID: Int64] = [:]

    var ordered: TransferPlan {
        guard offerOrderChoice else { return self }
        var next = self
        next.retire += retained
        next.writes = wanted
        next.kept = 0
        next.offerOrderChoice = false
        return next
    }

    func volume(_ songs: [Song]) -> String {
        guard !songs.isEmpty else { return "无需写入" }
        let total = songs.reduce(Int64(0)) { $0 + (bytes[$1.id] ?? 0) }
        return "写入 \(songs.count) 首 · " + ByteCountFormatter.string(fromByteCount: total, countStyle: .file)
    }
}

struct TransferReceipt {
    var written = 0
    var removed = 0
    var received = 0
}

private struct WriteRecord: Codable {
    let diskID: String
    let partName: String
}

private struct Verification: Codable, Equatable {
    let size: Int
    let modified: Date
    let created: Date
    var checksum: String = ""
    var writeOrder: Int64?

    init?(_ url: URL) {
        guard let props = try? url.resourceValues(forKeys: [.fileSizeKey, .contentModificationDateKey, .creationDateKey]),
              let size = props.fileSize, let modified = props.contentModificationDate,
              let created = props.creationDate else { return nil }
        self.size = size
        self.modified = modified
        self.created = created
    }

    func matches(_ other: Verification) -> Bool {
        size == other.size && modified == other.modified && created == other.created
    }
}

struct DeviceTransfer {
    let disk: Disk
    let state: URL
    var checkOverride: ((Bool) throws -> Void)? = nil

    private func check(write: Bool = false) throws {
        if let checkOverride { try checkOverride(write) } else { try disk.check(write: write) }
    }

    private var index: URL { journal.deletingPathExtension().appendingPathExtension("verified.json") }
    private func readIndex() -> [String: Verification] {
        (try? JSONDecoder().decode([String: Verification].self, from: Data(contentsOf: index))) ?? [:]
    }
    private func saveIndex(_ verified: [String: Verification]) {
        try? fm.createDirectory(at: state, withIntermediateDirectories: true)
        if let data = try? JSONEncoder().encode(verified) { try? data.write(to: index, options: .atomic) }
    }
    func clearIndex() { try? fm.removeItem(at: index) }

    func list() throws -> [DeviceSong] {
        try check()
        return try fm.contentsOfDirectory(at: disk.root, includingPropertiesForKeys: [.isRegularFileKey],
                                          options: [.skipsHiddenFiles])
            .filter { supportedAudio.contains($0.pathExtension.lowercased()) && regularFile($0) }
            .map { DeviceSong(url: $0) }.sorted { $0.name.localizedStandardCompare($1.name) == .orderedAscending }
    }

    func plan(_ kind: TransferKind, wanted: [Song], selection: Set<String>, warehouse: Warehouse,
              library: [Song], progress: (Double, String) -> Void = { _, _ in }) throws -> TransferPlan {
        try check(write: kind != .receive)
        let current = try list()
        let groups = Dictionary(grouping: current, by: \.id)
        guard !groups.values.contains(where: { $0.count > 1 }) else {
            throw MusicError("设备上有仅大小写不同的同名歌曲，请先整理文件名。")
        }
        let wantedByName = Dictionary(grouping: wanted, by: { mediaKey($0.name) })
        guard !wantedByName.values.contains(where: { $0.count > 1 }) else {
            throw MusicError("仓库所选歌曲有同名文件，请先整理文件名。")
        }
        var result = TransferPlan(kind: kind, disk: disk)
        result.names = Set(current.map(\.id))
        var verified = readIndex().filter { result.names.contains($0.key) }
        var toWrite = wanted
        let targets = current.filter { file in
            kind == .replace || (kind == .add && wantedByName[file.id] != nil) ||
                ((kind == .delete || kind == .receive) && selection.contains(file.id))
        }
        for (index, file) in targets.enumerated() {
            progress(Double(index) / Double(targets.count), "核对 \(index + 1) / \(targets.count)    \(file.name)")
            let desired = wantedByName[file.id]?.first
            var facts = Verification(file.url)
            let checksum: String
            if let loaded = verified[file.id], let facts, loaded.matches(facts), !loaded.checksum.isEmpty {
                checksum = loaded.checksum
            } else {
                checksum = try digest(file.url)
                facts?.checksum = checksum
                verified[file.id] = facts
            }
            let remote = VerifiedDeviceSong(file: file, checksum: checksum)
            if remote.checksum == desired?.outputHash {
                result.kept += 1
                result.retained.append(remote)
                toWrite.removeAll { $0.id == desired?.id }
                continue
            }
            if kind == .delete || (kind == .replace && desired == nil) { result.retire.append(remote) }
            if try warehouse.stored(remote.checksum, library) == nil { result.receive.append(remote) }
            if desired != nil { result.retire.append(remote) }
        }
        saveIndex(verified)
        result.writes = toWrite
        result.wanted = wanted
        if (kind == .add || kind == .replace) && wanted.count > 1 && result.kept > 0 {
            // Retained songs play before new writes. Unknown order is never inferred from filenames.
            let keptNames = Set(result.retained.map { $0.file.id })
            var previous: Int64 = 0
            for song in wanted.prefix(result.kept) {
                let key = mediaKey(song.name)
                let order = verified[key]?.writeOrder ?? 0
                if !keptNames.contains(key) || (result.kept > 1 && order <= previous) {
                    result.offerOrderChoice = true
                    break
                }
                previous = order
            }
            if result.offerOrderChoice {
                for song in wanted {
                    let size = try warehouse.url(song).resourceValues(forKeys: [.fileSizeKey]).fileSize
                    result.bytes[song.id] = Int64(size ?? 0)
                }
            }
        }
        return result
    }

    private var journal: URL {
        let key = Data(disk.id.utf8).base64EncodedString().replacingOccurrences(of: "/", with: "_")
        return state.appendingPathComponent("transfer-\(key).json")
    }

    func recover() throws {
        guard regularFile(journal) else { return }
        try check(write: true)
        let record = try JSONDecoder().decode(WriteRecord.self, from: Data(contentsOf: journal))
        guard record.diskID == disk.id,
              record.partName.range(of: #"^\.qingting-[0-9A-F-]{36}\.part$"#, options: .regularExpression) != nil else {
            throw MusicError("中断的传输记录无法识别。")
        }
        let file = disk.root.appendingPathComponent(record.partName)
        if regularFile(file) { try fm.removeItem(at: file) }
        try fm.removeItem(at: journal)
    }

    func commit(_ plan: TransferPlan, warehouse: Warehouse, library: inout [Song], gain: Int,
                rate: Int, keepDeviceLevel: Bool,
                progress: (Double, String) -> Void = { _, _ in }) throws -> TransferReceipt {
        guard plan.disk == disk else { throw MusicError("设备已改变，请重新核对。") }
        try check(write: plan.kind != .receive)
        if plan.kind == .replace {
            guard Set(try list().map(\.id)) == plan.names else { throw MusicError("设备列表已改变，请重新核对。") }
        }
        var receipt = TransferReceipt()
        let replaced = Set(plan.writes.map { mediaKey($0.name) })
        let removals = plan.retire.filter { !replaced.contains($0.file.id) }
        // Use separate weights for local checks, device reads and verified writes.
        let units = plan.receive.count * 4 + plan.writes.count * 6 + plan.retire.count * 2 + removals.count * 2
        var done = 0
        func step(_ label: String, _ cost: Int) {
            progress(Double(done) / Double(max(units, 1)), label)
            done += cost
        }
        for item in plan.receive {
            step("收回    \(item.file.name)", 4)
            try check()
            guard try digest(item.file.url) == item.checksum else { throw MusicError("设备歌曲已改变，请重新核对。") }
            if try warehouse.add(item.file.url, songs: &library, gain: gain, rate: rate,
                                 fromDevice: true, keepDeviceLevel: keepDeviceLevel) {
                receipt.received += 1
            }
        }
        guard plan.kind != .receive else { return receipt }
        try recover()
        for song in plan.writes {
            step("核对仓库    \(song.name)", 1)
            guard try digest(warehouse.url(song)) == song.outputHash else { throw MusicError("仓库歌曲已改变，请重新核对。") }
        }
        for item in plan.retire {
            step("核对原文件    \(item.file.name)", 2)
            try check()
            guard try digest(item.file.url) == item.checksum,
                  try warehouse.stored(item.checksum, library) != nil else {
                throw MusicError("已停止操作。设备歌曲或仓库副本发生变化，请重新核对。")
            }
        }
        try fm.createDirectory(at: state, withIntermediateDirectories: true)
        var verified = readIndex()
        var sequence = verified.values.compactMap(\.writeOrder).max() ?? 0
        let oldByName = Dictionary(uniqueKeysWithValues: plan.retire.map { ($0.file.id, $0) })
        for song in plan.writes {
            step("写入 \(receipt.written + 1) / \(plan.writes.count)    \(song.name)", 3)
            try check(write: true)
            let newURL = disk.root.appendingPathComponent(song.name)
            let old = oldByName[mediaKey(song.name)]
            let destination = old?.file.url ?? newURL
            let partName = ".qingting-\(UUID().uuidString).part"
            let part = disk.root.appendingPathComponent(partName)
            let record = WriteRecord(diskID: disk.id, partName: partName)
            try JSONEncoder().encode(record).write(to: journal, options: .atomic)
            do {
                try fm.copyItem(at: warehouse.url(song), to: part)
                // copyItem preserves the source dates. The player needs device write times.
                let now = Date()
                try fm.setAttributes([.creationDate: now, .modificationDate: now], ofItemAtPath: part.path)
                try syncFile(part)
                step("校验写入    \(song.name)", 2)
                guard try digest(part) == song.outputHash else { throw MusicError("设备写入校验失败。") }
                try check(write: true)
                if let old {
                    guard try digest(destination) == old.checksum,
                          try warehouse.stored(old.checksum, library) != nil else {
                        throw MusicError("设备原文件或仓库副本已改变，已停止覆盖。")
                    }
                    try check(write: true)
                    try moveOver(part, destination)
                } else {
                    try fm.moveItem(at: part, to: destination)
                }
                try fm.removeItem(at: journal)
                var facts = Verification(URL(fileURLWithPath: destination.path))
                facts?.checksum = song.outputHash
                sequence += 1
                facts?.writeOrder = sequence
                verified[mediaKey(song.name)] = facts
                saveIndex(verified)
                receipt.written += 1
            } catch {
                try? recover()
                throw error
            }
        }
        for item in removals {
            step("整理曲目    \(item.file.name)", 2)
            try check(write: true)
            guard try digest(item.file.url) == item.checksum,
                  try warehouse.stored(item.checksum, library) != nil else {
                throw MusicError("设备歌曲或仓库副本已改变，已停止删除。")
            }
            try check(write: true)
            try fm.removeItem(at: item.file.url)
            verified.removeValue(forKey: item.file.id)
            receipt.removed += 1
        }
        saveIndex(verified)
        try check()
        return receipt
    }
}
