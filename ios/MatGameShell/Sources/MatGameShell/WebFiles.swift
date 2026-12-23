import Foundation
import WebKit

/// The scheme of the game's own files: `matgame://<game>/<game>/…` (WKWebView cannot serve https itself; the Windows shell uses https://<game>.matgame.invalid).
public enum GameScheme {
    public static let name = "matgame"
}

/// The browser files of a game inside the app: a path below the origin (`/vectorwings/vendor/flight-bundle.js`) → a file in the web root.
public struct WebFiles {
    public let root: URL
    public let gameId: String
    public let startPage: String

    public init(root: URL, gameId: String, startPage: String = "index.html") {
        self.root = root.standardizedFileURL
        self.gameId = gameId
        self.startPage = startPage
    }

    /// The file to serve for a path, or nil (404). A path below `/<game>/` without an extension is the game's page (SPA fallback, as on Windows).
    public func resolve(_ path: String) -> URL? {
        let clean = path.removingPercentEncoding ?? path
        if let file = file(clean) { return file }
        let gameRoot = "/\(gameId)/"
        if clean == "/" || clean == "" || clean == "/\(gameId)" || (clean.hasPrefix(gameRoot) && (clean as NSString).pathExtension.isEmpty) {
            return file(gameRoot + startPage)
        }
        return nil
    }

    private func file(_ path: String) -> URL? {
        let relative = path.split(separator: "/").map(String.init)
        guard !relative.isEmpty, !relative.contains(".."), !relative.contains(".") else { return nil }
        let url = relative.reduce(root) { $0.appendingPathComponent($1) }.standardizedFileURL
        guard url.path.hasPrefix(root.path + "/") else { return nil }
        var directory: ObjCBool = false
        guard FileManager.default.fileExists(atPath: url.path, isDirectory: &directory), !directory.boolValue else { return nil }
        return url
    }
}

/// The content types the games need (the list of MatGame.Shell's MimeTypes).
public enum MimeTypes {
    private static let types: [String: String] = [
        "html": "text/html; charset=utf-8", "js": "text/javascript; charset=utf-8", "mjs": "text/javascript; charset=utf-8",
        "css": "text/css; charset=utf-8", "json": "application/json; charset=utf-8", "webmanifest": "application/manifest+json",
        "svg": "image/svg+xml", "png": "image/png", "jpg": "image/jpeg", "jpeg": "image/jpeg", "webp": "image/webp", "gif": "image/gif",
        "ico": "image/x-icon", "woff": "font/woff", "woff2": "font/woff2", "ttf": "font/ttf", "mp3": "audio/mpeg", "ogg": "audio/ogg",
        "wav": "audio/wav", "glb": "model/gltf-binary", "gltf": "model/gltf+json", "wasm": "application/wasm",
        "txt": "text/plain; charset=utf-8", "bin": "application/octet-stream",
    ]

    public static func of(_ path: String) -> String {
        types[(path as NSString).pathExtension.lowercased()] ?? "application/octet-stream"
    }
}

/// Serves the web files to the WKWebView (reads on a background queue; a task WebKit stopped meanwhile gets nothing).
final class GameSchemeHandler: NSObject, WKURLSchemeHandler {
    private let files: WebFiles
    private var stopped = Set<ObjectIdentifier>()

    init(files: WebFiles) {
        self.files = files
    }

    func webView(_ webView: WKWebView, start task: WKURLSchemeTask) {
        let id = ObjectIdentifier(task)
        guard let url = task.request.url else {
            task.didFailWithError(URLError(.badURL))
            return
        }
        let file = files.resolve(url.path)
        DispatchQueue.global(qos: .userInitiated).async { [weak self] in
            let data = file.flatMap { try? Data(contentsOf: $0) }
            DispatchQueue.main.async { [weak self] in
                guard let self else { return }
                if self.stopped.remove(id) != nil { return }
                let type = file.map { MimeTypes.of($0.path) } ?? "text/plain; charset=utf-8"
                let body = data ?? Data("Not Found".utf8)
                let response = HTTPURLResponse(url: url, statusCode: data == nil ? 404 : 200, httpVersion: "HTTP/1.1",
                                               headerFields: ["Content-Type": type, "Content-Length": String(body.count), "Cache-Control": "no-cache"])!
                task.didReceive(response)
                task.didReceive(body)
                task.didFinish()
            }
        }
    }

    func webView(_ webView: WKWebView, stop task: WKURLSchemeTask) {
        stopped.insert(ObjectIdentifier(task))
    }
}
