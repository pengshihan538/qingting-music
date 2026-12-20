import SwiftUI
import AppKit
import AVFoundation
import Combine
import UniformTypeIdentifiers
import Darwin

private enum ViewAlert: Identifiable {
    case error(String)
    case done(String, Disk)
    var id: Int {
        switch self {
        case .error: return 0
        case .done: return 1
        }
    }
}

private struct UpdateResult {
    var songs: [Song]
    var status: String
    var errors: [String] = []
}

@MainActor
private final class MusicModel: ObservableObject {
    @Published var library: [Song] = []
    @Published var deviceSongs: [DeviceSong] = []
    @Published var disks: [Disk] = []
    @Published var diskID = ""
    @Published var checkedLibrary: Set<UUID> = []
    @Published private(set) var book = PlaylistBook()
    @Published private(set) var playlistID: UUID?
    @Published var pickingSongs = false
    @Published var librarySearch = "" {
        didSet { trimSelection() }
    }
    @Published var checkedDevice: Set<String> = []
    @Published var busy = false
    @Published var wait: WaitInfo?
    @Published var compact = false
    @Published var status = "准备就绪"
    @Published var plan: TransferPlan?
    @Published private(set) var pendingPlaylist: String?
    @Published var alert: ViewAlert?
    @Published private(set) var playing: Song?
    @Published private(set) var upcoming: ArraySlice<Song> = []
    @Published var gain: Int
    @Published var rate: Int
    @Published var sourceFolder: URL?
    @Published var warehouse: Warehouse
    @Published var diskNeedsCheck = false

    let state: URL
    private let settings = UserDefaults.standard
    private var player: AVPlayer?
    private var started = false
    private var blockedDisks: Set<String> = []

    init() {
        let defaults = UserDefaults.standard
        let music = fm.urls(for: .musicDirectory, in: .userDomainMask).first ?? fm.homeDirectoryForCurrentUser
        let storage = fm.urls(for: .applicationSupportDirectory, in: .userDomainMask).first
            ?? fm.homeDirectoryForCurrentUser.appendingPathComponent("Library/Application Support")
        state = storage.appendingPathComponent("QingTing", isDirectory: true)
        let saved = defaults.string(forKey: "warehouse")
        let directory = saved.map { URL(fileURLWithPath: $0, isDirectory: true) } ??
            music.appendingPathComponent("轻听/音乐仓库", isDirectory: true)
        warehouse = Warehouse(folder: directory, encoder: .bundled)
        gain = min(48, max(0, defaults.object(forKey: "gain") == nil ? 24 : defaults.integer(forKey: "gain")))
        let savedRate = defaults.integer(forKey: "rate")
        rate = [128, 192, 256, 320].contains(savedRate) ? savedRate : 320
        sourceFolder = defaults.string(forKey: "sourceFolder").map { URL(fileURLWithPath: $0, isDirectory: true) }
        blockedDisks = Set(defaults.stringArray(forKey: "volumesNeedingCheck") ?? [])
    }

    var disk: Disk? { disks.first { $0.id == diskID } }
    var writable: Bool { disk?.readOnly == false && !diskNeedsCheck }

    var playlist: Playlist? { book.playlist(playlistID) }
    var collection: [Song] { book.songs(playlistID, in: library) }
    var visibleLibrary: [Song] {
        collection.filter { librarySearch.isEmpty || $0.title.localizedCaseInsensitiveContains(librarySearch) }
    }
    var selectedSongs: [Song] { visibleLibrary.filter { checkedLibrary.contains($0.id) } }

    private func trimSelection() {
        checkedLibrary.formIntersection(Set(visibleLibrary.map(\.id)))
    }

    func selectPlaylist(_ id: UUID?) {
        checkedLibrary.removeAll()
        playlistID = id
        librarySearch = ""
    }

    private func reloadPlaylists() {
        do { book = try warehouse.readPlaylists() }
        catch {
            book = PlaylistBook()
            alert = .error(error.localizedDescription)
        }
        if playlistID != nil && playlist == nil { selectPlaylist(nil) }
        trimSelection()
    }

    @discardableResult
    private func editBook(_ edit: (inout PlaylistBook) throws -> String) -> Bool {
        guard !busy else { return false }
        do {
            var copy = book
            let message = try edit(&copy)
            try warehouse.savePlaylists(copy, replacing: book)
            book = copy
            trimSelection()
            status = message
            return true
        } catch {
            alert = .error(error.localizedDescription)
            return false
        }
    }

    func namePlaylist(_ original: Playlist? = nil, songs: [Song] = []) {
        let prompt = NSAlert()
        prompt.messageText = original == nil ? "新建歌单" : "重命名歌单"
        prompt.informativeText = songs.isEmpty ? "请输入歌单名称，最多 40 个字符。" : "创建后将加入所选的 \(songs.count) 首歌曲。"
        let field = NSTextField(frame: NSRect(x: 0, y: 0, width: 290, height: 25))
        field.placeholderString = "歌单名称"
        field.stringValue = original?.name ?? ""
        prompt.accessoryView = field
        prompt.window.initialFirstResponder = field
        prompt.addButton(withTitle: original == nil ? "创建" : "保存")
        prompt.addButton(withTitle: "取消")
        guard prompt.runModal() == .alertFirstButtonReturn else { return }
        if let original {
            editBook { book in
                try book.rename(original.id, to: field.stringValue)
                return "已更新歌单名称"
            }
        } else {
            var newID: UUID?
            let created = editBook { book in
                newID = try book.create(field.stringValue, songs: songs)
                return "已创建歌单，共 \(songs.count) 首"
            }
            if created {
                selectPlaylist(newID)
                pickingSongs = songs.isEmpty && !library.isEmpty
            }
        }
    }

    func deletePlaylist(_ list: Playlist) {
        let prompt = NSAlert()
        prompt.messageText = "删除歌单「\(list.name)」？"
        prompt.informativeText = "仓库、其他歌单和设备中的歌曲都会保留。"
        prompt.addButton(withTitle: "取消")
        prompt.addButton(withTitle: "删除歌单")
        guard prompt.runModal() == .alertSecondButtonReturn else { return }
        let deleted = editBook { book in
            try book.delete(list.id)
            return "已删除歌单，仓库歌曲已保留"
        }
        if deleted { selectPlaylist(nil) }
    }

    func add(_ songs: [Song], to list: Playlist) {
        let added = editBook { book in
            let count = try book.add(songs, to: list.id)
            if count == 0 { return "所选歌曲都已在「\(list.name)」中" }
            return "已加入「\(list.name)」\(count) 首，重复歌曲已跳过"
        }
        if added && playlistID == list.id { librarySearch = "" }
    }

