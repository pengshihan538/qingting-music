import SwiftUI
import AppKit
import AVFoundation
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
    @Published var checkedDevice: Set<String> = []
    @Published var busy = false
    @Published var status = "准备就绪"
    @Published var plan: TransferPlan?
    @Published var alert: ViewAlert?
    @Published var playingID: UUID?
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

    func firstOpen() {
        guard !started else { return }
        started = true
        let current = warehouse
        perform("正在读取仓库…", work: { try current.read() }) { songs in
            self.library = songs
            self.status = "音乐仓库 \(songs.count) 首"
            self.refreshDisks()
        }
    }

    private func perform<Value>(_ message: String, work: @escaping () throws -> Value,
                                completion: @escaping (Value) -> Void,
                                failed: ((Error) -> Void)? = nil) {
        guard !busy else { return }
        busy = true
        status = message
        DispatchQueue.global(qos: .userInitiated).async {
            let result = Result { try work() }
            DispatchQueue.main.async {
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
            self.checkedLibrary = []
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

    func refreshWarehouse() {
        let current = warehouse
        perform("正在核对仓库…", work: { try current.read() }) { songs in
            self.library = songs
            self.checkedLibrary.formIntersection(Set(songs.map(\.id)))
            self.status = "已刷新仓库，共 \(songs.count) 首"
        }
    }

    func ingest(_ roots: [URL]) {
        let current = warehouse
        let initial = library
        let gain = gain
        let rate = rate
        let external = disk?.root
        perform("正在将歌曲转换为 MP3…", work: {
            let candidates = Self.expand(roots).filter { !within($0, current.folder) }
            var next = initial
            var errors: [String] = []
            var count = 0
            var used: Set<String> = []
            for input in candidates where used.insert(input.path).inserted {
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
        }) { self.apply($0) }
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

    func recodeSelection() {
        let current = warehouse
        let start = library
        let selected = start.filter { checkedLibrary.contains($0.id) }
        let gain = gain
        let rate = rate
        stopPreview()
        perform("正在重新转换所选曲目…", work: {
            var next = start
            var errors: [String] = []
            var count = 0
            for song in selected {
                do { try current.recode(song, songs: &next, gain: gain, rate: rate); count += 1 }
                catch { errors.append("\(song.title)\n\(error.localizedDescription)") }
            }
            return UpdateResult(songs: next, status: "已重新转换 \(count) 首", errors: errors)
        }) { self.apply($0) }
    }

    func removeFromWarehouse() {
        let selected = library.filter { checkedLibrary.contains($0.id) }
        guard !selected.isEmpty else { return }
        let prompt = NSAlert()
        prompt.messageText = "将 \(selected.count) 首歌曲移到废纸篓？"
        prompt.informativeText = "只移除本机仓库中的副本。"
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
        }) { self.apply($0) }
    }

    private func apply(_ result: UpdateResult) {
        library = result.songs
        checkedLibrary.formIntersection(Set(library.map(\.id)))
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

    func prepare(_ kind: TransferKind) {
        guard let disk, kind == .receive || writable else { return }
        let transfer = DeviceTransfer(disk: disk, state: state)
        let songs = library
        let wanted = (kind == .add || kind == .replace) ? songs.filter { checkedLibrary.contains($0.id) } : []
        let selected = checkedDevice
        let current = warehouse
        perform("正在核对设备与仓库…", work: {
            try transfer.plan(kind, wanted: wanted, selection: selected, warehouse: current, library: songs)
        }) { next in
            if next.hasWork { self.plan = next; self.status = "请核对操作清单" }
            else { self.status = "歌曲已一致，无需传输" }
        }
    }

    func execute(_ plan: TransferPlan, preserveLevel: Bool) {
        self.plan = nil
        let transfer = DeviceTransfer(disk: plan.disk, state: state)
        let current = warehouse
        let initial = library
        let gain = gain
        let rate = rate
        stopPreview()
        perform("正在传输，完成前请保持设备连接…", work: {
            var next = initial
            let receipt = try transfer.commit(plan, warehouse: current, library: &next, gain: gain, rate: rate, keepDeviceLevel: preserveLevel)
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

    func preview(_ song: Song) {
        if playingID == song.id { stopPreview(); return }
        player = AVPlayer(url: warehouse.url(song))
        playingID = song.id
        player?.play()
    }

    func stopPreview() { player?.pause(); player = nil; playingID = nil }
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
    let confirm: (Bool) -> Void
    let cancel: () -> Void
    @State private var preserve = true
    var body: some View {
        VStack(alignment: .leading, spacing: 14) {
            Text(plan.kind.title).font(.title2.bold())
            Text(plan.disk.title).foregroundStyle(.secondary)
            Text("写入 \(plan.writes.count) 首 · 保留 \(plan.kept) 首 · 收回 \(plan.receive.count) 首")
            ScrollView {
                VStack(alignment: .leading, spacing: 12) {
                    group("写入或更新", plan.writes.map(\.title))
                    group("收回仓库", plan.receive.map(\.file.name))
                    group("移除或覆盖", plan.retire.map(\.file.name))
                }.frame(maxWidth: .infinity, alignment: .leading)
            }.frame(maxHeight: 235)
            if !plan.receive.isEmpty {
                Toggle("收回没有降幅记录的歌时保留设备上的音量", isOn: $preserve)
            }
            HStack {
                Spacer()
                Button("取消", action: cancel).keyboardShortcut(.cancelAction)
                Button("确认\(plan.kind.title)") { confirm(preserve) }.buttonStyle(.borderedProminent)
            }
        }.padding(25).frame(width: 480)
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
private struct MainView: View {
    @StateObject private var model = MusicModel()
    @State private var librarySearch = ""
    @State private var deviceSearch = ""
    @State private var dropping = false
    private let accent = Color(red: 0.03, green: 0.44, blue: 0.37)
    private var visibleLibrary: [Song] {
        model.library.filter { librarySearch.isEmpty || $0.title.localizedCaseInsensitiveContains(librarySearch) }
    }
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
                Spacer()
                if model.playingID != nil { Button("停止试听") { model.stopPreview() } }
            }.frame(height: 34)
        }
        .padding(20)
        .frame(minWidth: 880, minHeight: 565)
        .tint(accent)
        .background(Color(nsColor: .windowBackgroundColor))
        .onAppear { model.firstOpen() }
        .onChange(of: model.gain) { _ in model.saveAudioSettings() }
        .onChange(of: model.rate) { _ in model.saveAudioSettings() }
        .onDrop(of: [UTType.fileURL.identifier], isTargeted: $dropping, perform: acceptDrop)
        .overlay(RoundedRectangle(cornerRadius: 14).strokeBorder(accent, style: StrokeStyle(lineWidth: 2, dash: [5, 5]))
            .padding(5).opacity(dropping ? 1 : 0).allowsHitTesting(false))
        .sheet(item: $model.plan) { plan in
            TransferReview(plan: plan, confirm: { model.execute(plan, preserveLevel: $0) }, cancel: { model.plan = nil })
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
            } label: { Label("设置", systemImage: "gearshape") }.fixedSize().disabled(model.busy)
        }.padding(.bottom, 4)
    }

    private var libraryPanel: some View {
        VStack(alignment: .leading, spacing: 10) {
            HStack {
                Text("音乐仓库").font(.title2.bold())
                Text("\(model.library.count)").foregroundStyle(.secondary)
                Spacer()
                Button("刷新") { model.refreshWarehouse() }.disabled(model.busy)
                Button("添加歌曲") { model.chooseFiles() }.buttonStyle(.borderedProminent).disabled(model.busy)
            }
            HStack {
                Button("全选当前结果") { model.checkedLibrary.formUnion(visibleLibrary.map(\.id)) }
                    .disabled(model.busy || visibleLibrary.isEmpty)
                if !model.checkedLibrary.isEmpty { Button("清空") { model.checkedLibrary.removeAll() }.disabled(model.busy) }
                TextField("搜索仓库", text: $librarySearch)
            }
            if model.library.isEmpty {
                VStack(spacing: 8) {
                    Image(systemName: "music.note.list").font(.largeTitle).foregroundStyle(accent)
                    Text("将音频拖到窗口或点「添加歌曲」").foregroundStyle(.secondary)
                }.frame(maxWidth: .infinity, maxHeight: .infinity)
            } else {
                List(visibleLibrary) { song in
                    HStack {
                        Toggle("", isOn: libraryBinding(song.id)).labelsHidden().toggleStyle(.checkbox).disabled(model.busy)
                        Button { model.preview(song) } label: {
                            AlbumTile(file: model.warehouse.url(song))
                                .overlay(alignment: .bottomTrailing) {
                                    Image(systemName: model.playingID == song.id ? "pause.circle.fill" : "play.circle.fill")
                                        .background(.regularMaterial, in: Circle())
                                }
                        }.buttonStyle(.plain).help("试听").disabled(model.busy)
                        VStack(alignment: .leading, spacing: 3) {
                            Text(song.title).lineLimit(1).fontWeight(.medium)
                            Text("MP3\(song.rate > 0 ? " · \(song.rate) kbps" : "")").font(.caption).foregroundStyle(.secondary)
                        }
                        Spacer()
                        Text(song.gain.map { "−\($0) dB" } ?? "降幅待确认").font(.caption)
                            .foregroundStyle(accent)
                    }.padding(.vertical, 3)
                }.listStyle(.plain)
            }
            HStack {
                Button("移出仓库") { model.removeFromWarehouse() }
                    .disabled(model.busy || model.checkedLibrary.isEmpty)
                Button("重新转换") { model.recodeSelection() }
                    .disabled(model.busy || model.checkedLibrary.isEmpty)
                Spacer()
                Button("导入所选") { model.prepare(.add) }.buttonStyle(.borderedProminent)
                    .disabled(model.busy || model.checkedLibrary.isEmpty || !model.writable)
            }
        }.padding(14).frame(maxWidth: .infinity, maxHeight: .infinity)
            .background(.background, in: RoundedRectangle(cornerRadius: 14))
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
        guard !model.busy else { return false }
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
            print("QingTing 2.2.0 macOS")
            exit(EXIT_SUCCESS)
        }
    }
    var body: some Scene {
        WindowGroup("轻听") { MainView() }
            .defaultSize(width: 1050, height: 665)
    }
}
