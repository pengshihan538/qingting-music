import Foundation

extension Song {
    // Unindexed MP3s get fresh UUIDs when scanned. Both of these fields survive
    // a rescan and re-encoding, without matching a different file of the same name.
    var playlistKey: String { sourceHash + ":" + name }
}

struct Playlist: Codable, Identifiable, Equatable {
    static let liked = Playlist(id: UUID(uuidString: "00000000-0000-0000-0000-000000000001")!,
                                name: "我喜欢的音乐")
    let id: UUID
    var name: String
    var tracks: [String] = []
    var isLiked: Bool { id == Self.liked.id }
}

struct PlaylistBook: Codable, Equatable {
    private(set) var lists = [Playlist.liked]

    func playlist(_ id: UUID?) -> Playlist? { lists.first { $0.id == id } }

    func songs(_ id: UUID?, in library: [Song]) -> [Song] {
        guard let id else { return library }
        guard let list = playlist(id) else { return [] }
        let available = Dictionary(library.map { ($0.playlistKey, $0) }, uniquingKeysWith: { first, _ in first })
        return list.tracks.compactMap { available[$0] }
    }

    private func index(_ id: UUID) throws -> Int {
        guard let index = lists.firstIndex(where: { $0.id == id }) else { throw MusicError("找不到此歌单，请刷新仓库。") }
        return index
    }

    private func checkedName(_ raw: String, except id: UUID? = nil) throws -> String {
        let name = raw.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !name.isEmpty, name.count <= 40, name.rangeOfCharacter(from: .controlCharacters) == nil else {
            throw MusicError("请输入 1 到 40 个字符的歌单名称。")
        }
        let key = mediaKey(name)
        guard key != "全部音乐", !lists.contains(where: { $0.id != id && mediaKey($0.name) == key }) else {
            throw MusicError("已有同名歌单，请换个名称。")
        }
        return name
    }

    @discardableResult
    mutating func create(_ name: String, songs: [Song] = []) throws -> UUID {
        let list = Playlist(id: UUID(), name: try checkedName(name))
        lists.append(list)
        try add(songs, to: list.id)
        return list.id
    }

    mutating func rename(_ id: UUID, to name: String) throws {
        let index = try index(id)
        guard !lists[index].isLiked else { throw MusicError("内置歌单不能改名。") }
        let validName = try checkedName(name, except: id)
        lists[index].name = validName
    }

    mutating func delete(_ id: UUID) throws {
        let index = try index(id)
        guard !lists[index].isLiked else { throw MusicError("内置歌单不能删除。") }
        lists.remove(at: index)
    }

    @discardableResult
    mutating func add(_ songs: [Song], to id: UUID) throws -> Int {
        let index = try index(id)
        var existing = Set(lists[index].tracks)
        let added = songs.map(\.playlistKey).filter { existing.insert($0).inserted }
        lists[index].tracks.append(contentsOf: added)
        return added.count
    }

    mutating func remove(_ songs: [Song], from id: UUID? = nil) {
        let removed = Set(songs.map(\.playlistKey))
        for index in lists.indices where id == nil || lists[index].id == id {
            lists[index].tracks.removeAll { removed.contains($0) }
        }
    }

    mutating func move(_ song: Song, by step: Int, in id: UUID, library: [Song]) throws {
        let index = try index(id)
        let available = Set(library.map(\.playlistKey))
        let tracks = lists[index].tracks
        let visible = tracks.indices.filter { available.contains(tracks[$0]) }
        guard let at = visible.firstIndex(where: { tracks[$0] == song.playlistKey }),
              (step == -1 || step == 1), visible.indices.contains(at + step) else { return }
        lists[index].tracks.swapAt(visible[at], visible[at + step])
    }
}

extension Warehouse {
    var playlistIndex: URL { index.deletingLastPathComponent().appendingPathComponent("轻听.歌单.json") }

    func readPlaylists() throws -> PlaylistBook {
        guard fm.fileExists(atPath: playlistIndex.path) else { return PlaylistBook() }
        let data = try Data(contentsOf: playlistIndex)
        guard let book = try? JSONDecoder().decode(PlaylistBook.self, from: data),
              book.lists.first?.id == Playlist.liked.id,
              book.lists.first?.name == Playlist.liked.name,
              Set(book.lists.map(\.id)).count == book.lists.count,
              book.lists.allSatisfy({ Set($0.tracks).count == $0.tracks.count }) else {
            throw MusicError("无法读取「轻听.歌单.json」，已保留原文件。仓库音乐仍可使用。")
        }
        return book
    }

    func savePlaylists(_ next: PlaylistBook, replacing previous: PlaylistBook) throws {
        guard try readPlaylists() == previous else { throw MusicError("歌单已发生变化，请刷新仓库后重试。") }
        if next == previous { return }
        let encoder = JSONEncoder()
        encoder.outputFormatting = [.prettyPrinted, .sortedKeys]
        try encoder.encode(next).write(to: playlistIndex, options: .atomic)
    }
}