    func remove(_ songs: [Song], from list: Playlist) {
        editBook { book in
            book.remove(songs, from: list.id)
            return "已从「\(list.name)」移出 \(songs.count) 首，仓库歌曲已保留"
        }
    }

    func move(_ song: Song, by step: Int, in list: Playlist) {
        editBook { book in
            try book.move(song, by: step, in: list.id, library: library)
            return "已更新「\(list.name)」的播放顺序"
        }
    }

    func firstOpen() {
        guard !started else { return }
        started = true
        let current = warehouse
        perform("正在读取仓库…", work: { try current.read() }) { songs in
            self.library = songs
            self.reloadPlaylists()
            self.status = "音乐仓库 \(songs.count) 首"
            self.refreshDisks()
        }
    }

    nonisolated private func report(_ fraction: Double, _ detail: String) {
        DispatchQueue.main.async { self.wait?.update(fraction, detail) }
    }

    private func perform<Value>(_ message: String, tracked: Bool = false, work: @escaping () throws -> Value,
                                completion: @escaping (Value) -> Void,
                                failed: ((Error) -> Void)? = nil) {
        guard !busy else { return }
        busy = true
        compact = false
        wait = tracked ? WaitInfo(title: message) : nil
        status = message
        DispatchQueue.global(qos: .userInitiated).async {
            let result = Result { try work() }
            DispatchQueue.main.async {
                self.wait = nil
                self.busy = false
                switch result {
                case .success(let value): completion(value)
                case .failure(let error):
                    if let failed { failed(error) }
                    else {
                        self.status = "操作未完成"
                        self.alert = .error(error.localizedDescription)
                    }
                }
            }
        }
    }

    func saveAudioSettings() {
        settings.set(gain, forKey: "gain")
        settings.set(rate, forKey: "rate")
    }

    private func folderPicker(_ start: URL?, message: String) -> URL? {
        let panel = NSOpenPanel()
        panel.canChooseDirectories = true
        panel.canChooseFiles = false
        panel.canCreateDirectories = true
        panel.message = message
        panel.directoryURL = start
        return panel.runModal() == .OK ? panel.url : nil
    }

    func selectSourceFolder() {
        guard let folder = folderPicker(sourceFolder, message: "选择存放原曲的目录") else { return }
        sourceFolder = folder
        settings.set(folder.path, forKey: "sourceFolder")
        refreshDisks()
    }

    func selectWarehouse() {
        guard let parent = folderPicker(warehouse.folder.deletingLastPathComponent(), message: "选择轻听音乐仓库的上级目录") else { return }
        let folder = parent.lastPathComponent == "音乐仓库" ? parent :
            parent.appendingPathComponent("音乐仓库", isDirectory: true)
        if let disk, within(folder, disk.root) {
            alert = .error("请将仓库设在本机，或另一个存储盘。")
            return
        }
        let next = Warehouse(folder: folder, encoder: warehouse.encoder)
        perform("正在读取新仓库…", work: { try next.read() }) { songs in
            self.stopPreview()
            self.settings.set(folder.path, forKey: "warehouse")
            self.warehouse = next
            self.library = songs
            self.selectPlaylist(nil)
            self.reloadPlaylists()
            self.status = "已切换仓库，原仓库保留"
            self.refreshDisks()
        }
    }

    func chooseFiles() {
        let panel = NSOpenPanel()
        panel.canChooseFiles = true
        panel.canChooseDirectories = true
        panel.allowsMultipleSelection = true
        panel.directoryURL = sourceFolder
        if panel.runModal() == .OK { ingest(panel.urls) }
    }

    func showOriginals() {
        do {
            try fm.createDirectory(at: warehouse.originals, withIntermediateDirectories: true)
            NSWorkspace.shared.open(warehouse.originals)
        } catch { alert = .error(error.localizedDescription) }
    }

    func matchOriginals() {
        let current = warehouse
        let initial = library
        perform("正在匹配原曲…", tracked: true, work: {
            try current.matchOriginals(initial, fill: true, progress: self.report)
        }) { songs in
            self.library = songs
            let count = songs.filter { song in
                guard let copy = song.original else { return false }
                return copy.gain == 0 && regularFile(current.originalURL(copy))
            }.count
            self.status = "原曲已备份 \(count) 首 · 待补原曲 \(songs.count - count) 首"
        }
    }

    func associate(_ song: Song) {
        let panel = NSOpenPanel()
        panel.directoryURL = warehouse.originals
        panel.message = "请选择「\(song.title)」的未降幅原曲。以后调整音量时会使用该文件。"
        panel.prompt = "确认关联"
        guard panel.runModal() == .OK, let file = panel.url else { return }
        if within(file, warehouse.folder) || disk.map({ within(file, $0.root) }) == true {
            alert = .error("请从仓库和设备以外的位置选择原曲。")
            return
        }
        let current = warehouse
        let initial = library
        perform("正在关联原曲…", work: {
            var next = initial
            let hash = try digest(file)
            guard let i = next.firstIndex(where: { $0.id == song.id }),
                  (try current.encoder.probe(file).gain ?? 0) == 0,
                  !initial.contains(where: { $0.outputHash == hash && ($0.gain ?? 0) > 0 }) else {
                throw MusicError("请选择未经降幅的原曲。")
            }
            next[i].original = try current.preserve(file, hash: hash, gain: 0)
            try current.save(next)
            return next
        }) { songs in
            self.library = songs
            self.status = "已关联原曲 · \(song.title)"
        }
    }

    func refreshWarehouse() {
        let current = warehouse
        perform("正在核对仓库…", work: { try current.read() }) { songs in
            self.library = songs
            self.reloadPlaylists()
            self.status = "已刷新仓库，共 \(songs.count) 首"
        }
    }

    func ingest(_ roots: [URL]) {
        let current = warehouse
        let initial = library
        let gain = gain
        let rate = rate
        let external = disk?.root
        perform("正在将歌曲转换为 MP3…", tracked: true, work: {
            var used: Set<String> = []
            let candidates = Self.expand(roots).filter {
                !within($0, current.folder) && (!within($0, current.originals) || roots.contains($0)) && used.insert($0.path).inserted
            }
            var next = initial
            var errors: [String] = []
            var count = 0
            for (index, input) in candidates.enumerated() {
                self.report(Double(index) / Double(candidates.count), "\(index + 1) / \(candidates.count)    \(input.lastPathComponent)")
                if let external, within(input, external) {
                    errors.append("\(input.lastPathComponent) 请通过「收回仓库」处理设备中的歌曲。")
                    continue
                }
                do {
                    if try current.add(input, songs: &next, gain: gain, rate: rate) { count += 1 }
                } catch {
                    errors.append("\(input.lastPathComponent)\n\(error.localizedDescription)")
                }
            }
            let summary = candidates.isEmpty ? "没有找到可转换的音频" : "新增 \(count) 首，已有曲目已跳过"
            return UpdateResult(songs: next, status: summary, errors: errors)
        }) { result in
            self.apply(result)
            if self.playlist != nil && result.songs.count > initial.count {
                self.status = "仓库新增 \(result.songs.count - initial.count) 首，点「从仓库添加」可加入当前歌单"
            }
        }
    }

    nonisolated private static func expand(_ inputs: [URL]) -> [URL] {
        var result: [URL] = []
        for input in inputs {
            if regularFile(input) {
                result.append(input)
                continue
            }
            if let walk = fm.enumerator(at: input, includingPropertiesForKeys: [.isRegularFileKey, .isSymbolicLinkKey],
                                        options: [.skipsHiddenFiles, .skipsPackageDescendants]) {
                for case let file as URL in walk {
                    let ext = file.pathExtension.lowercased()
                    if (supportedAudio.contains(ext) || supportedVideo.contains(ext)), regularFile(file) {
                        result.append(file)
                    }
                }
            }
        }
        return result
    }

    func adjust(_ selected: [Song], amount: Int, extra: Bool, prior: Int, bitrate: Int) {
        let current = warehouse
        let start = library
        let fallback = rate
        stopPreview()
        perform("正在调整仓库降幅…", tracked: true, work: {
            var next = start
            var errors: [String] = []
            var count = 0
            for (index, song) in selected.enumerated() {
                self.report(Double(index) / Double(selected.count), "\(index + 1) / \(selected.count)    \(song.title)")
                let target = amount + (extra ? (song.gain ?? prior) : 0)
                let keepRate = [128, 192, 256, 320].contains(song.rate) ? song.rate : fallback
                let rate = bitrate == 0 ? keepRate : bitrate
                if song.gain == target && (bitrate == 0 || rate == song.rate) { continue }
                do { try current.recode(song, songs: &next, gain: target, rate: rate, prior: prior); count += 1 }
                catch { errors.append("\(song.title)\n\(error.localizedDescription)") }
            }
            return UpdateResult(songs: next, status: "已更新仓库 \(count) 首，设备中的歌曲保持原样", errors: errors)
        }) { self.apply($0) }
    }

    func removeFromWarehouse() {
        guard playlistID == nil else { return }
        let selected = selectedSongs
        guard !selected.isEmpty else { return }
        let prompt = NSAlert()
        prompt.messageText = "将 \(selected.count) 首歌曲移到废纸篓？"
        prompt.informativeText = "这些歌曲也会从本仓库的所有歌单中移出。设备上的音乐会保留。"
        prompt.addButton(withTitle: "移到废纸篓")
        prompt.addButton(withTitle: "取消")
        guard prompt.runModal() == .alertFirstButtonReturn else { return }
        let current = warehouse
        let initial = library
        stopPreview()
        perform("正在整理仓库…", work: {
            var next = initial
            var errors: [String] = []
            for song in selected {
                do {
                    guard try digest(current.url(song)) == song.outputHash else { throw MusicError("仓库文件已改变。") }
                    try fm.trashItem(at: current.url(song), resultingItemURL: nil)
                    next.removeAll { $0.id == song.id }
                } catch { errors.append("\(song.title)\n\(error.localizedDescription)") }
            }
            try current.save(next)
            return UpdateResult(songs: next, status: "已移出 \(initial.count - next.count) 首", errors: errors)
        }) { result in
            self.apply(result)
            let retained = Set(result.songs.map(\.id))
            let removed = selected.filter { !retained.contains($0.id) }
            if !removed.isEmpty {
                self.editBook { book in
                    book.remove(removed)
                    return result.status
                }
            }
        }
    }

    private func apply(_ result: UpdateResult) {
        library = result.songs
        trimSelection()
        status = result.status
        if !result.errors.isEmpty {
            alert = .error(([result.status] + Array(result.errors.prefix(5))).joined(separator: "\n\n"))
        }
    }

    func refreshDisks(clearVerification: Bool = false) {
        let exclude = [warehouse.folder, state] + (sourceFolder.map { [$0] } ?? [])
        let previous = diskID.isEmpty ? (settings.string(forKey: "volumeUUID") ?? "") : diskID
        let state = state
        let blocked = blockedDisks
        perform("正在查找外接设备…", work: { () throws -> ([Disk], Disk?, [DeviceSong]) in
            let available = Disk.available(excluding: exclude)
            let selected = available.first { $0.id == previous }
            if let selected {
                let transfer = DeviceTransfer(disk: selected, state: state)
                if !selected.readOnly && !blocked.contains(selected.id) { try transfer.recover() }
                if clearVerification { transfer.clearIndex() }
                return (available, selected, try transfer.list())
            }
            return (available, nil, [])
        }) { result in
            self.disks = result.0
            self.diskID = result.1?.id ?? ""
            self.deviceSongs = result.2
            self.diskNeedsCheck = self.blockedDisks.contains(self.diskID)
            self.checkedDevice.formIntersection(Set(result.2.map(\.id)))
            self.status = self.diskID.isEmpty ? "请在设备列表中选择耳机或播放器" : "设备中有 \(result.2.count) 首歌曲"
        }
    }

    func selectDisk(_ id: String) {
        diskID = id
        checkedDevice = []
        deviceSongs = []
        diskNeedsCheck = blockedDisks.contains(id)
        settings.set(disk?.uuid, forKey: "volumeUUID")
        guard let disk else { return }
        let transfer = DeviceTransfer(disk: disk, state: state)
        let shouldRecover = !diskNeedsCheck && !disk.readOnly
        perform("正在读取设备歌曲…", work: {
            if shouldRecover { try transfer.recover() }
            return try transfer.list()
        }) { songs in
            self.deviceSongs = songs
            self.status = "设备中有 \(songs.count) 首歌曲"
        }
    }

    func verifyDisk() {
        guard let disk else { return }
        perform("正在用磁盘工具检查设备…", work: { try disk.verify() }) { _ in
            self.diskNeedsCheck = false
            self.blockedDisks.remove(disk.id)
            self.settings.set(Array(self.blockedDisks).sorted(), forKey: "volumesNeedingCheck")
            self.status = "设备文件系统检查通过"
        } failed: { error in
            self.blockedDisks.insert(disk.id)
            self.settings.set(Array(self.blockedDisks).sorted(), forKey: "volumesNeedingCheck")
            self.diskNeedsCheck = true
            self.status = "检查未通过，已暂停写入设备"
            self.alert = .error("请先用 macOS「磁盘工具」检查设备。仍可收回可读取的歌曲。\n\n\(error.localizedDescription)")
        }
    }

    func prepare(_ kind: TransferKind, wholePlaylist: Bool = false) {
        guard let disk, kind == .receive || writable else { return }
        guard !wholePlaylist || (kind == .add && playlist != nil) else { return }
        let transfer = DeviceTransfer(disk: disk, state: state)
        let songs = library
        let wanted = (kind == .add || kind == .replace) ? (wholePlaylist ? collection : selectedSongs) : []
        guard kind == .receive || kind == .delete || !wanted.isEmpty else { return }
        pendingPlaylist = wholePlaylist ? playlist?.name : nil
        let selected = checkedDevice
        let current = warehouse
        perform("正在核对设备与仓库…", tracked: true, work: {
            try transfer.plan(kind, wanted: wanted, selection: selected, warehouse: current, library: songs, progress: self.report)
        }) { next in
            if next.hasWork || next.offerOrderChoice { self.plan = next; self.status = "请核对操作清单" }
            else { self.status = "歌曲已一致，无需传输" }
        }
    }

    func execute(_ plan: TransferPlan, preserveLevel: Bool) {
        self.plan = nil
        guard plan.hasWork else { status = "保留设备原顺序，无需复制"; return }
        let transfer = DeviceTransfer(disk: plan.disk, state: state)
        let current = warehouse
        let initial = library
        let gain = gain
        let rate = rate
        stopPreview()
        perform("正在传输，完成前请保持设备连接…", tracked: true, work: {
            var next = initial
            let receipt = try transfer.commit(plan, warehouse: current, library: &next, gain: gain, rate: rate,
                                              keepDeviceLevel: preserveLevel, progress: self.report)
            return (next, receipt, try transfer.list())
        }) { result in
            self.library = result.0
            self.checkedLibrary.formIntersection(Set(result.0.map(\.id)))
            self.deviceSongs = result.2
            self.checkedDevice.formIntersection(Set(result.2.map(\.id)))
            let receipt = result.1
            self.status = "写入 \(receipt.written) 首 · 移除 \(receipt.removed) 首 · 收回 \(receipt.received) 首"
            if receipt.written + receipt.removed + receipt.received > 0 {
                self.alert = .done(self.status, plan.disk)
            }
        } failed: { error in
            if storageIOError(error) {
                self.blockedDisks.insert(plan.disk.id)
                self.settings.set(Array(self.blockedDisks).sorted(), forKey: "volumesNeedingCheck")
                self.diskNeedsCheck = true
                self.status = "设备读写出错，已暂停后续写入"
            } else {
                self.status = "操作中断，请刷新设备和仓库后重新核对"
            }
            self.alert = .error(error.localizedDescription)
            self.library = (try? current.read()) ?? self.library
        }
    }

    func eject(_ target: Disk) {
        stopPreview()
        perform("正在安全弹出…", work: { try target.eject() }) { _ in
            self.disks.removeAll { $0.id == target.id }
            self.diskID = ""
            self.deviceSongs = []
            self.checkedDevice = []
            self.status = "设备已安全弹出，可以拔线。"
        }
    }

    func play(_ songs: [Song]) {
        upcoming = songs[...]
        playNext()
    }

    func playNext() {
        player?.pause()
        player = nil
        playing = nil
        while let song = upcoming.popFirst() {
            let file = warehouse.url(song)
            guard regularFile(file) else { status = "已跳过缺失的歌曲，建议刷新仓库"; continue }
            player = AVPlayer(url: file)
            playing = song
            player?.play()
            return
        }
        upcoming = []
    }

    func playbackEnded(_ note: Notification) {
        guard let item = note.object as? AVPlayerItem, item === player?.currentItem else { return }
        playNext()
    }

    func stopPreview() {
        player?.pause()
        player = nil
        playing = nil
        upcoming = []
    }
}

private struct AlbumTile: View {
    let file: URL
    @State private var artwork: NSImage?
    var body: some View {
        ZStack {
            RoundedRectangle(cornerRadius: 9).fill(Color.accentColor.opacity(0.13))
            if let artwork { Image(nsImage: artwork).resizable().scaledToFill() }
            else { Image(systemName: "music.note").foregroundStyle(Color.accentColor) }
        }
        .frame(width: 38, height: 38)
        .clipShape(RoundedRectangle(cornerRadius: 9))
        .task(id: file) {
            artwork = nil
            let asset = AVURLAsset(url: file)
            guard let metadata = try? await asset.load(.commonMetadata),
                  let item = AVMetadataItem.metadataItems(from: metadata, filteredByIdentifier: .commonIdentifierArtwork).first,
                  let data = try? await item.load(.dataValue),
                  !Task.isCancelled else { return }
            artwork = NSImage(data: data)
        }
    }
}

private struct TransferReview: View {
    let plan: TransferPlan
    let playlistName: String?
    let confirm: (TransferPlan, Bool) -> Void
    let cancel: () -> Void
    @State private var preserve = true
    @State private var strict = false
    var body: some View {
        let active = strict ? plan.ordered : plan
        VStack(alignment: .leading, spacing: 14) {
            Text(playlistName.map { "导入歌单「\($0)」" } ?? plan.kind.title).font(.title2.bold())
            Text(plan.disk.title).foregroundStyle(.secondary)
            if plan.offerOrderChoice {
                Picker("导入方式", selection: $strict) {
                    Text("快捷导入 · \(plan.volume(plan.writes))").tag(false)
                    Text("严格顺序 · \(plan.volume(plan.wanted))").tag(true)
                }.pickerStyle(.segmented).labelsHidden()
                Text(strict ? "按列表顺序重新写入本次全部歌曲，适合先写入、先播放的耳机。" :
                    "相同歌曲留在原位，播放顺序可能与列表不同。").font(.callout).foregroundStyle(.secondary)
            }
            Text("写入 \(active.writes.count) 首 · 保留 \(active.kept) 首 · 收回 \(active.receive.count) 首")
            ScrollView {
                VStack(alignment: .leading, spacing: 12) {
                    group("收回仓库", active.receive.map(\.file.name))
                    group("移除或覆盖", plan.retire.map(\.file.name))
                    if strict || !active.hasWork {
                        group(strict ? "写入顺序（已有同名歌曲将重写）" : "严格顺序预览", plan.wanted.enumerated().map { "\($0.offset + 1).  \($0.element.title)" })
                    } else {
                        group("写入或更新", active.writes.map(\.title))
                    }
                }.frame(maxWidth: .infinity, alignment: .leading)
            }.frame(maxHeight: 235)
            if !plan.receive.isEmpty {
                Toggle("收回没有降幅记录的歌时保留设备上的音量", isOn: $preserve)
            }
            HStack {
                Spacer()
                Button("取消", action: cancel).keyboardShortcut(.cancelAction)
                Button(!active.hasWork ? "保留原顺序" : (playlistName == nil ? "确认\(plan.kind.title)" : "确认导入歌单")) { confirm(active, preserve) }
                    .buttonStyle(.borderedProminent)
            }
        }.padding(25).frame(width: 570)
    }
    @ViewBuilder
    private func group(_ title: String, _ names: [String]) -> some View {
        if !names.isEmpty {
            VStack(alignment: .leading, spacing: 4) {
                Text(title).font(.headline)
                ForEach(names.indices, id: \.self) { Text(names[$0]).foregroundStyle(.secondary) }
            }
        }
    }
}

@MainActor
private struct PlaylistSongPicker: View {
    @ObservedObject var model: MusicModel
    let playlist: Playlist
    @State private var search = ""
    @State private var selection: Set<UUID> = []

    var body: some View {
        let existing = Set(playlist.tracks)
        let available = model.library.filter { !existing.contains($0.playlistKey) }
        let visible = available.filter { search.isEmpty || $0.title.localizedCaseInsensitiveContains(search) }
        VStack(alignment: .leading, spacing: 14) {
            Text("加入「\(playlist.name)」").font(.title2.bold()).lineLimit(2)
            HStack {
                TextField("搜索仓库歌曲", text: $search)
                Button("全选当前结果") { selection.formUnion(visible.map(\.id)) }.disabled(visible.isEmpty)
                Button("清空") { selection.removeAll() }.disabled(selection.isEmpty)
            }
            if visible.isEmpty {
                Text(available.isEmpty ? "仓库歌曲已全部在歌单中" : "没有匹配的歌曲")
                    .foregroundStyle(.secondary).frame(maxWidth: .infinity, maxHeight: .infinity)
            } else {
                List(visible) { song in
                    Toggle(song.title, isOn: Binding(get: { selection.contains(song.id) }, set: { checked in
                        if checked { selection.insert(song.id) } else { selection.remove(song.id) }
                    })).toggleStyle(.checkbox).lineLimit(1).padding(.vertical, 4)
                }.listStyle(.plain)
            }
            HStack {
                Text("已选 \(selection.count) 首，不会复制 MP3").foregroundStyle(.secondary)
                Spacer()
                Button("取消") { model.pickingSongs = false }.keyboardShortcut(.cancelAction)
                Button("加入歌单") {
                    model.pickingSongs = false
                    model.add(available.filter { selection.contains($0.id) }, to: playlist)
                }.disabled(selection.isEmpty).keyboardShortcut(.defaultAction)
            }
        }.padding(22).frame(width: 470, height: 460)
    }
}

private struct WaitInfo {
    let title: String
    let start = Date()
    var detail = "准备中…"
    var fraction = 0.0
    var finish: Date?

    mutating func update(_ value: Double, _ text: String) {
        detail = text
        guard value > fraction, value < 1 else { return }
        fraction = value
        finish = start.addingTimeInterval(Date().timeIntervalSince(start) / value)
    }
    var percent: Int { Int(fraction * 100) }
    func remaining(_ now: Date) -> String {
        guard let finish, finish > now else { return "正在估算剩余时间…" }
        let seconds = Int(ceil(finish.timeIntervalSince(now)))
        return seconds < 60 ? "预计还需 \(seconds) 秒" : "预计还需 \(seconds / 60) 分 \(seconds % 60) 秒"
    }
}

private struct RecordArt: View {
    @Environment(\.accessibilityReduceMotion) var reduced
    var body: some View {
        TimelineView(.animation(minimumInterval: 1.0 / 30, paused: reduced)) { tick in
            let time = reduced ? 0.0 : tick.date.timeIntervalSinceReferenceDate
            ZStack {
                LinearGradient(colors: [Color(red: 0.04, green: 0.31, blue: 0.34), .mint],
                               startPoint: .bottomLeading, endPoint: .topTrailing)
                HStack(spacing: 5) {
                    ForEach(0..<39, id: \.self) { i in
                        let beat = sin(time * 3 + Double(i) * 0.7)
                        Capsule().fill(.white.opacity(0.55)).frame(width: 4, height: CGFloat(12 + 55 * beat * beat))
                    }
                }
                ZStack {
                    Circle().fill(Color(white: 0.12))
                    ForEach(0..<6, id: \.self) { i in
                        Circle().stroke(.white.opacity(0.18), lineWidth: 1).padding(CGFloat(i * 5 + 5))
                    }
                    Circle().fill(.yellow).padding(33)
                    Image(systemName: "music.note").font(.title3).foregroundStyle(.black)
                }.frame(width: 110, height: 110).rotationEffect(.degrees(time.truncatingRemainder(dividingBy: 5) * 72))
            }
        }.frame(height: 146).accessibilityHidden(true)
    }
}

private struct WaitCard: View {
    let info: WaitInfo
    let hide: () -> Void
    var body: some View {
        TimelineView(.periodic(from: info.start, by: 0.5)) { tick in
            if tick.date.timeIntervalSince(info.start) > 0.55 {
                ZStack {
                    Color.black.opacity(0.2)
                    VStack(spacing: 0) {
                        RecordArt()
                        VStack(alignment: .leading, spacing: 12) {
                            HStack {
                                Text(info.title).font(.headline)
                                Spacer()
                                Text("\(info.percent)%").monospacedDigit()
                                Button("收起", action: hide)
                            }
                            Text(info.detail).lineLimit(1).truncationMode(.middle).foregroundStyle(.secondary)
                            ProgressView(value: info.fraction)
                            HStack {
                                Text(info.remaining(tick.date)).bold()
                                Spacer()
                                if let finish = info.finish, finish > tick.date {
                                    Text("预计 \(finish, format: .dateTime.hour().minute().second()) 完成")
                                }
                            }.monospacedDigit()
                        }.padding(22)
                    }.frame(width: 460).background(.regularMaterial, in: RoundedRectangle(cornerRadius: 16))
                        .clipShape(RoundedRectangle(cornerRadius: 16)).shadow(radius: 16)
                }
            }
        }
    }
}

private struct VolumeSelection: Identifiable {
    let id = UUID()
    let songs: [Song]
}

@MainActor
private struct VolumeSheet: View {
    let songs: [Song]
    @ObservedObject var model: MusicModel
    @Environment(\.dismiss) private var dismiss
    @State private var extra = true
    @State private var amount = 3
    @State private var prior = -1
    @State private var rate = 0

    var body: some View {
        let unknown = songs.filter { $0.gain == nil }.count
        let targets = songs.map { amount + (extra ? ($0.gain ?? prior) : 0) }
        let low = targets.min() ?? 0
        let high = targets.max() ?? 0
        let ready = unknown == 0 || prior >= 0
        VStack(alignment: .leading, spacing: 16) {
            Text("调整降幅 · \(songs.count) 首").font(.title2.bold())
            if unknown > 0 {
                Picker("\(unknown) 首无记录，之前已降低", selection: $prior) {
                    Text("请选择原有降幅").tag(-1)
                    ForEach(0...48, id: \.self) { n in Text(n == 0 ? "0 dB · 原始音量" : "\(n) dB").tag(n) }
                }
                Text("原有降幅不同的歌曲请分批处理。").foregroundStyle(.secondary)
            }
            Picker("方式", selection: $extra) {
                Text("设置总降幅").tag(false)
                Text("在当前基础上再降低").tag(true)
            }.pickerStyle(.segmented).labelsHidden()
                .onChange(of: extra) { value in amount = value ? 3 : model.gain }
            Stepper("降低 \(amount) dB", value: $amount, in: 0...48)
            if ready {
                Text(high > 48 ? "总降幅不能超过 48 dB" : (low == high ? "调整后总降幅 \(low) dB" : "调整后总降幅 \(low)–\(high) dB"))
                    .font(.headline)
            }
            Picker("MP3 码率", selection: $rate) {
                Text("保留原码率").tag(0)
                ForEach([320, 256, 192, 128], id: \.self) { n in Text("\(n) kbps").tag(n) }
            }
            Text("只更新仓库。缺少原曲时将重新编码仓库 MP3，只能继续降低音量。不支持的码率将使用当前默认值。")
                .foregroundStyle(.secondary).fixedSize(horizontal: false, vertical: true)
            HStack {
                Spacer()
                Button("取消") { dismiss() }.keyboardShortcut(.cancelAction)
                Button("应用到仓库") {
                    dismiss()
                    model.adjust(songs, amount: amount, extra: extra, prior: prior, bitrate: rate)
                }.keyboardShortcut(.defaultAction).disabled(!ready || high > 48 || songs.isEmpty)
            }
        }.padding(24).frame(width: 465)
    }
}

@MainActor
private struct MainView: View {
    @StateObject private var model = MusicModel()
    @State private var volumeSelection: VolumeSelection?
    @State private var deviceSearch = ""
    @State private var dropping = false
    private let accent = Color(red: 0.03, green: 0.44, blue: 0.37)
    private var visibleDevice: [DeviceSong] {
        model.deviceSongs.filter { deviceSearch.isEmpty || $0.name.localizedCaseInsensitiveContains(deviceSearch) }
    }
    var body: some View {
        VStack(spacing: 16) {
            header
            HStack(alignment: .top, spacing: 16) {
                libraryPanel
                devicePanel
            }
            HStack(spacing: 8) {
                if model.busy { ProgressView().controlSize(.small) }
                Text(model.status).foregroundStyle(.secondary).lineLimit(2)
                if let info = model.wait, model.compact {
                    TimelineView(.periodic(from: info.start, by: 0.5)) { tick in
                        Button("\(info.percent)%  \(info.remaining(tick.date))  ↗") { model.compact = false }
                    }
                }
                Spacer()
                if let playing = model.playing {
                    Label(playing.title, systemImage: "waveform").foregroundStyle(accent).lineLimit(1)
                    if !model.upcoming.isEmpty { Button("下一首") { model.playNext() } }
                    Button("停止播放") { model.stopPreview() }
                }
            }.frame(height: 34)
        }
        .padding(20)
        .frame(minWidth: 880, minHeight: 565)
        .tint(accent)
        .background(Color(nsColor: .windowBackgroundColor))
        .onAppear { model.firstOpen() }
        .onReceive(NotificationCenter.default.publisher(for: AVPlayerItem.didPlayToEndTimeNotification)
            .receive(on: DispatchQueue.main)) { model.playbackEnded($0) }
        .onReceive(NotificationCenter.default.publisher(for: AVPlayerItem.failedToPlayToEndTimeNotification)
            .receive(on: DispatchQueue.main)) { model.playbackEnded($0) }
        .onChange(of: model.gain) { _ in model.saveAudioSettings() }
        .onChange(of: model.rate) { _ in model.saveAudioSettings() }
        .onDrop(of: [UTType.fileURL.identifier], isTargeted: $dropping, perform: acceptDrop)
        .overlay(RoundedRectangle(cornerRadius: 14).strokeBorder(accent, style: StrokeStyle(lineWidth: 2, dash: [5, 5]))
            .padding(5).opacity(dropping ? 1 : 0).allowsHitTesting(false))
        .overlay {
            if let info = model.wait, !model.compact {
                WaitCard(info: info) { model.compact = true }
            }
        }
        .sheet(item: $volumeSelection) { selection in VolumeSheet(songs: selection.songs, model: model) }
        .sheet(item: $model.plan) { plan in
            TransferReview(plan: plan, playlistName: model.pendingPlaylist,
                           confirm: { model.execute($0, preserveLevel: $1) }, cancel: { model.plan = nil })
        }
        .sheet(isPresented: $model.pickingSongs) {
            if let playlist = model.playlist { PlaylistSongPicker(model: model, playlist: playlist) }
        }
        .alert(item: $model.alert) { alert in
            switch alert {
            case .error(let message):
                return Alert(title: Text("轻听"), message: Text(message), dismissButton: .default(Text("知道了")))
            case .done(let summary, let disk):
                return Alert(title: Text("操作完成"), message: Text(summary + "\n拔线前请选择「安全弹出」。"),
                             primaryButton: .default(Text("安全弹出")) { model.eject(disk) },
                             secondaryButton: .cancel(Text("继续使用")))
            }
        }
    }

    private var header: some View {
        HStack(spacing: 16) {
            Image(systemName: "headphones.circle.fill").font(.system(size: 43)).foregroundStyle(accent)
            VStack(alignment: .leading, spacing: 3) {
                Text("轻听").font(.largeTitle.bold())
                Text("拖入歌曲或文件夹，转换并存入音乐仓库").font(.subheadline).foregroundStyle(.secondary)
            }
            Spacer()
            HStack {
                Stepper("降低 \(model.gain) dB", value: $model.gain, in: 0...48)
                Picker("MP3 码率", selection: $model.rate) {
                    ForEach([128, 192, 256, 320], id: \.self) { Text("\($0) kbps").tag($0) }
                }.fixedSize()
            }.disabled(model.busy)
            Menu {
                Button("设置原曲目录") { model.selectSourceFolder() }
                Button("设置仓库目录") { model.selectWarehouse() }
                Button("打开音乐仓库") { NSWorkspace.shared.open(model.warehouse.folder) }
                Divider()
                Button("打开原曲备份库") { model.showOriginals() }
                Button("匹配并补齐原曲备份") { model.matchOriginals() }
            } label: { Label("设置", systemImage: "gearshape") }.fixedSize().disabled(model.busy)
        }.padding(.bottom, 4)
    }

    private var playlistBar: some View {
        let keys = Set(model.library.map(\.playlistKey))
        return HStack {
            Picker("歌单", selection: Binding(get: { model.playlistID }, set: { model.selectPlaylist($0) })) {
                Text("全部音乐").tag(Optional<UUID>.none)
                ForEach(model.book.lists) { list in
                    let count = list.tracks.filter { keys.contains($0) }.count
                    Label("\(list.name) · \(count)", systemImage: list.isLiked ? "heart.fill" : "music.note.list")
                        .tag(Optional(list.id))
                }
            }.labelsHidden().lineLimit(1)
            Button { model.namePlaylist(songs: model.selectedSongs) } label: {
                Label("新建歌单", systemImage: "plus")
            }.fixedSize()
            if let list = model.playlist, !list.isLiked {
                Menu {
                    Button("重命名歌单") { model.namePlaylist(list) }
                    Button("删除歌单", role: .destructive) { model.deletePlaylist(list) }
                } label: { Image(systemName: "ellipsis.circle") }
                    .fixedSize().help("管理歌单")
            }
        }
    }

    @ViewBuilder
    private func addChoices(_ songs: [Song]) -> some View {
        Button("新建歌单…") { model.namePlaylist(songs: songs) }
        Divider()
        ForEach(model.book.lists) { list in
            if list.id != model.playlistID {
                Button(list.name) { model.add(songs, to: list) }
            }
        }
    }

    @ViewBuilder
    private func songActions(_ song: Song, songs: [Song]) -> some View {
        Button("调整降幅…") { volumeSelection = VolumeSelection(songs: [song]) }
        Button("关联原曲…") { model.associate(song) }
        Menu("加入歌单") { addChoices([song]) }
        if let list = model.playlist {
            Divider()
            Button("上移") { model.move(song, by: -1, in: list) }
                .disabled(!model.librarySearch.isEmpty || song.id == songs.first?.id)
            Button("下移") { model.move(song, by: 1, in: list) }
                .disabled(!model.librarySearch.isEmpty || song.id == songs.last?.id)
            Divider()
            Button("移出歌单") { model.remove([song], from: list) }
        }
    }

    private func songRow(_ song: Song, songs: [Song], liked: Bool) -> some View {
        let playing = model.playing?.id == song.id
        return HStack(spacing: 9) {
            Toggle("", isOn: libraryBinding(song.id)).labelsHidden().toggleStyle(.checkbox)
            Button {
                if playing { model.stopPreview() }
                else if model.playlistID != nil, let start = songs.firstIndex(where: { $0.id == song.id }) {
                    model.play(Array(songs[start...]))
                } else { model.play([song]) }
            } label: {
                AlbumTile(file: model.warehouse.url(song))
                    .overlay(alignment: .bottomTrailing) {
                        Image(systemName: playing ? "stop.circle.fill" : "play.circle.fill")
                            .background(.regularMaterial, in: Circle())
                    }
            }.buttonStyle(.plain).help(playing ? "停止播放" : "播放")
            VStack(alignment: .leading, spacing: 3) {
                Text(song.title).lineLimit(1).fontWeight(.medium)
                    .foregroundStyle(playing ? accent : Color.primary).help(song.title)
                Text("MP3\(song.rate > 0 ? " · \(song.rate) kbps" : "")").font(.caption).foregroundStyle(.secondary)
            }
            Spacer(minLength: 0)
            Text(song.gain.map { "−\($0) dB" } ?? "降幅待确认").font(.caption).foregroundStyle(accent)
            Button {
                if liked { model.remove([song], from: .liked) }
                else { model.add([song], to: .liked) }
            } label: {
                Image(systemName: liked ? "heart.fill" : "heart").foregroundStyle(liked ? Color.pink : Color.secondary)
            }.buttonStyle(.plain).help(liked ? "取消喜欢" : "加入我喜欢的音乐")
            Menu {
                songActions(song, songs: songs)
            } label: { Image(systemName: "ellipsis") }
                .menuStyle(.borderlessButton).menuIndicator(.hidden).fixedSize().help("更多歌曲操作")
        }.padding(.vertical, 3).contextMenu { songActions(song, songs: songs) }
    }

    private var selectionBar: some View {
        let empty = model.checkedLibrary.isEmpty
        return HStack {
            Menu("加入歌单") { addChoices(model.selectedSongs) }.fixedSize().disabled(empty)
            if let list = model.playlist {
                Button("移出歌单") { model.remove(model.selectedSongs, from: list) }.disabled(empty)
            } else {
                Button("移出仓库") { model.removeFromWarehouse() }.disabled(empty)
            }
            Button("调整降幅") { volumeSelection = VolumeSelection(songs: model.selectedSongs) }.disabled(empty)
            Spacer(minLength: 0)
            Button("导入所选") { model.prepare(.add) }.buttonStyle(.borderedProminent)
                .disabled(empty || !model.writable)
        }
    }

    private var libraryPanel: some View {
        let songs = model.visibleLibrary
        let liked = Set(model.book.playlist(Playlist.liked.id)?.tracks ?? [])
        return VStack(alignment: .leading, spacing: 10) {
            HStack {
                Text("音乐仓库").font(.title2.bold())
                Text("\(model.library.count)").foregroundStyle(.secondary)
                Spacer()
                Button("刷新") { model.refreshWarehouse() }
                Button("添加音频") { model.chooseFiles() }.buttonStyle(.borderedProminent)
            }
            playlistBar
            if model.playlist != nil {
                let count = model.collection.count
                HStack {
                    Button { model.play(songs) } label: {
                        Label(model.librarySearch.isEmpty ? "播放全部" : "播放搜索结果", systemImage: "play.fill")
                    }.disabled(songs.isEmpty)
                    Button("从仓库添加") { model.pickingSongs = true }.disabled(model.library.isEmpty)
                    Spacer(minLength: 0)
                    Button("导入歌单（\(count) 首）") { model.prepare(.add, wholePlaylist: true) }
                        .disabled(count == 0 || !model.writable)
                        .help("把整个歌单加入设备，保留设备上的其他歌曲")
                }
            }
            HStack {
                Button("全选当前结果") { model.checkedLibrary.formUnion(songs.map(\.id)) }.disabled(songs.isEmpty)
                if !model.checkedLibrary.isEmpty {
                    Button("清空 (\(model.checkedLibrary.count))") { model.checkedLibrary.removeAll() }
                }
                TextField(model.playlistID == nil ? "搜索仓库" : "搜索歌单", text: $model.librarySearch)
            }
            if songs.isEmpty {
                VStack(spacing: 8) {
                    Image(systemName: "music.note.list").font(.largeTitle).foregroundStyle(accent)
                    if !model.librarySearch.isEmpty {
                        Text("没有匹配的歌曲")
                        Button("清除搜索") { model.librarySearch = "" }
                    } else if model.library.isEmpty {
                        Text("将音频拖到窗口或点「添加音频」")
                    } else {
                        Text("歌单还是空的，点「从仓库添加」选歌")
                    }
                }.foregroundStyle(.secondary).frame(maxWidth: .infinity, maxHeight: .infinity)
            } else {
                List(songs) { song in
                    songRow(song, songs: songs, liked: liked.contains(song.playlistKey))
                }.listStyle(.plain)
            }
            selectionBar
        }.padding(14).frame(maxWidth: .infinity, maxHeight: .infinity)
            .background(.background, in: RoundedRectangle(cornerRadius: 14))
            .disabled(model.busy)
    }

    private var devicePanel: some View {
        VStack(alignment: .leading, spacing: 10) {
            HStack {
                Text("设备音乐").font(.title2.bold())
                if model.diskNeedsCheck { Text("待检查").font(.caption).foregroundStyle(.orange) }
                Spacer()
                Button("检查") { model.verifyDisk() }.disabled(model.disk == nil || model.busy)
                Button("弹出") { if let disk = model.disk { model.eject(disk) } }.disabled(model.disk == nil || model.busy)
            }
            HStack {
                Picker("设备", selection: Binding(get: { model.diskID }, set: { model.selectDisk($0) })) {
                    Text("选择外接设备").tag("")
                    ForEach(model.disks) { Text($0.title).tag($0.id) }
                }.disabled(model.busy)
                Button("刷新") { model.refreshDisks(clearVerification: true) }.disabled(model.busy)
            }
            HStack {
                Button("全选当前结果") { model.checkedDevice.formUnion(visibleDevice.map(\.id)) }
                    .disabled(model.busy || visibleDevice.isEmpty)
                if !model.checkedDevice.isEmpty { Button("清空") { model.checkedDevice.removeAll() }.disabled(model.busy) }
                TextField("搜索设备歌曲", text: $deviceSearch)
            }
            if model.deviceSongs.isEmpty {
                VStack(spacing: 8) {
                    Image(systemName: "externaldrive.connected.to.line.below").font(.largeTitle).foregroundStyle(accent)
                    Text(model.disk == nil ? "连接耳机或播放器，然后刷新设备" : "设备根目录没有歌曲").foregroundStyle(.secondary)
                }.frame(maxWidth: .infinity, maxHeight: .infinity)
            } else {
                List(visibleDevice) { file in
                    Toggle(file.name, isOn: deviceBinding(file.id)).toggleStyle(.checkbox).disabled(model.busy)
                        .lineLimit(1).padding(.vertical, 5)
                }.listStyle(.plain)
            }
            HStack {
                Button("收回仓库") { model.prepare(.receive) }
                    .disabled(model.busy || model.checkedDevice.isEmpty || model.disk == nil)
                Button("删除所选") { model.prepare(.delete) }
                    .disabled(model.busy || model.checkedDevice.isEmpty || !model.writable)
                Spacer()
                Button("全部替换") { model.prepare(.replace) }
                    .disabled(model.busy || !model.writable || model.checkedLibrary.isEmpty)
            }
        }.padding(14).frame(maxWidth: .infinity, maxHeight: .infinity)
            .background(.background, in: RoundedRectangle(cornerRadius: 14))
    }

    private func libraryBinding(_ id: UUID) -> Binding<Bool> {
        Binding(get: { model.checkedLibrary.contains(id) }, set: { checked in
            if checked { model.checkedLibrary.insert(id) } else { model.checkedLibrary.remove(id) }
        })
    }

    private func deviceBinding(_ id: String) -> Binding<Bool> {
        Binding(get: { model.checkedDevice.contains(id) }, set: { checked in
            if checked { model.checkedDevice.insert(id) } else { model.checkedDevice.remove(id) }
        })
    }

    private func acceptDrop(_ providers: [NSItemProvider]) -> Bool {
        guard !model.busy, !model.pickingSongs, model.plan == nil else { return false }
        let group = DispatchGroup()
        var files: [URL] = []
        for provider in providers {
            group.enter()
            provider.loadItem(forTypeIdentifier: UTType.fileURL.identifier, options: nil) { item, _ in
                let url = (item as? URL) ??
                    (item as? Data).flatMap { URL(dataRepresentation: $0, relativeTo: nil) }
                DispatchQueue.main.async {
                    if let url, url.isFileURL { files.append(url) }
                    group.leave()
                }
            }
        }
        group.notify(queue: .main) { model.ingest(files) }
        return !providers.isEmpty
    }
}

@main
struct QingTingApp: App {
    init() {
        if CommandLine.arguments.contains("--version") {
            print("QingTing 2.5.0 macOS")
            exit(EXIT_SUCCESS)
        }
    }
    var body: some Scene {
        WindowGroup("轻听") { MainView() }
            .defaultSize(width: 1050, height: 665)
    }
}
